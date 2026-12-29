using System.Buffers.Text;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Switchover;

internal sealed record Account(string Name, string Folder, string Key, string Email, string Plan);
internal sealed record SavedSignIn(Account Account, bool IsNew);

/// <summary>Type: "limit" (switched by itself), "manual" or "waiting" (every account is empty).</summary>
internal sealed record SwitchEvent(long At, string Type, string? From = null, string? To = null, long? Until = null);

// Saved logins live in <vault>/<name>/auth.json. The signed-in account's live copy in the
// Codex home is the newest one (Codex rotates refresh tokens there), so it is always saved
// back to its slot before another login replaces it.
// The folder layout is shared with the Codex Accounts command-line tool.
internal static class Vault
{
    private const string LoginFile = "auth.json";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // USERPROFILE is what Codex itself follows, so a redirected profile stays redirected here.
    internal static readonly string UserHome = Environment.GetEnvironmentVariable("USERPROFILE")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
#if SWITCHOVER_TEST
    public static readonly string CodexHome = Path.Combine(CodexInstall.Root, "CodexHome");
    public static readonly string Root = Path.Combine(CodexInstall.Root, "Accounts");
#else
    public static readonly string CodexHome = Override("CODEX_HOME") ?? Path.Combine(UserHome, ".codex");
    public static readonly string Root = Override("CODEX_AUTO_HOME") ?? Path.Combine(UserHome, ".codex-accounts");

    private static string? Override(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } folder ? Path.GetFullPath(folder) : null;
#endif

    private static string StateFile => Path.Combine(Root, "state.json");
    private static string SettingsFile => Path.Combine(Root, "settings.json");
    private static string HistoryFile => Path.Combine(Root, "history.jsonl");

    /// <summary>Plain Codex is the right thing without a second account, or without a ChatGPT login.</summary>
    public static bool CanSwitch => Accounts().Count > 1 && LiveKey() != null;

    /// <summary>On unless it was turned off in the app window.</summary>
    public static bool SwitchingOn
    {
        get => ReadShared(SettingsFile) is not { } text
            || !JsonDocument.Parse(text).RootElement.TryGetProperty("switching", out var value)
            || value.ValueKind != JsonValueKind.False;
        set { Protect(); WriteAtomic(SettingsFile, JsonSerializer.Serialize(new { switching = value })); }
    }

    public static List<Account> Accounts()
    {
        if (!Directory.Exists(Root)) return [];
        return Directory.GetDirectories(Root)
            .Where(folder => !Path.GetFileName(folder).StartsWith('.'))
            .Select(folder => Identify(ReadLogin(folder), folder))
            .OfType<Account>()
            .OrderBy(account => account.Name, StringComparer.Ordinal)
            .ToList();
    }

    public static string? LiveKey() => Identify(ReadLogin(CodexHome), CodexHome)?.Key;

    public static Account? SyncLiveLogin() => SaveLogin(CodexHome)?.Account;

    public static void Activate(Account account)
    {
        var live = SyncLiveLogin();
        if (live?.Key == account.Key) return;
        WriteLogin(ReadLogin(account.Folder) ?? throw new IOException("That account is no longer connected."), CodexHome);
    }

    /// <summary>Forgets a saved login. The one in use has to be switched away from first.</summary>
    public static void Disconnect(Account account)
    {
        if (LiveKey() == account.Key) throw new InvalidOperationException("This account is in use.");
        File.Delete(Path.Combine(account.Folder, LoginFile));
        Block(account.Name, 0);
    }

    /// <summary>Where a new sign-in happens, so it can never disturb a saved or live login.</summary>
    public static string SignInFolder()
    {
        Protect();
        return Directory.CreateDirectory(Path.Combine(Root, ".signin")).FullName;
    }

    /// <summary>Moves a finished sign-in into its slot. Null when no login was written.</summary>
    public static SavedSignIn? StoreSignIn()
    {
        var folder = SignInFolder();
        if (SaveLogin(folder) is not { } saved) return null;
        File.Delete(Path.Combine(folder, LoginFile));
        var live = LiveKey();
        // The first account ever connected also becomes the one Codex uses.
        if (live == saved.Account.Key || !File.Exists(Path.Combine(CodexHome, LoginFile)))
            WriteLogin(ReadLogin(saved.Account.Folder)!, CodexHome);
        return saved;
    }

