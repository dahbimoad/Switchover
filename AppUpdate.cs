using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Switchover;

// Drives the installed SetupKit updater. The installer owns downloads, signatures and rollback.
internal sealed class AppUpdate(Action refresh, Func<bool> accountsBusy, Action quit)
{
    // The updater sits beside the versioned app folder. An inherited SETUPKIT_UPDATER
    // could belong to another app that started this one, so it is not used.
    private static readonly string Updater = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Updater.exe"));
    private static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);
    private string step = "idle";
    private string? next;
    private DateTime lastCheck;

    public object State() => new { version = Application.ProductVersion.Split('+')[0], step, next };

    public Task CheckWhenDue() =>
        DateTime.UtcNow - lastCheck < CheckEvery || step is "available" or "ready" ? Task.CompletedTask : Check();

    public async Task Check()
    {
        if (step is "checking" or "downloading") return;
        lastCheck = DateTime.UtcNow;
        await Advance("checking", "check");
    }

    public async Task Install()
    {
        if (step == "available") await Advance("downloading", "download");
        // A sign-in may have started during the download. The user can restart once it ends.
        if (step != "ready" || accountsBusy()) return;
        try { Process.Start(Command("show", "restarting"))?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { Show("failed"); return; }
        quit();
    }

    private void Show(string value)
    {
        step = value;
        refresh();
    }

    private async Task Advance(string working, string command)
    {
        if (!File.Exists(Updater)) { Show("standalone"); return; }
        Show(working);
        try { Show(await Ask(command)); }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Show("failed");
        }
    }

    private async Task<string> Ask(string command)
    {
        var info = Command(command);
        info.CreateNoWindow = info.RedirectStandardOutput = true;
        info.StandardOutputEncoding = Encoding.UTF8;
        using var process = Process.Start(info) ?? throw new IOException();
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        using var answer = JsonDocument.Parse(output);
        var root = answer.RootElement;
        string? code = root.GetProperty("Code").GetString();
        if (code != "Ok") return code switch { "Offline" => "offline", "RateLimited" => "limited", "DiskFull" => "space", _ => "failed" };
        next = root.GetProperty("Plan").GetProperty("Version").GetString();
        return root.GetProperty("State").GetString() switch
        {
            "UpToDate" => "current",
            "Available" => "available",
            "RestartRequired" => "ready",
            _ => "failed"
        };
    }

    // Start outside the app folder so the updater can later retire that folder.
    private static ProcessStartInfo Command(params string[] arguments) =>
        new(Updater, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Updater) };
}
