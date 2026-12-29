using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Switchover;

// Single-reader stdio client. Requests are serialized, including the browser round trip.
internal sealed class CodexServer : IAsyncDisposable
{
    private readonly Process process;
    private int nextId;
    private string? login;
    private JsonElement? completion;

    public CodexServer(string path, Guid profile)
    {
        var info = CodexInstall.StartInfo(path, profile);
        info.WorkingDirectory = CodexInstall.Home(profile);
        info.ArgumentList.Add("app-server");
        info.ArgumentList.Add("--stdio");
        info.ArgumentList.Add("--forced-login-method");
        info.ArgumentList.Add("chatgpt");
        info.CreateNoWindow = true;
        info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.StandardInputEncoding = new UTF8Encoding(false);
        info.StandardOutputEncoding = Encoding.UTF8;
        process = Process.Start(info) ?? throw new IOException();
        process.BeginErrorReadLine(); // Never log raw protocol or diagnostic data.
    }

    public async Task Initialize(Guid profile, CancellationToken ct)
    {
        var result = await Request("initialize", new
        {
            clientInfo = new { name = "switchover", title = "Switchover", version = "1.0.3" },
            capabilities = new { experimentalApi = false }
        }, ct);
        var actual = result.GetProperty("codexHome").GetString();
        if (!string.Equals(actual, CodexInstall.Home(profile), StringComparison.OrdinalIgnoreCase))
            throw new IOException();
        await Send(new { method = "initialized" }, ct);
    }

    private async Task Send(object request, CancellationToken ct)
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), ct);
        await process.StandardInput.FlushAsync(ct);
    }

    private async Task<JsonElement> Receive(CancellationToken ct)
    {
        var line = await process.StandardOutput.ReadLineAsync(ct) ?? throw new EndOfStreamException();
        var message = JsonSerializer.Deserialize<JsonElement>(line);
        if (message.TryGetProperty("method", out var method))
        {
            if (method.GetString() == "account/login/completed")
                completion = message.GetProperty("params");
            if (message.TryGetProperty("id", out var id))
                await Send(new { id, error = new { code = -32601, message = "Unsupported request" } }, ct);
        }
        return message;
    }

    public async Task<JsonElement> Request(string method, object? args, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromSeconds(25));
        int id = ++nextId;
        await Send(new { id, method, @params = args }, stop.Token);
        while (true)
        {
            var response = await Receive(stop.Token);
            if (response.TryGetProperty("method", out _) || !response.TryGetProperty("id", out var value)
                || value.ValueKind != JsonValueKind.Number || value.GetInt32() != id) continue;
            return response.TryGetProperty("result", out var result) ? result : throw new IOException();
        }
    }

    public async Task SignIn(Action<string> open, CancellationToken ct)
    {
        var result = await Request("account/login/start", new { type = "chatgpt" }, ct);
        login = result.GetProperty("loginId").GetString() ?? throw new IOException();
        var address = result.GetProperty("authUrl").GetString();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || uri.Host is not ("auth.openai.com" or "chatgpt.com" or "auth0.openai.com")
            || !uri.IsDefaultPort || uri.UserInfo != "")
            throw new IOException();
        ct.ThrowIfCancellationRequested();
        open(address!);
        while (completion is null || completion.Value.GetProperty("loginId").GetString() != login)
            await Receive(ct);
        login = null;
        if (!completion.Value.GetProperty("success").GetBoolean()) throw new IOException();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var grace = new CancellationTokenSource(1800);
            if (login != null)
                await Send(new { id = ++nextId, method = "account/login/cancel", @params = new { loginId = login } }, grace.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(grace.Token);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception) { }
        }
        finally { process.Dispose(); }
    }
}
