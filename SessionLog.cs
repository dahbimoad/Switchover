using System.Runtime.InteropServices;

namespace Switchover;

// Which process runs which session, from the log database Codex keeps.
// Windows ships SQLite as winsqlite3.dll, so no package is needed.
internal static class SessionLog
{
    private const int Row = 100, Done = 101, ReadOnly = 1, BusyWaitMs = 2000;
    private static readonly IntPtr CopyText = -1;

    /// <summary>Session ids this process has logged since the given time.</summary>
    public static List<string> SessionsOf(int process, long since) => Query(
        "SELECT DISTINCT thread_id FROM logs WHERE process_uuid LIKE ? AND thread_id IS NOT NULL AND ts >= ?",
        $"pid:{process}:%", since);

    /// <summary>The process that logged this session last since the given time, or null.</summary>
    public static int? LastProcessOf(string session, long since) => Query(
        "SELECT process_uuid FROM logs WHERE thread_id = ? AND process_uuid LIKE 'pid:%' AND ts >= ? ORDER BY ts DESC LIMIT 1",
        session, since) is [var owner] && int.TryParse(owner.Split(':')[1], out int process) ? process : null;

    private static string? Database()
    {
        var folder = Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME") is { Length: > 0 } custom ? custom : Vault.CodexHome;
        if (!Directory.Exists(folder)) return null;
        return Directory.GetFiles(folder, "logs_*.sqlite")
            .Select(file => (file, version: int.TryParse(Path.GetFileNameWithoutExtension(file)[5..], out int n) ? n : 0))
            .Where(entry => entry.version > 0).OrderByDescending(entry => entry.version).FirstOrDefault().file;
    }

    // Every query here takes a text value and a time in milliseconds, and returns one text column.
    private static List<string> Query(string sql, string text, long since)
    {
        var rows = new List<string>();
        if (Database() is not { } file) return rows;
        IntPtr database = 0, statement = 0;
        try
        {
            Check(sqlite3_open_v2(file, out database, ReadOnly, null));
            Check(sqlite3_busy_timeout(database, BusyWaitMs));
            Check(sqlite3_prepare_v2(database, sql, -1, out statement, 0));
            Check(sqlite3_bind_text(statement, 1, text, -1, CopyText));
            Check(sqlite3_bind_int64(statement, 2, since / 1000));
            int step;
            while ((step = sqlite3_step(statement)) == Row)
                if (Marshal.PtrToStringUTF8(sqlite3_column_text(statement, 0)) is { } value) rows.Add(value);
            if (step != Done) Check(step);
            return rows;
        }
        finally
        {
            sqlite3_finalize(statement);
            sqlite3_close(database);
        }
    }

    private static void Check(int result)
    {
        if (result != 0) throw new IOException($"Codex's log could not be read (SQLite {result}).");
    }

    private const string Library = "winsqlite3.dll";
    [DllImport(Library)] private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out IntPtr database, int flags, string? vfs);
    [DllImport(Library)] private static extern int sqlite3_busy_timeout(IntPtr database, int milliseconds);
    [DllImport(Library)] private static extern int sqlite3_prepare_v2(IntPtr database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out IntPtr statement, IntPtr tail);
    [DllImport(Library)] private static extern int sqlite3_bind_text(IntPtr statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int length, IntPtr lifetime);
    [DllImport(Library)] private static extern int sqlite3_bind_int64(IntPtr statement, int index, long value);
    [DllImport(Library)] private static extern int sqlite3_step(IntPtr statement);
    [DllImport(Library)] private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport(Library)] private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport(Library)] private static extern int sqlite3_close(IntPtr database);
}
