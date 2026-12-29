using System.Diagnostics;

namespace Switchover;

internal sealed class AccountManager(Action refresh, Action show, Action<string> notify)
{
    private readonly CodexConnections services = new();
    private Preferences prefs = new();
    private List<Connection> accounts = [];
    private CancellationTokenSource? operation;
    private string? link;
    private int target = -1;
    private string step = "detecting", message = "";
    private bool installed, stopped;
    private long? checkedAt;
    private Guid revision = Guid.NewGuid();
    public Task Poll() => prefs.Backup != null && installed && step == "accounts" && !Busy && !stopped
        ? Run("poll") : Task.CompletedTask;

    public int Count => accounts.Count;
    public bool Busy => operation != null;
    public void Stop() { stopped = true; operation?.Cancel(); }

    private string Normal => !installed ? "missing" : prefs.Finished ? "accounts" : Count >= 2 ? "done" : "connect";
    private void Publish(string? status = null)
    {
        if (stopped) return;
        message = status ?? "";
        refresh();
    }

    public object State(object update) => new
    {
        update,
        step, target, message, theme = prefs.Theme, finished = prefs.Finished, checkedAt,
        history = prefs.History.Select(h => new { at = h.At, to = accounts.FindIndex(a=>a.Id == h.Profile), automatic = h.Automatic }),
        revision, automatic = prefs.Backup != null, paused = prefs.Backup?.Paused == true,
        backup = accounts.FindIndex(a => a.Id == prefs.Backup?.Destination),
        otherBuild = services.OtherBuild, version = CodexInstall.Version,
        copyAvailable = link != null,
        busy = Busy, exhausted = accounts.FirstOrDefault()?.Limited == true,
        workspace = accounts.FirstOrDefault()?.WorkspaceLimited == true,
        accounts = accounts.Select((a,i) => new
        {
            id = i, name = a.Name, workspace = a.Workspace, disconnected = a.Disconnected, plan = a.Plan,
            unavailable = a.Identity == null && !a.Disconnected, blocked = a.Blocked,
            primary = a.Primary, secondary = a.Secondary, eligible = a.CanChoose
        })
    };

    private async Task Refresh(CancellationToken ct)
    {
        var current = new List<Connection>();
        foreach (var id in prefs.Profiles)
        {
            try { current.Add(await services.Read(id,ct)); }
            catch (Exception) when (!ct.IsCancellationRequested) { current.Add(new(id, $"Account {current.Count + 1}")); }
        }
        ct.ThrowIfCancellationRequested();
        accounts = current;
        revision = Guid.NewGuid();
        checkedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds();
    }

    private void Store(Preferences next)
    {
        var disk = Preferences.Read();
        if (!prefs.Profiles.SequenceEqual(disk.Profiles) || prefs.Backup != disk.Backup || prefs.Finished != disk.Finished ||
            !prefs.History.SequenceEqual(disk.History) || prefs.Theme != disk.Theme)
            throw new InvalidOperationException("Settings changed.");
        next.Save();
        prefs = next;
        revision = Guid.NewGuid();
    }

    private void Commit(List<Connection> next, bool finished, bool switched = false, bool automatic = false)
    {
        var data = prefs with { Profiles = next.Select(a=>a.Id).ToList(), Finished = finished, Backup = null };
        if (switched) data = data with { History = [new(next[0].Id,DateTimeOffset.Now.ToUnixTimeMilliseconds(),automatic),..prefs.History.Take(49)] };
        Store(data);
        accounts = next;
    }

    private void ClearRule()
    {
        if (prefs.Backup != null) Store(prefs with { Backup = null });
    }