    public static long BlockedUntil(string name) => Blocks().GetValueOrDefault(name);

    public static void Block(string name, long until)
    {
        var blocks = Blocks();
        blocks[name] = until;
        Protect();
        WriteAtomic(StateFile, JsonSerializer.Serialize(blocks));
    }

    public static void Record(string type, string? from = null, string? to = null, long? until = null)
    {
        Protect();
        var line = JsonSerializer.Serialize(new SwitchEvent(Now, type, from, to, until), Json) + "\n";
        using var file = new FileStream(HistoryFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        file.Write(System.Text.Encoding.UTF8.GetBytes(line));
    }

    /// <summary>Newest first.</summary>
    public static List<SwitchEvent> History()
    {
        var lines = (ReadShared(HistoryFile) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return lines.Reverse().Select(line => JsonSerializer.Deserialize<SwitchEvent>(line, Json)!).ToList();
    }

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static Dictionary<string, long> Blocks() =>
        ReadShared(StateFile) is { } text ? JsonSerializer.Deserialize<Dictionary<string, long>>(text)! : [];

    // Known accounts keep their slot. A login never seen before gets a new one named by email.
    private static SavedSignIn? SaveLogin(string from)
    {
        // Read once: another run may replace the file between two reads.
        var login = ReadLogin(from);
        if (Identify(login, from) is not { } identity) return null;
        var slot = Accounts().Find(account => account.Key == identity.Key);
        var name = slot?.Name ?? FreeName(identity.Email);
        var folder = slot?.Folder ?? Path.Combine(Root, name);
        Protect();
        WriteLogin(login!, folder);
        return new(identity with { Name = name, Folder = folder }, slot == null);
    }

    private static Account? Identify(string? login, string folder)
    {
        if (login == null) return null;
        try { return ParseLogin(login, folder); }
        // A damaged file is not a login. Codex itself then asks to sign in again.
        catch (Exception e) when (e is JsonException or FormatException) { return null; }
    }

    private static Account? ParseLogin(string login, string folder)
    {
        using var document = JsonDocument.Parse(login);
        if (!document.RootElement.TryGetProperty("tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Object
            || !tokens.TryGetProperty("id_token", out var token) || token.GetString() is not { } jwt
            || jwt.Split('.') is not [_, var payload, ..]) return null;
        using var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(payload));
        var root = claims.RootElement;
        root.TryGetProperty("https://api.openai.com/auth", out var auth);
        var user = Text(auth, "chatgpt_user_id") ?? Text(root, "sub");
        return new(Path.GetFileName(folder), folder, $"{user}|{Text(auth, "chatgpt_account_id")}",
            Text(root, "email") ?? "(no email)", Text(auth, "chatgpt_plan_type") ?? "unknown");
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string FreeName(string email)
    {
        var letters = email.Split('@')[0].Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '-');
        var start = string.Concat(letters) is { Length: > 0 } text ? text : "account";
        var name = start;
        for (int n = 2; File.Exists(Path.Combine(Root, name, LoginFile)); n++) name = $"{start}-{n}";
        return name;
    }

    // Logins are secrets: only this Windows user and SYSTEM may read the folder, whatever
    // the user profile grants to others.
    private static void Protect()
    {
        if (Directory.Exists(Root)) return;
        var rules = new DirectorySecurity();
        rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var user = WindowsIdentity.GetCurrent();
        foreach (var owner in new[] { user.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            rules.AddAccessRule(new(owner, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(Root).Create(rules);
    }

    private static string? ReadLogin(string folder) => ReadShared(Path.Combine(folder, LoginFile));

    private static void WriteLogin(string login, string folder)
    {
        if (ReadLogin(folder) == login) return;
        Directory.CreateDirectory(folder);
        WriteAtomic(Path.Combine(folder, LoginFile), login);
    }

    private static string? ReadShared(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    // Several Codex runs can touch the same small files at once, so every write is a rename.
    private static void WriteAtomic(string file, string content)
    {
        const int retries = 40;
        var temp = $"{file}.{Environment.ProcessId}-{Environment.CurrentManagedThreadId}.tmp";
        File.WriteAllText(temp, content);
        for (int attempt = 1; ; attempt++)
        {
            try { File.Move(temp, file, overwrite: true); return; }
            // Windows refuses the rename while another process has the file open.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < retries) { Thread.Sleep(50); }
        }
    }
}
