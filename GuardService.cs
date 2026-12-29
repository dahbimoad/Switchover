using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Switchover;

/// <summary>Keeps the desktop guard running while Switchover is open or in the tray.</summary>
internal sealed class GuardService(IDesktopApp desktop)
{
    private const int PollMs = 2000, RescanMs = 60_000, TakeoverMs = 30_000;
    private readonly CancellationTokenSource stop = new();
    private Task running = Task.CompletedTask;

    public void Start() => running = Task.Run(Run);

    /// <summary>Completes once a restart that already closed the app has reopened it.</summary>
    public Task Stop()
    {
        stop.Cancel();
        return running;
    }

    // Windows releases the named pipe on exit, including after a crash. The Codex Accounts
    // command-line tool uses the same name, so only one guard ever restarts the app.
    private static NamedPipeServerStream? TryLock()
    {
        var user = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Vault.UserHome.ToLowerInvariant())));
#if SWITCHOVER_TEST
        user = "test-" + user;
#endif
        try
        {
            return new("codex-auto-guard-" + user, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance | PipeOptions.CurrentUserOnly);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task Run()
    {
        try
        {
            while (true)
            {
                await using (var owned = TryLock())
                    if (owned != null) await Watch();
                await Task.Delay(TakeoverMs, stop.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task Watch()
    {
        DesktopGuard? guard = null;
        FileSystemWatcher? notifications = null;
        var changed = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        long rescanAt = 0;
        try
        {
            while (true)
            {
                try
                {
                    guard ??= new(desktop, stop.Token);
                    if (notifications == null && Directory.Exists(LimitWatcher.SessionsFolder))
                    {
                        notifications = Notify(file => changed[file] = 0, () => Interlocked.Exchange(ref rescanAt, 0));
                        rescanAt = 0;
                    }
                    // A periodic sweep recovers missed filesystem notifications.
                    bool full = notifications == null || Vault.Now >= Interlocked.Read(ref rescanAt);
                    var files = changed.Keys.ToList();
                    foreach (var file in files) changed.TryRemove(file, out _);
                    if (full) Interlocked.Exchange(ref rescanAt, Vault.Now + RescanMs);
                    await guard.Tick(full ? null : files);
                }
                catch (Exception e)
                {
                    DesktopGuard.Report(e);
                    Interlocked.Exchange(ref rescanAt, 0);
                }
                await Task.Delay(PollMs, stop.Token);
            }
        }
        finally { notifications?.Dispose(); }
    }

    private static FileSystemWatcher Notify(Action<string> changed, Action missed)
    {
        var watcher = new FileSystemWatcher(LimitWatcher.SessionsFolder, "*.jsonl")
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite
        };
        watcher.Changed += (_, e) => changed(e.FullPath);
        watcher.Created += (_, e) => changed(e.FullPath);
        watcher.Error += (_, _) => missed();
        watcher.EnableRaisingEvents = true;
        return watcher;
    }
}
