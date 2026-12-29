using System.Text.Json;
using System.Security.Cryptography;

namespace Switchover;

internal sealed record WindowUsage(int? Left, int? Minutes, long? Reset)
{
    public static WindowUsage? Parse(JsonElement data, string name)
    {
        if (!data.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object
            || !window.TryGetProperty("usedPercent", out var percent) || !percent.TryGetInt32(out int used) || used < 0) return null;
        int? minutes = window.TryGetProperty("windowDurationMins", out var duration) && duration.ValueKind == JsonValueKind.Number ? duration.GetInt32() : null;
        long? reset = window.TryGetProperty("resetsAt", out var stamp) && stamp.ValueKind == JsonValueKind.Number ? stamp.GetInt64() : null;
        return new(Math.Clamp(100-used, 0, 100), minutes, reset);
    }
}

internal sealed record Connection(Guid Id, string Name, string? Identity = null, string? Workspace = null,
    WindowUsage? Primary = null, WindowUsage? Secondary = null, bool Disconnected = false,
    bool Limited = false, bool WorkspaceLimited = false, string? Plan = null, bool UsageConfirmed = false)
{
    public bool Blocked => Limited || WorkspaceLimited || Primary?.Left == 0 || Secondary?.Left == 0;
    public bool CanChoose => !Blocked && !Disconnected && !string.IsNullOrWhiteSpace(Identity)
        && !string.IsNullOrWhiteSpace(Plan) && Primary?.Left > 0;
    public bool Eligible => CanChoose && UsageConfirmed;
    public string Tag => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Id, Identity, Workspace })));

    public static async Task<Connection> Read(CodexServer server, Guid id, CancellationToken ct)
    {
        var read = await server.Request("account/read", new { refreshToken = false }, ct);
        if (!read.TryGetProperty("account", out var account) ||
            !read.TryGetProperty("requiresOpenaiAuth", out var required) || required.ValueKind != JsonValueKind.True)
            throw new InvalidDataException();
        if (account.ValueKind == JsonValueKind.Null)
        {
            if (read.TryGetProperty("userId", out var legacy) && legacy.ValueKind != JsonValueKind.Null)
                throw new InvalidDataException();
            return new(id, "Signed out", Disconnected:true);
        }
        if (account.ValueKind != JsonValueKind.Object || account.GetProperty("type").GetString() != "chatgpt")
            throw new InvalidDataException();
        string? email = account.GetProperty("email").GetString();
        string? user = read.TryGetProperty("userId", out var userId) ? userId.GetString() : null;
        string? workspace = account.TryGetProperty("workspaceName", out var ws) ? ws.GetString() : null;
        var info = new Connection(id, email ?? workspace ?? "ChatGPT account", string.IsNullOrWhiteSpace(user) ? email?.ToLowerInvariant() : user, workspace,
            Plan:account.GetProperty("planType").GetString()?.Replace('_',' '));
        try
        {
            var data = await server.Request("account/rateLimits/read", new { }, ct);
            var limits = data.GetProperty("rateLimits");
            if (data.TryGetProperty("rateLimitsByLimitId", out var buckets) && buckets.ValueKind == JsonValueKind.Object
                && buckets.TryGetProperty("codex", out var codex)) limits = codex;
            string? reached = limits.TryGetProperty("rateLimitReachedType", out var type) ? type.GetString() : null;
            bool denied = data.TryGetProperty("ordinaryUsageAllowed", out var allowed) && allowed.ValueKind == JsonValueKind.False;
            bool spent = limits.TryGetProperty("spendControlReached", out var spend) && spend.ValueKind == JsonValueKind.True;
            return info with
            {
                Primary = WindowUsage.Parse(limits,"primary"), Secondary = WindowUsage.Parse(limits,"secondary"),
                UsageConfirmed = allowed.ValueKind == JsonValueKind.True &&
                    (!limits.TryGetProperty("secondary",out var second) || second.ValueKind==JsonValueKind.Null || WindowUsage.Parse(limits,"secondary") != null) &&
                    spend.ValueKind is JsonValueKind.False or JsonValueKind.Null or JsonValueKind.Undefined,
                Limited = denied || spent || reached != null,
                WorkspaceLimited = reached?.StartsWith("workspace_", StringComparison.Ordinal) == true
            };
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or OperationCanceledException)
        {
            return info;
        }
    }
}

internal sealed class CodexConnections
{
    private string? executable;
    public bool OtherBuild { get; private set; }
    public async Task<bool> Detect()
    {
        var result = await Task.Run(() =>
        {
            var path = CodexInstall.Locate(out bool other);
            return (path, other);
        });
        executable = result.path;
        OtherBuild = result.other;
        return executable != null;
    }
    public async Task Install(CancellationToken ct) => executable = await CodexInstall.Download(ct);
    private async Task<Connection> Query(Guid id, Action<string>? open, CancellationToken ct)
    {
        await using var server = new CodexServer(executable ?? throw new IOException(), id);
        await server.Initialize(id, ct);
        if (open != null) await server.SignIn(open, ct);
        return await Connection.Read(server, id, ct);
    }

    public Task<Connection> Read(Guid id, CancellationToken ct) => Query(id, null, ct);
    public Task<Connection> Login(Guid id, Action<string> open, CancellationToken ct) => Query(id, open, ct);
    public async Task Logout(Guid id, CancellationToken ct)
    {
        await using var server = new CodexServer(executable ?? throw new IOException(), id);
        await server.Initialize(id, ct);
        await server.Request("account/logout", new { }, ct);
    }
}
