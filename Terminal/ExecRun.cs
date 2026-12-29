using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Switchover;

/// <summary>One "codex exec" run. Its output passes through unchanged while its session id is read from the header.</summary>
internal sealed partial class ExecRun
{
    private const int LongestHeaderLine = 8192;
    private readonly bool json;
    private readonly Process child;
    private readonly Task forwarding;
    private string pending = "";

    public string? Session { get; private set; }

    public ExecRun(CodexArgs arguments, string[] launch, bool resumed)
    {
        json = arguments.IsJson;
        if (!json && !Console.IsErrorRedirected && Environment.GetEnvironmentVariable("NO_COLOR") is null or "")
            launch = new CodexArgs(launch).WithColor();
        var info = CodexInstall.UserStart(launch);
        info.RedirectStandardInput = resumed;
        info.RedirectStandardOutput = json;
        info.RedirectStandardError = !json;
        child = Process.Start(info) ?? throw new IOException("Codex did not start.");
        // The prompt was already read by the first run.
        if (resumed) child.StandardInput.Close();
        forwarding = json
            ? Forward(child.StandardOutput.BaseStream, Console.OpenStandardOutput())
            : Forward(child.StandardError.BaseStream, Console.OpenStandardError());
    }

    /// <summary>Waits for the exit and the last bytes of output.</summary>
    public async Task<int> Finish()
    {
        await child.WaitForExitAsync();
        await forwarding;
        return child.ExitCode;
    }

    private async Task Forward(Stream from, Stream to)
    {
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await from.ReadAsync(buffer)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, read));
            await to.FlushAsync();
            if (Session == null) Inspect(buffer.AsSpan(0, read));
        }
    }

    // All header fields we look for are ASCII, even when split between buffers.
    private void Inspect(ReadOnlySpan<byte> chunk)
    {
        var lines = (pending + Encoding.Latin1.GetString(chunk)).Split('\n');
        pending = lines[^1].Length > LongestHeaderLine ? lines[^1][^LongestHeaderLine..] : lines[^1];
        foreach (var line in lines[..^1])
        {
            if (!Guid.TryParseExact(json ? JsonSession(line) : TextSession(line), "D", out _)) continue;
            Session = json ? JsonSession(line) : TextSession(line);
            return;
        }
    }

    private static string? TextSession(string line) =>
        SessionLine().Match(ColorCode().Replace(line, "")) is { Success: true } match ? match.Groups[1].Value : null;

    private static string? JsonSession(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement is { ValueKind: JsonValueKind.Object } entry
                && entry.TryGetProperty("type", out var type) && type.ValueEquals("thread.started")
                ? entry.GetProperty("thread_id").GetString() : null;
        }
        catch (JsonException) { return null; } // Other diagnostics still belong to the caller.
    }

    [GeneratedRegex(@"^session id:\s*(\S+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SessionLine();
    [GeneratedRegex(@"\x1b\[[0-9;]*m")]
    private static partial Regex ColorCode();
}
