using System.Diagnostics;

namespace Switchover;

/// <summary>Runs Codex, and on a usage limit signs in with the next account and resumes the session.</summary>
internal sealed class Supervisor
{
    private const int PollMs = 1000;
    // Codex writes its log in batches: about 10 seconds late for a new session, at once when it quits.
    private const int OwnerWaitMs = 30_000, OwnerWaitAfterExitMs = 3000;
    private const int RecheckMs = 5 * 60_000;
    private readonly record struct Outcome(int Code, string? LimitedSession = null);

    private readonly TerminalState terminal = new();
    private volatile bool codexRunning;

    public Supervisor()
    {
        // Ctrl+C belongs to Codex while it runs.
        Console.CancelKeyPress += (_, e) => e.Cancel = codexRunning;
    }

    /// <summary>For commands that cannot be resumed: right account first, then exactly plain Codex.</summary>
    public async Task<int> RunPlain(string[] arguments, bool chooseAccount)
    {
        if (chooseAccount) Vault.Activate(await StartingAccount());
        using var child = Start(arguments);
        return await Exit(child);
    }

    public async Task<int> Supervise(string[] command)
    {
        var arguments = new CodexArgs(command);
        var launch = arguments.FirstLaunch;
        bool resumed = false;
        var account = await StartingAccount();
        while (true)
        {
            Vault.Activate(account);
            var outcome = arguments.IsExec ? await RunExec(arguments, launch, resumed) : await RunInteractive(launch);
            Vault.SyncLiveLogin();
            if (outcome.LimitedSession is not { } session || !Switching.Enabled) return outcome.Code;
            if (!arguments.IsExec) terminal.Restore();
            Say($"{account.Email} reached its usage limit, switching.");
            await Switching.MarkExhausted(account);
            if (await WaitForAccount() is not { } next || !Switching.Enabled) return outcome.Code;
            if (next.Key != account.Key) Vault.Record("limit", account.Name, next.Name);
            Say($"continuing with {next.Email}.");
            account = next;
            launch = arguments.Resume(session);
            resumed = true;
        }
    }

    private static void Say(string text) => Console.Error.WriteLine("switchover: " + text);

    /// <summary>Never waits: with every account empty, Codex still opens on the current one.</summary>
    private static async Task<Account> StartingAccount()
    {
        var live = Vault.SyncLiveLogin() ?? throw new InvalidOperationException("No ChatGPT login found. Open Switchover and connect an account.");
        if (Vault.BlockedUntil(live.Name) <= Vault.Now) return live;
        return (await Switching.FindAccount()).Account ?? live;
    }

    private static async Task<Account?> WaitForAccount()
    {
        long announced = 0;
        while (Switching.Enabled)
        {
            var (account, wakeAt) = await Switching.FindAccount();
            if (account != null) return account;
            if (wakeAt != announced)
            {
                Say($"every account is at its limit. Continuing by itself around {DateTimeOffset.FromUnixTimeMilliseconds(wakeAt).LocalDateTime:g} (Ctrl+C to stop).");
                Vault.Record("waiting", until: wakeAt);
                announced = wakeAt;
            }
            await Task.Delay((int)Math.Clamp(wakeAt - Vault.Now, PollMs, RecheckMs));
        }
        return null;
    }

    // Exec exits on its own. Wait for the last bytes, even after the limit was logged.
    private async Task<Outcome> RunExec(CodexArgs arguments, string[] launch, bool resumed)
    {
        var watcher = new LimitWatcher();
        codexRunning = true;
        try
        {
            var run = new ExecRun(arguments, launch, resumed);
            int code = await run.Finish();
            return new(code, watcher.Poll().Any(session => session.Id == run.Session) ? run.Session : null);
        }
        finally { codexRunning = false; }
    }

    private async Task<Outcome> RunInteractive(string[] launch)
    {
        long startedAt = Vault.Now;
        var watcher = new LimitWatcher();
        using var child = Start(launch);
        var exited = Exit(child);
        // Limited sessions of any Codex, kept until the log shows whose they are.
        var limited = new Dictionary<string, long>();
        while (true)
        {
            await Task.WhenAny(exited, Task.Delay(PollMs));
            bool hasExited = exited.IsCompleted;
            foreach (var session in watcher.Poll()) limited[session.Id] = Vault.Now;
            if (limited.Count > 0 && FindOurs(limited, child.Id, startedAt, hasExited ? OwnerWaitAfterExitMs : OwnerWaitMs) is { } ours)
            {
                if (!Switching.Enabled) return new(await exited);
                if (!hasExited) child.Kill(entireProcessTree: true);
                return new(await exited, ours);
            }
            if (hasExited && limited.Count == 0) return new(await exited);
            if (hasExited) await Task.Delay(PollMs / 4);
        }
    }

    private static string? FindOurs(Dictionary<string, long> limited, int process, long startedAt, int waitMs)
    {
        var ours = SessionLog.SessionsOf(process, startedAt);
        foreach (var (session, seenAt) in limited)
        {
            if (ours.Contains(session)) return session;
            if (Vault.Now - seenAt > waitMs) limited.Remove(session);
        }
        return null;
    }

    private Process Start(string[] arguments)
    {
        codexRunning = true;
        return Process.Start(CodexInstall.UserStart(arguments)) ?? throw new IOException("Codex did not start.");
    }

    private async Task<int> Exit(Process child)
    {
        await child.WaitForExitAsync();
        codexRunning = false;
        return child.ExitCode;
    }
}
