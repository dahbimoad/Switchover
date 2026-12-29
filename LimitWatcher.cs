using System.Text;
using System.Text.Json;

namespace Switchover;

internal sealed record LimitedSession(string Id, string? Originator);

/// <summary>
/// Spots a usage-limit failure in the session logs Codex writes while it runs.
/// Only what is appended after construction counts. Subagent logs are skipped.
/// </summary>
internal sealed class LimitWatcher
{
    private const int HeaderChunk = 64 * 1024, TailChunk = 1024 * 1024;
    // Unchecked offsets may sit in the middle of a line that another Codex is still writing.
    private readonly record struct Position(long Size, bool Unchecked);
    private readonly Dictionary<string, Position> positions = new(StringComparer.OrdinalIgnoreCase);

    public static string SessionsFolder => Path.Combine(Vault.CodexHome, "sessions");

    public LimitWatcher()
    {
        foreach (var file in SessionFiles()) positions[file] = new(SizeOf(file), true);
    }

    /// <summary>Sessions, of any Codex on this PC, that just failed on a usage limit.</summary>
    public List<LimitedSession> Poll(IEnumerable<string>? files = null)
    {
        var limited = new List<LimitedSession>();
        foreach (var file in files ?? SessionFiles())
        {
            try
            {
                if (AppendedLines(file).Any(HitLimit) && ReadSession(file) is { } session) limited.Add(session);
            }
            // Codex compresses old logs in the background, so a listed file can be gone a moment later.
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { positions.Remove(file); }
        }
        return limited;
    }

    /// <summary>Sessions that stopped on a limit after the given time and have not run since.</summary>
    public static List<LimitedSession> StoppedSince(long since)
    {
        var stopped = new List<LimitedSession>();
        // File times run slightly behind the clock. The event's own time decides below.
        var earliest = DateTimeOffset.FromUnixTimeMilliseconds(since).UtcDateTime.AddSeconds(-2);
        foreach (var file in SessionFiles().Where(file => File.GetLastWriteTimeUtc(file) >= earliest))
        {
            long size = SizeOf(file), start = Math.Max(0, size - TailChunk);
            var last = Encoding.UTF8.GetString(ReadBytes(file, start, size - start)).Split('\n')
                .LastOrDefault(line => HitLimit(line) || line.Contains("\"type\":\"task_started\""));
            if (last != null && HitLimit(last) && TimeOf(last) >= since && ReadSession(file) is { } session) stopped.Add(session);
        }
        return stopped;
    }

    private static long TimeOf(string line)
    {
        using var document = JsonDocument.Parse(line);
        return document.RootElement.TryGetProperty("timestamp", out var time) && time.TryGetDateTimeOffset(out var value)
            ? value.ToUnixTimeMilliseconds() : 0;
    }

    private static string[] SessionFiles() => Directory.Exists(SessionsFolder)
        ? Directory.GetFiles(SessionsFolder, "*.jsonl", SearchOption.AllDirectories) : [];

    private static long SizeOf(string file) => new FileInfo(file) is { Exists: true } info ? info.Length : 0;

    private string[] AppendedLines(string file)
    {
        var previous = positions.GetValueOrDefault(file);
        long size = SizeOf(file);
        if (size == previous.Size) return [];
        if (size < previous.Size)
        {
            positions[file] = new(size, true);
            return [];
        }
        long offset = previous.Unchecked ? EndOfLastLine(file, previous.Size) : previous.Size;
        var chunk = ReadBytes(file, offset, size - offset);
        int complete = Array.LastIndexOf(chunk, (byte)'\n') + 1;
        positions[file] = new(offset + complete, false);
        return Encoding.UTF8.GetString(chunk, 0, complete).Split('\n');
    }

    private static bool HitLimit(string line)
    {
        if (!line.Contains("usage_limit_exceeded")) return false;
        try
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement is { ValueKind: JsonValueKind.Object } entry
                && Is(entry, "type", "event_msg") && entry.TryGetProperty("payload", out var payload)
                && Is(payload, "type", "task_complete") && payload.TryGetProperty("error", out var error)
                && Is(error, "codex_error_info", "usage_limit_exceeded");
        }
        catch (JsonException) { return false; } // A damaged line says nothing about a limit.
    }

    private static bool Is(JsonElement parent, string name, string expected) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String && value.GetString() == expected;

    // The first line holds the whole system prompt, so it can be much longer than one chunk.
    private static LimitedSession? ReadSession(string file)
    {
        long size = SizeOf(file);
        for (long length = HeaderChunk; ; length *= 2)
        {
            var start = ReadBytes(file, 0, Math.Min(length, size));
            int end = Array.IndexOf(start, (byte)'\n');
            if (end >= 0) return ParseHeader(start.AsMemory(0, end));
            if (length >= size) return null;
        }
    }

    private static LimitedSession? ParseHeader(ReadOnlyMemory<byte> line)
    {
        using var document = JsonDocument.Parse(line);
        if (!Is(document.RootElement, "type", "session_meta")) return null;
        var meta = document.RootElement.GetProperty("payload");
        var id = meta.GetProperty("id").GetString();
        if (id == null || !Is(meta, "session_id", id)) return null;
        return new(id, meta.TryGetProperty("originator", out var originator) ? originator.GetString() : null);
    }

    private static long EndOfLastLine(string file, long size)
    {
        for (long length = HeaderChunk; size > 0; length *= 2)
        {
            long start = Math.Max(0, size - length);
            int newline = Array.LastIndexOf(ReadBytes(file, start, size - start), (byte)'\n');
            if (newline >= 0) return start + newline + 1;
            if (start == 0) return 0;
        }
        return 0;
    }

    private static byte[] ReadBytes(string file, long offset, long length)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = offset;
        var buffer = new byte[length];
        int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return read == length ? buffer : buffer[..read];
    }
}
