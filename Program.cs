namespace Switchover;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        BrowserWindow.WebData = CodexInstall.Root;
        using var reopen = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{CodexInstall.Identity}.Installed.Open", out bool first);
        using var menu = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{CodexInstall.Identity}.Installed.Tray");
        bool openTray = args.Contains("--tray-menu");
        if (!first)
        {
            (openTray ? menu : reopen).Set();
            return;
        }
        try
        {
            using var app = new MainWindow(args.Contains("--background"));
            _ = app.Handle;
            var trayRegistration = ThreadPool.RegisterWaitForSingleObject(menu, (_, _) =>
            {
                if (!app.IsDisposed && app.IsHandleCreated) _ = app.InvokeAsync(app.OpenMenu);
            }, null, Timeout.Infinite, false);
            if (openTray) app.Shown += (_,_) => app.OpenMenu();
            var registration = ThreadPool.RegisterWaitForSingleObject(reopen, (_, _) =>
            {
                if (!app.IsDisposed && app.IsHandleCreated) _ = app.InvokeAsync(app.Open);
            }, null, Timeout.Infinite, false);
            try { Application.Run(app); }
            finally { registration.Unregister(null); trayRegistration.Unregister(null); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Switchover could not open its data folder. Check that you can write to it.", "Switchover");
        }
    }
}