    private async Task<string?> CheckBackup(CancellationToken ct)
    {
        if (prefs.Backup is not { } rule) return null;
        var source = accounts.FirstOrDefault();
        var dest = accounts.Find(a => a.Id == rule.Destination);
        if (!prefs.Finished || source == null || dest == null || source == dest || source.Id != rule.Source ||
            rule.SourceTag?.Length != 64 || rule.DestinationTag?.Length != 64 ||
            source.Identity != null && source.Tag != rule.SourceTag || dest.Identity != null && dest.Tag != rule.DestinationTag ||
            dest.Disconnected)
        {
            ClearRule();
            return "The connected accounts changed. Choose a backup again.";
        }
        // A limit or an ambiguous read cannot become a sign-out on a later poll.
        // Both original identities must be healthy again before resuming checks.
        string Pause()
        {
            if (!rule.Paused) Store(prefs with { Backup = rule with { Paused = true } });
            return "Backup paused. Check both accounts and their usage.";
        }
        if (!dest.Eligible || (!source.Eligible && !source.Disconnected)) return Pause();
        if (!source.Disconnected)
        {
            if (rule.Paused) Store(prefs with { Backup = rule with { Paused = false } });
            return null;
        }
        if (rule.Paused) return Pause();
        try
        {
            // Each read uses a new isolated app-server process. Confirm the exact
            // authorized backup and then the active sign-out immediately before saving.
            var fresh = await services.Read(dest.Id,ct);
            var confirm = await services.Read(source.Id,ct);
            ct.ThrowIfCancellationRequested();
            if (!confirm.Disconnected || !fresh.Eligible || fresh.Tag != rule.DestinationTag) return Pause();
            Commit([fresh,..accounts.Where(a=>a.Id!=fresh.Id)],true,true,true);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return Pause();
        }
        notify("Signed out. Your backup is selected for new switch-codex sessions.");
        return "";
    }

