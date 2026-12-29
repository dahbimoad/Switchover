using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Switchover;

internal sealed record AppInstance(string Key, long StartedAt, int[] Processes);

internal interface IDesktopApp
{
    AppInstance? Running();
    bool Close(AppInstance app);
    Task Queue(string thread, string message);
    Task Open(string thread);
    void Launch();
}

/// <summary>The ChatGPT desktop app. Only the Store package in this Windows session can be restarted.</summary>
internal sealed partial class DesktopApp : IDesktopApp
{
    private const int GracefulMs = 4000, KillMs = 3000, CommandMs = 30_000;

    public AppInstance? Running()
    {
        var tree = FindTree();
        try { return tree.Count == 0 ? null : Describe(tree); }
        finally { tree.ForEach(process => process.Dispose()); }
    }

    /// <summary>False when that instance is already gone.</summary>
    public bool Close(AppInstance app)
    {
        var tree = FindTree();
        try
        {
            if (tree.Count == 0 || Describe(tree).Key != app.Key) return false;
            // Keep handles to every process. A graceful exit can orphan the app-server.
            foreach (var process in tree) _ = process.SafeHandle;
            tree[^1].CloseMainWindow();
            long deadline = Environment.TickCount64 + GracefulMs;
            foreach (var process in tree)
            {
                if (process.WaitForExit((int)Math.Max(0, deadline - Environment.TickCount64))) continue;
                process.Kill();
                if (!process.WaitForExit(KillMs)) throw new IOException("The ChatGPT app did not stop.");
            }
            return true;
        }
        finally { tree.ForEach(process => process.Dispose()); }
    }

    public async Task Queue(string thread, string message)
    {
        var info = CodexInstall.UserStart(["queue", "--thread", Valid(thread), "--message", message]);
        info.CreateNoWindow = info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
        using var child = Process.Start(info) ?? throw new IOException("Codex did not start.");
        child.StandardInput.Close();
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
        using var limit = new CancellationTokenSource(CommandMs);
        try { await child.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { child.Kill(); throw new TimeoutException("Codex queue did not finish."); }
        if (child.ExitCode != 0) throw new IOException("Codex queue failed.");
    }

    public Task Open(string thread)
    {
        Process.Start(new ProcessStartInfo("codex://threads/" + Valid(thread)) { UseShellExecute = true })?.Dispose();
        return Task.CompletedTask;
    }

    public void Launch() =>
        Process.Start(new ProcessStartInfo(@"shell:AppsFolder\OpenAI.Codex_2p2nqsd0c76g0!App") { UseShellExecute = true })?.Dispose();

    private static string Valid(string thread) =>
        Guid.TryParseExact(thread, "D", out _) ? thread : throw new ArgumentException("Invalid desktop thread id.");

    private static AppInstance Describe(List<Process> tree)
    {
        var root = tree[^1];
        return new($"{root.Id}-{root.StartTime.ToUniversalTime().Ticks}",
            new DateTimeOffset(root.StartTime).ToUnixTimeMilliseconds(), tree.Select(process => process.Id).ToArray());
    }

    // The app's packaged processes, children first and its main process last. Empty when it is not running.
    private static List<Process> FindTree()
    {
        int session = Process.GetCurrentProcess().SessionId;
        var candidates = Process.GetProcessesByName("ChatGPT");
        var parents = candidates.ToDictionary(process => process, ParentOf);
        var members = candidates.Where(process => process.SessionId == session && AppPath().IsMatch(PathOf(process) ?? "")).ToList();
        var roots = members.Where(process => !members.Any(member => member.Id == parents[process])).ToList();
        if (roots.Count != 1)
        {
            foreach (var process in candidates) process.Dispose();
            return [];
        }
        var root = roots[0];
        var folder = Path.GetDirectoryName(PathOf(root)!) + "\\";
        var packaged = new List<(Process Process, int Parent)>();
        foreach (var process in Process.GetProcesses())
        {
            if (process.Id != root.Id && process.SessionId == session
                && PathOf(process)?.StartsWith(folder, StringComparison.OrdinalIgnoreCase) == true)
                packaged.Add((process, ParentOf(process)));
            else process.Dispose();
        }
        foreach (var process in candidates.Where(process => process != root)) process.Dispose();
        var tree = new List<Process>();
        void AddChildren(Process parent)
        {
            foreach (var (child, _) in packaged.Where(entry => entry.Parent == parent.Id && StartOf(entry.Process) >= StartOf(parent)))
            {
                AddChildren(child);
                tree.Add(child);
            }
        }
        AddChildren(root);
        foreach (var (process, _) in packaged.Where(entry => !tree.Contains(entry.Process))) process.Dispose();
        tree.Add(root);
        return tree;
    }

    // System and elevated processes refuse these questions, and any process can end in between.
    private static string? PathOf(Process process) => Ask(() => process.MainModule?.FileName);
    private static DateTime StartOf(Process process) => Ask(() => process.StartTime);
    private static int ParentOf(Process process) => Ask(() =>
        NtQueryInformationProcess(process.Handle, 0, out var info, Marshal.SizeOf<BasicInformation>(), out _) == 0 ? (int)info.Parent : 0);

    private static T? Ask<T>(Func<T> question)
    {
        try { return question(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return default; }
    }

    [GeneratedRegex(@"\\WindowsApps\\OpenAI\.Codex_\d+(?:\.\d+){3}_(?:x64|arm64|x86)__2p2nqsd0c76g0\\app\\ChatGPT\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex AppPath();

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInformation
    {
        public IntPtr ExitStatus, Peb, Affinity, Priority, Id, Parent;
    }
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int kind, out BasicInformation info, int size, out int written);
}
