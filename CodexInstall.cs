using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Switchover;

internal sealed record SwitchEntry(Guid Profile, long At, bool Automatic = false);
internal sealed record BackupRule(Guid Source, Guid Destination, string SourceTag, string DestinationTag, bool Paused = false);

internal sealed record Preferences
{
    public List<SwitchEntry> History { get; init; } = [];
    public List<Guid> Profiles { get; init; } = [];
    public bool Finished { get; init; }
    public string Theme { get; init; } = "system";
    public BackupRule? Backup { get; init; }

    private static string FileName => Path.Combine(CodexInstall.Root, "preferences.json");

    public static Preferences Read()
    {
        if (!File.Exists(FileName)) return new();
        var result = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName));
        if (result?.Profiles is null || result.History == null || result.Profiles.Contains(Guid.Empty)
            || result.Profiles.Distinct().Count() != result.Profiles.Count
            || result.Theme is not ("dark" or "light" or "system"))
            throw new InvalidDataException();
        return result;
    }

    public void Save()
    {
        Directory.CreateDirectory(CodexInstall.Root);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this));
        File.Move(FileName + ".tmp", FileName, true);
    }
}

internal static class CodexInstall
{
    // Installer tests compile a separate identity so they cannot reach the real app or its data.
#if SWITCHOVER_TEST
    internal const string Identity = "SetupKitTest.SwitchoverUpdate";
#else
    internal const string Identity = "Switchover.Live";
#endif
    // The desktop and console apps share this path across versioned installation folders.
    public static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Identity);
    private static readonly bool Arm = RuntimeInformation.OSArchitecture == Architecture.Arm64;
    private static readonly string Machine = Arm ? "arm64" : "x64";
    private static readonly string Target = (Arm ? "aarch64" : "x86_64") + "-pc-windows-msvc";
    internal const string Version = "0.180.0";
    private static readonly string Tools = Path.Combine(Root, "Tools", Version);
    private static string Native(string package) => Path.Combine(package, "vendor", Target, "bin", "codex.exe");
    public static string Home(Guid id) => Path.Combine(Root, "Profiles", id.ToString("N"));

    // Pinned digests from https://github.com/openai/codex/releases/tag/rust-v0.180.0
    private static bool Verified(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var file = File.OpenRead(path);
            if (file.Length != (Arm ? 348007728 : 412357936)) return false;
            return Convert.ToHexStringLower(SHA256.HashData(file)) == (Arm
                ? "f2e2da1d579b6e5793345761d3344b82fabd907974ce3bc8e5764f2c80ea6e8b"
                : "1ced3037c27ab68bd7e53e7ef5801293fea743ec7474b6318d2788c8d0bbf9a2");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static string? Locate() => Locate(out _);

    public static string? Locate(out bool otherBuild)
    {
        IEnumerable<string> Candidates()
        {
            yield return Native(Path.Combine(Tools,"package"));
            string npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules", "@openai");
            yield return Native(Path.Combine(npm, "codex", "node_modules", "@openai", "codex-win32-" + Machine));
            yield return Native(Path.Combine(npm, "codex-win32-" + Machine));
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "codex.exe");
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                // Restrict PATH discovery to installed OpenAI desktop package resources.
                if (folder.StartsWith(Path.Combine(programs,"WindowsApps","OpenAI.Codex_"), StringComparison.OrdinalIgnoreCase)
                    && !folder.Contains("..") && folder.EndsWith(@"\app\resources", StringComparison.OrdinalIgnoreCase))
                    yield return Path.Combine(folder, "codex.exe");
            }
        }
        otherBuild = false;
        foreach (var path in Candidates().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(path)) continue;
            if (Verified(path)) return path;
            otherBuild = true;
        }
        return null;
    }

    public static async Task<string> Download(CancellationToken cancel)
    {
        string staging = Path.Combine(Root, "Tools", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var archive = Path.Combine(staging, "codex.tgz");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            var url = $"https://github.com/openai/codex/releases/download/rust-v{Version}/codex-npm-win32-{Machine}-{Version}.tgz";
            using var download = await http.GetStreamAsync(url, cancel);
            await using (var file = File.Create(archive))
            {
                await download.CopyToAsync(file, cancel);
                file.Position = 0;
                string digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancel));
                if (digest != (Arm
                    ? "5447ce51ce4c8609e9f662850a57fa13b692d265857ff82937a1d46d490068c7"
                    : "a268036769577a16341c3adfa83671ad659d18e955f8293ef803ef8ada7774ed"))
                    throw new InvalidDataException();
                file.Position = 0;
                using var gzip = new GZipStream(file, CompressionMode.Decompress);
                await TarFile.ExtractToDirectoryAsync(gzip, staging, false, cancel);
            }
            var exe = Native(Path.Combine(staging,"package"));
            if (!await Task.Run(() => Verified(exe), cancel)) throw new InvalidDataException();
            cancel.ThrowIfCancellationRequested();
            File.Delete(archive);
            if (Directory.Exists(Tools))
                Directory.Move(Tools, Tools + ".old-" + Guid.NewGuid().ToString("N"));
            Directory.Move(staging, Tools);
            return Native(Path.Combine(Tools,"package"));
        }
        finally
        {
            // Only remove this attempt's own temporary download and extracted files.
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    public static ProcessStartInfo StartInfo(string path, Guid id)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var key in info.Environment.Keys.ToArray())
            if (key.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("OPENAI_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("CHATGPT_", StringComparison.OrdinalIgnoreCase))
                info.Environment.Remove(key);
        string home = Home(id);
        Directory.CreateDirectory(home);
        for (var folder = new DirectoryInfo(home); folder != null; folder = folder.Parent)
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Redirected profile path.");
        info.Environment["CODEX_HOME"] = home;
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("cli_auth_credentials_store=\"keyring\"");
        return info;
    }
}
