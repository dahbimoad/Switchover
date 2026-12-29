using System.Diagnostics;
using System.Text.Json;

namespace Switchover;

/// <summary>What the window shows and does. Switching itself also works while the window is closed.</summary>
internal sealed class AccountManager(Action refresh, Action show, Action<string> notify, IDesktopApp desktop)
{
    private const int HistoryShown = 12, DesktopCheckMs = 15_000;
    private readonly Dictionary<string, Usage> usage = [];
    private Preferences prefs = new();
    private CancellationTokenSource? operation;
    private string step = "detecting", message = "", signIn = "idle";
    private string? link, connectedEmail;
    private bool connectedIsNew, stopped, checking;
    // The account the open ChatGPT app still uses, when that is not the current one.
    private string? staleDesktop;
    private long desktopCheckedAt;
    private long checkedAt, lastEvent = Vault.Now;
    private string shown = "";

    public bool Busy => operation != null;
    public int Count { get; private set; }
    public void Stop() { stopped = true; operation?.Cancel(); }

    public object State(object update)
    {
        var live = Vault.LiveKey();
        var accounts = Vault.Accounts();
        Count = accounts.Count;
        return new
        {
            update, step, message, staleDesktop, theme = prefs.Theme, busy = Busy, checking, checkedAt,
            version = CodexInstall.Version, switching = Vault.SwitchingOn,
            signIn = new { state = signIn, copyAvailable = link != null, email = connectedEmail, isNew = connectedIsNew },
            accounts = accounts.OrderByDescending(account => account.Key == live).Select(account => new
            {
                name = account.Name, email = account.Email, plan = account.Plan, inUse = account.Key == live,
                skippedUntil = Vault.BlockedUntil(account.Name), usage = Describe(usage.GetValueOrDefault(account.Key))
            }),
            history = Vault.History().Take(HistoryShown).Select(change => new
            {
                at = change.At, type = change.Type, from = change.From, to = change.To, until = change.Until
            })
        };
    }

    private static object? Describe(Usage? usage) => usage == null ? null : new
    {
        status = usage.Status.ToString().ToLowerInvariant(), resetsAt = usage.ResetsAt,
        windows = usage.Windows.Select(window => new { left = window.Left, minutes = window.Minutes, resetsAt = window.Reset })
    };

    /// <summary>The next look publishes again, even if nothing changed.</summary>
    public void Republish() => shown = "";

