using System.Text.Json;

namespace Switchover;

internal sealed record WindowUsage(int Left, int? Minutes, long? Reset)
{
    public static WindowUsage? Parse(JsonElement limits, string name)
    {
        if (!limits.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object
            || !window.TryGetProperty("usedPercent", out var used) || !used.TryGetDouble(out double percent)) return null;
        return new((int)Math.Clamp(Math.Floor(100 - percent), 0, 100),
            (int?)Number(window, "windowDurationMins"), Number(window, "resetsAt") * 1000);
    }

    private static long? Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : null;
}

/// <summary>Unknown means the check itself failed, not that the account is out of usage.</summary>
internal enum UsageStatus { Ready, Exhausted, Unknown }

internal sealed record Usage(UsageStatus Status, long ResetsAt, List<WindowUsage> Windows)
{
    public static readonly Usage Unknown = new(UsageStatus.Unknown, 0, []);

    /// <summary>Read-only check through Codex's own app-server. No model request, no usage spent.</summary>
    public static async Task<Usage> Read(Account account, string? liveKey, CancellationToken ct = default)
    {
        try
        {
            await using var server = new CodexServer(account.Key == liveKey ? Vault.CodexHome : account.Folder);
            await server.Initialize(ct);
            return Parse(await server.Request("account/rateLimits/read", new { }, ct));
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or OperationCanceledException
            or JsonException or KeyNotFoundException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return Unknown;
        }
    }

    public static Usage Parse(JsonElement result)
    {
        var limits = result.GetProperty("rateLimits");
        if (result.TryGetProperty("rateLimitsByLimitId", out var buckets) && buckets.ValueKind == JsonValueKind.Object
            && buckets.TryGetProperty("codex", out var codex)) limits = codex;
        var windows = new[] { "primary", "secondary" }.Select(name => WindowUsage.Parse(limits, name)).OfType<WindowUsage>().ToList();
        var full = windows.Where(window => window.Left == 0).ToList();
        bool denied = result.TryGetProperty("ordinaryUsageAllowed", out var allowed) && allowed.ValueKind == JsonValueKind.False;
        bool reached = limits.TryGetProperty("rateLimitReachedType", out var type) && type.ValueKind == JsonValueKind.String;
        bool spent = limits.TryGetProperty("spendControlReached", out var spend) && spend.ValueKind == JsonValueKind.True;
        return new(denied || reached || spent || full.Count > 0 ? UsageStatus.Exhausted : UsageStatus.Ready,
            full.Count > 0 ? full.Max(window => window.Reset ?? 0) : 0, windows);
    }
}

/// <summary>Either an account to use now, or the time when the first one resets.</summary>
internal readonly record struct Choice(Account? Account, long WakeAt);

internal static class Switching
{
    public const string ContinuePrompt = "The previous account reached its usage limit. Continue the task from where you stopped.";
    // Used when Codex gives no reset time, for example a workspace that is out of credits.
    private const long UnknownResetMs = 30 * 60_000;

    public static bool Enabled => Vault.SwitchingOn && Vault.CanSwitch;

    /// <summary>The signed-in account wins while it has usage left. After it, the others by name.</summary>
    public static async Task<Choice> FindAccount()
    {
        var live = Vault.SyncLiveLogin()?.Key;
        var accounts = Vault.Accounts().OrderByDescending(account => account.Key == live).ToList();
        if (accounts.Count == 0) throw new InvalidOperationException("No ChatGPT login found. Open Switchover and connect an account.");
        Account? unreadable = null;
        var wakeTimes = new List<long>();
        foreach (var account in accounts)
        {
            long blocked = Vault.BlockedUntil(account.Name);
            if (blocked > Vault.Now) { wakeTimes.Add(blocked); continue; }
            var usage = await Usage.Read(account, live);
            if (usage.Status == UsageStatus.Ready) return new(account, 0);
            if (usage.Status == UsageStatus.Unknown) unreadable ??= account;
            else wakeTimes.Add(usage.ResetsAt > 0 ? usage.ResetsAt : Vault.Now + UnknownResetMs);
        }
        return unreadable != null ? new(unreadable, 0) : new(null, wakeTimes.Min());
    }

    public static async Task MarkExhausted(Account account)
    {
        var usage = await Usage.Read(account, Vault.SyncLiveLogin()?.Key);
        Vault.Block(account.Name, usage.ResetsAt > Vault.Now ? usage.ResetsAt : Vault.Now + UnknownResetMs);
    }
}
