using System.Diagnostics;

namespace Switchover;

/// <summary>Moves the ChatGPT desktop app to the next account when one of its threads hits a usage limit.</summary>
internal sealed class DesktopGuard(IDesktopApp desktop, CancellationToken stop)
{
    // Codex writes its process log late, so a limit is matched to its process for a while.
    private const int OwnerWaitMs = 30_000, OwnerLogAgeMs = 60_000, RecheckMs = 60_000;

    private sealed class Batch(AppInstance app, Account from)
    {
        public AppInstance App => app;
        public Account From => from;
        public long RetryAt, WakeAt;
        public string? Recorded;
    }

    private readonly LimitWatcher watcher = new();
    // Limits in threads made elsewhere, such as a terminal thread that was opened in the app.
    private readonly Dictionary<string, long> unclaimed = [];
    private readonly List<string> pending = [];
    // Chats that stopped before we were watching. They reopen, but only the user decides to continue them.
    private readonly HashSet<string> missed = [];
    private Batch? batch;
    private bool caughtUp;
    private long catchUpAt;

    public async Task Tick(IEnumerable<string>? files = null)
    {
        Collect(files);
        if (!caughtUp && Vault.Now >= catchUpAt) await CatchUp();
        if (unclaimed.Count > 0) Claim(desktop.Running());
        if (pending.Count == 0) return;
        if (!Switching.Enabled) { Clear(); return; }
        if (batch?.RetryAt > Vault.Now) return;

        var app = desktop.Running();
        if (app == null || batch != null && batch.App.Key != app.Key) { Clear(); return; }
        if (batch == null)
        {
            var from = AccountOf(app);
            await Switching.MarkExhausted(from);
            batch = new(app, from);
        }
        var (account, wakeAt) = await Switching.FindAccount();
        if (account == null) { Wait(batch, wakeAt); return; }
        if (desktop.Running()?.Key != app.Key || stop.IsCancellationRequested || !Switching.Enabled) { Clear(); return; }
        await Restart(batch, account);
    }

    // The app may have hit its limit while Switchover was closed. It then keeps the empty account in memory.
    private async Task CatchUp()
    {
        if (Switching.Enabled && desktop.Running() is { } app)
        {
            var stopped = LimitWatcher.StoppedSince(app.StartedAt).Where(session => !pending.Contains(session.Id)
                && SessionLog.LastProcessOf(session.Id, app.StartedAt) is { } owner && app.Processes.Contains(owner)).ToList();
            if (stopped.Count > 0)
            {
                var status = await StatusOf(AccountOf(app));
                if (status == UsageStatus.Unknown)
                {
                    // Often offline just after Windows starts. Ask again rather than leave the app stuck.
                    catchUpAt = Vault.Now + RecheckMs;
                    return;
                }
                if (status == UsageStatus.Ready) stopped.Clear();
                foreach (var session in stopped)
                {
                    pending.Add(session.Id);
                    missed.Add(session.Id);
                }
            }
        }
        caughtUp = true;
    }

    private static async Task<UsageStatus> StatusOf(Account account) => Vault.BlockedUntil(account.Name) > Vault.Now
        ? UsageStatus.Exhausted : (await Usage.Read(account, Vault.LiveKey())).Status;

    private static void Wait(Batch batch, long wakeAt)
    {
        if (batch.WakeAt != wakeAt) Vault.Record("waiting", until: wakeAt);
        batch.WakeAt = wakeAt;
        batch.RetryAt = Math.Min(wakeAt, Vault.Now + RecheckMs);
    }

    private async Task Restart(Batch current, Account account)
    {
        Vault.Activate(account);
        if (current.From.Key != account.Key && current.Recorded != account.Key)
        {
            Vault.Record("limit", current.From.Name, account.Name);
            current.Recorded = account.Key;
        }
        if (!desktop.Close(current.App)) { Clear(); return; }
        try
        {
            // Include any final turns flushed while the app was closing, before reopening it.
            Collect(null);
            Claim(current.App);
        }
        finally
        {
            await EachThread(thread => missed.Contains(thread) ? Task.CompletedTask : desktop.Queue(thread, Switching.ContinuePrompt));
            await EachThread(desktop.Open);
            Clear();
        }
    }

    private void Collect(IEnumerable<string>? files)
    {
        foreach (var session in watcher.Poll(files))
        {
            missed.Remove(session.Id); // It ran again, so this limit is new.
            if (session.Originator != "Codex Desktop") unclaimed[session.Id] = Vault.Now;
            else if (!pending.Contains(session.Id)) pending.Add(session.Id);
        }
    }

    private void Claim(AppInstance? app)
    {
        foreach (var (thread, seenAt) in unclaimed)
        {
            bool ours = app != null && SessionLog.LastProcessOf(thread, seenAt - OwnerLogAgeMs) is { } owner && app.Processes.Contains(owner);
            if (ours && !pending.Contains(thread)) pending.Add(thread);
            if (ours || Vault.Now - seenAt > OwnerWaitMs) unclaimed.Remove(thread);
        }
    }

    // A terminal or manual switch since launch changed the file, but not the running app.
    internal static Account AccountOf(AppInstance app)
    {
        var live = Vault.SyncLiveLogin() ?? throw new InvalidOperationException("No ChatGPT login found.");
        var first = Vault.History().LastOrDefault(change => change.At > app.StartedAt && change.From != null);
        return Vault.Accounts().Find(account => account.Name == first?.From) ?? live;
    }

    private async Task EachThread(Func<string, Task> action)
    {
        foreach (var thread in pending)
        {
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                try { await action(thread); break; }
                catch (Exception e)
                {
                    Report(e);
                    if (attempt == 1) await Task.Delay(500);
                }
            }
        }
    }

    private void Clear()
    {
        pending.Clear();
        missed.Clear();
        batch = null;
    }

    // Errors can contain fragments of session data. Only log their category.
    internal static void Report(Exception error) => Trace.WriteLine("Desktop guard: " + error.GetType().Name);
}