    /// <summary>Shows switches made by terminals and the desktop guard, which run outside this window.</summary>
    public void Watch()
    {
        if (stopped) return;
        try
        {
            var latest = Vault.History().TakeWhile(change => change.At > lastEvent).ToList();
            if (latest.Count > 0) lastEvent = latest[0].At;
            if (latest.Find(change => change.Type is "limit" or "waiting") is { } automatic) notify(Describe(automatic));
            if (Vault.Now - desktopCheckedAt > DesktopCheckMs) _ = CheckDesktop();
            var current = JsonSerializer.Serialize(State(""));
            if (current == shown) return;
            shown = current;
            refresh();
        }
        // Another Codex may be halfway through replacing a file. The next look comes in seconds.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    // Looking through every process takes a moment, so it stays off the window's thread.
    private async Task CheckDesktop()
    {
        desktopCheckedAt = Vault.Now;
        try
        {
            staleDesktop = await Task.Run(() => desktop.Running() is { } app && Vault.LiveKey() is { } live
                && DesktopGuard.AccountOf(app) is var account && account.Key != live ? account.Email : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { staleDesktop = null; }
    }

    private async Task<string> RestartDesktop()
    {
        Publish("Restarting ChatGPT…");
        bool closed = await Task.Run(() => desktop.Running() is { } app && desktop.Close(app));
        if (closed) desktop.Launch();
        staleDesktop = null;
        return closed ? "ChatGPT now uses your current account." : "ChatGPT is not open. It will use your current account when you start it.";
    }

    private static string Describe(SwitchEvent change)
    {
        string Email(string? name) => Vault.Accounts().Find(account => account.Name == name)?.Email ?? name ?? "";
        return change.Type == "limit" ? $"{Email(change.From)} hit its limit. Switched to {Email(change.To)}."
            : $"Every account is at its limit. Waiting until {DateTimeOffset.FromUnixTimeMilliseconds(change.Until ?? 0).LocalDateTime:g}.";
    }

    private void Publish(string status = "")
    {
        if (stopped) return;
        message = status;
        refresh();
    }

    public Task Poll() => step == "accounts" && !Busy && !stopped ? CheckUsage() : Task.CompletedTask;

    private async Task CheckUsage()
    {
        if (checking) return;
        checking = true;
        Publish(message);
        try
        {
            var live = Vault.SyncLiveLogin()?.Key;
            var results = await Task.WhenAll(Vault.Accounts().Select(async account => (account.Key, await Usage.Read(account, live))));
            foreach (var (key, result) in results) usage[key] = result;
            checkedAt = Vault.Now;
        }
        finally
        {
            checking = false;
            Publish(message);
        }
    }

    public async Task Run(string command)
    {
        if (stopped) return;
        var separator = command.IndexOf(':');
        var action = separator < 0 ? command : command[..separator];
        var value = separator < 0 ? "" : command[(separator + 1)..];
        switch (action)
        {
            case "cancel":
                operation?.Cancel();
                signIn = "idle";
                Publish();
                return;
            case "copy" when link != null: CopyLink(); return;
        }
        if (Busy) return;
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        operation = stop;
        var status = "";
        try { status = await Act(action, value, stop.Token); }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            step = step == "installing" ? "missing" : step;
            if (signIn == "waiting") signIn = "idle";
            status = "The operation was canceled or timed out. Try again when ready.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or InvalidDataException or KeyNotFoundException or HttpRequestException or System.ComponentModel.Win32Exception)
        {
            status = Failed(action);
        }
        finally
        {
            link = null;
            operation = null;
            Publish(status);
        }
        if (action is "detect" or "install" or "connect") await Poll();
    }

    private string Failed(string action)
    {
        switch (action)
        {
            case "detect":
                step = "unavailable";
                return "Couldn’t read your accounts. Check folder permissions and try again.";
            case "install":
                step = "missing";
                return "Installation failed. Check your network and available disk space, then retry.";
            case "connect":
                signIn = "failed";
                return "Codex couldn’t complete sign-in. Check your connection and try again.";
            default: return "That didn’t work. Another Codex may be using the file, so check again and retry.";
        }
    }

    private async Task<string> Act(string action, string value, CancellationToken ct)
    {
        switch (action)
        {
            case "detect":
                step = "detecting";
                Publish();
                prefs = Preferences.Read();
                step = await Task.Run(CodexInstall.Locate, ct) == null ? "missing" : "accounts";
                Vault.SyncLiveLogin();
                return "";
            case "install" when step == "missing":
                step = "installing";
                Publish();
                await CodexInstall.Download(ct);
                step = "accounts";
                return "";
            case "connect" when step == "accounts": return await Connect(ct);
            case "refresh": await CheckUsage(); return "";
            case "switching": Vault.SwitchingOn = value == "on"; return "";
            case "theme" when value is "dark" or "light" or "system":
                prefs = prefs with { Theme = value };
                prefs.Save();
                return "";
            case "switch":
                var result = SwitchTo(value);
                await CheckDesktop();
                return result;
            case "restartDesktop": return await RestartDesktop();
            case "remove":
                if (Find(value) is not { } account) return "That account is no longer connected.";
                if (account.Key == Vault.LiveKey()) return "Switch to another account before removing the active one.";
                Vault.Disconnect(account);
                return "Account disconnected.";
            default: return "";
        }
    }

    private static Account? Find(string name) => Vault.Accounts().Find(account => account.Name == name);

    private static string SwitchTo(string name)
    {
        if (Find(name) is not { } target) return "That account is no longer connected.";
        var live = Vault.LiveKey();
        var from = Vault.Accounts().Find(account => account.Key == live);
        Vault.Activate(target);
        Vault.Block(name, 0);
        if (from?.Key != target.Key) Vault.Record("manual", from?.Name, name);
        return $"New Codex sessions use {target.Email}. Restart what is already open to move it too.";
    }

    private async Task<string> Connect(CancellationToken ct)
    {
        signIn = "waiting";
        Publish();
        await using (var server = new CodexServer(Vault.SignInFolder()))
        {
            await server.Initialize(ct);
            await server.SignIn(OpenBrowser, ct);
        }
        if (Vault.StoreSignIn() is not { } saved) throw new IOException("Codex did not save this login.");
        Vault.Block(saved.Account.Name, 0);
        (signIn, connectedEmail, connectedIsNew) = ("connected", saved.Account.Email, saved.IsNew);
        show();
        return "";
    }

    private void OpenBrowser(string address)
    {
        if (stopped || operation?.IsCancellationRequested != false) return;
        link = address;
        Publish();
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Publish("Your browser could not open. Copy the link and paste it into your browser."); }
    }

    private void CopyLink()
    {
        try { Clipboard.SetText(link!); Publish("Link copied. Keep this sign-in link private."); }
        catch (System.Runtime.InteropServices.ExternalException) { Publish("Clipboard busy. Try copying again."); }
    }
}