    private void OpenBrowser(string address)
    {
        if (stopped || operation?.IsCancellationRequested != false) return;
        link = address;
        step = "waiting";
        Publish();
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Exception) { Publish("Your browser could not open. Copy the link and paste it into your browser."); }
    }

    private async Task<string> Connect(int id, CancellationToken ct)
    {
        target = id;
        step = "starting";
        Publish();
        bool reconnect = id < Count;
        var key = reconnect ? accounts[id].Id : Guid.NewGuid();
        var result = await services.Login(key, OpenBrowser, ct);
        ct.ThrowIfCancellationRequested();
        if (result.Identity is null || accounts.Any(a=>a.Id != key && a.Identity == result.Identity))
        {
            await services.Logout(key,ct);
            if (reconnect) accounts[id] = new(key, "Signed out", Disconnected:true);
            step = "failed";
            return result.Identity == null ? "Codex couldn’t confirm the account. Try signing in again."
                : "This account is already connected. Choose a different account in your browser.";
        }
        List<Connection> next = [..accounts];
        if (reconnect) next[id] = result;
        else next.Add(result);
        Commit(next,prefs.Finished);
        checkedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        show();
        return prefs.Finished ? "Account connected." : "";
    }

    public async Task Run(string command)
    {
        if (command == "cancel")
        {
            if (Busy) operation!.Cancel();
            else { step = Normal; target = -1; Publish(); }
            return;
        }
        if (command == "copy" && link != null)
        {
            try { Clipboard.SetText(link); Publish("Link copied. Keep this sign-in link private."); }
            catch (Exception) { Publish("Clipboard busy. Try copying again."); }
            return;
        }
        if (command is "copyCommand" or "copyPath")
        {
            string path = Path.Combine(AppContext.BaseDirectory, "switch-codex.exe");
            if (!File.Exists(path)) { Publish("Companion missing. Run the installer again to repair Switchover."); return; }
            try
            {
                bool powershell = command == "copyCommand";
                Clipboard.SetText(powershell ? "& '" + path.Replace("'", "''") + "'" : path);
                Publish(powershell ? "Command copied. Paste it in PowerShell in your project folder." : "Companion path copied.");
            }
            catch (Exception) { Publish("Clipboard busy. Try copying again."); }
            return;
        }
        if (Busy || stopped) return;
        var parts = command.Split(':');
        var id = parts.Length >= 2 && int.TryParse(parts[1],out var value) ? value : -1;
        var valid = id >= 0 && id < Count;
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        operation = stop;
        var ct = stop.Token;
        string status = "";
        var action = parts[0];
        try
        {
            switch (action)
            {
                case "detect":
                    step = "detecting";
                    Publish();
                    prefs = Preferences.Read();
                    installed = await services.Detect();
                    if (installed) { await Refresh(ct); status = await CheckBackup(ct) ?? ""; }
                    break;
                case "install" when step == "missing":
                    step = "installing";
                    Publish();
                    await services.Install(ct);
                    installed = true;
                    await Refresh(ct);
                    status = await CheckBackup(ct) ?? "";
                    break;
                case "poll" when installed && prefs.Backup != null && step == "accounts":
                case "refresh" when installed:
                    Publish(action == "poll" ? "" : "Checking usage…");
                    await Refresh(ct);
                    status = await CheckBackup(ct) ?? (action == "poll" ? "" : accounts.Any(a=>a.Identity == null && !a.Disconnected)
                        ? "Some accounts could not be checked. Check your connection and refresh."
                        : "Account details refreshed.");
                    break;
                case "autoOff":
                    ClearRule();
                    status = "Automatic switching is off.";
                    return;
                case "auto" when step == "accounts" && prefs.Backup == null:
                    if (!valid || id == 0 || parts.Length != 3 || parts[2] != revision.ToString())
                    {
                        status = "The account list changed. Choose your backup again.";
                        return;
                    }
                    var active = accounts[0];
                    var backup = accounts[id];
                    Publish("Confirming both accounts…");
                    await Refresh(ct);
                    if (!active.CanChoose || !backup.CanChoose || !accounts[0].CanChoose || !accounts[id].CanChoose ||
                        accounts[0].Tag != active.Tag || accounts[id].Tag != backup.Tag || active.Identity == backup.Identity)
                    {
                        status = "Couldn’t verify both accounts and their usage. Check now and try again.";
                        return;
                    }
                    bool pause = !accounts[0].Eligible || !accounts[id].Eligible;
                    Store(prefs with { Backup = new(active.Id,backup.Id,active.Tag,backup.Tag,pause) });
                    status = pause ? "Backup saved. Waiting for Codex to confirm usage." : "One-time backup enabled.";
                    return;
                case "theme" when step != "unavailable" && parts.Length == 2 && parts[1] is "dark" or "light" or "system":
                    Store(prefs with { Theme = parts[1] });
                    return;
                case "retry" when step == "failed":
                case "connect" when installed:
                case "reconnect" when installed && valid:
                    ClearRule();
                    stop.CancelAfter(TimeSpan.FromMinutes(5));
                    status = await Connect(action == "retry" ? target : action == "reconnect" ? id : Count,ct);
                    if (step == "failed") return;
                    break;
                case "finish" when Count >= 1: Commit(accounts,true); break;
                case "remove" when valid && installed:
                    if (id == 0 && Count > 1) { status = "Switch to another account before removing the active one."; break; }
                    ClearRule();
                    Publish("Signing out…");
                    await services.Logout(accounts[id].Id,ct);
                    Commit(accounts.Where(a=>a.Id != accounts[id].Id).ToList(), Count > 1);
                    status = "Account removed. Local session files were kept.";
                    break;
                case "switch" when valid && id > 0 && step == "accounts":
                    var intended = accounts[id];
                    Publish("Checking accounts…");
                    await Refresh(ct);
                    var next = accounts[id];
                    if (next.Blocked || accounts[0].Blocked || next.Identity == null || next.Primary == null || next.Tag != intended.Tag)
                    {
                        if (prefs.Backup is { } pendingRule) Store(prefs with { Backup = pendingRule with { Paused = true } });
                        status = "Couldn’t confirm available usage. Check your limits and refresh.";
                        break;
                    }
                    Commit([next,..accounts.Where(a=>a.Id != next.Id)],true,true);
                    notify("Account switched for new switch-codex sessions.");
                    break;
                default: return;
            }
            target = -1;
            step = Normal;
        }
        catch (Exception)
        {
            if (ct.IsCancellationRequested)
            {
                status = "The operation was canceled or timed out. Try again when ready.";
                step = Normal;
                target = -1;
            }
            else if (step is "starting" or "waiting")
            {
                step = "failed";
                status = "Codex couldn’t complete sign-in. Check your connection and try again.";
            }
            else if (step == "detecting") { step = "unavailable"; status = "Couldn’t read the profile. Check folder permissions and try again."; }
            else
            {
                step = Normal;
                status = action == "install" ? "Installation failed. Check your network and available disk space, then retry."
                    : "Codex couldn’t complete the request. Check your connection and refresh.";
            }
        }
        finally
        {
            link = null;
            operation = null;
            if (status == "" && transition != null) { status = transition; transition = null; }
            Publish(status);
        }
    }

    private string? transition;
    public void NotifyVisible(string text) => transition = text;
}
