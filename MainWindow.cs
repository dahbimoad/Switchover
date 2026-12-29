namespace Switchover;

internal sealed class MainWindow : BrowserWindow
{
    private readonly BrowserWindow tray = new(true);
    private readonly NotifyIcon icon;
    private readonly AccountManager live;
    private readonly AppUpdate update;
    private readonly System.Windows.Forms.Timer monitor = new() { Interval = 120_000 };
    private bool quitting, started;

    private void NotifySwitch(string text)
    {
        tray.Hide();
        if (Visible && WindowState != FormWindowState.Minimized) live.NotifyVisible(text);
        else icon.ShowBalloonTip(3500, "Switchover", text, ToolTipIcon.Info);
    }

    public MainWindow() : base(false)
    {
        live = new(RefreshViews, Open, NotifySwitch);
        update = new(RefreshViews, () => live.Busy, () => Run("quit"));
        monitor.Tick += async (_,_) =>
        {
            if (quitting) return;
            await live.Poll();
            await update.CheckWhenDue();
        };
        monitor.Start();
        Command += Run;
        tray.Command += Run;
        tray.Deactivate += (_, _) => tray.Hide();
        tray.FormClosing += (_, e) =>
        {
            if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; tray.Hide(); }
        };
        icon = new NotifyIcon { Icon = Icon, Text = "Switchover Live", Visible = true };
        icon.MouseClick += (_, _) => ShowTray(Cursor.Position);
        icon.BalloonTipClicked += (_, _) => Open();
        FormClosing += (_, e) =>
        {
            if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
        FormClosed += (_, _) =>
        {
            quitting = true;
            live.Stop();
            monitor.Dispose();
            icon.Dispose();
            tray.Dispose();
        };
        Shown += async (_, _) =>
        {
            try
            {
                await InitializeView();
                if (!quitting) await tray.InitializeView();
            }
            catch (Exception) when (!quitting) { Run("viewError"); }
        };
    }

    public void OpenMenu()
    {
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Hide();
        ShowTray(new Point(area.Right - 12,area.Bottom - 12));
    }

    private void ShowTray(Point anchor)
    {
        var area = Screen.FromPoint(anchor).WorkingArea;
        tray.Location = area.Location;
        int height = live.Count switch { 0 => 216, 1 => 354, var n => 392 + 60 * (n - 2) };
        tray.Size = tray.LogicalToDeviceUnits(new Size(356, height));
        tray.Size = new Size(Math.Min(tray.Width, area.Width), Math.Min(tray.Height, area.Height));
        tray.Location = new Point(Math.Clamp(anchor.X - tray.Width, area.Left, area.Right - tray.Width),
            Math.Clamp(anchor.Y - tray.Height, area.Top, area.Bottom - tray.Height));
        tray.Open();
        tray.BeginInvoke(tray.FocusContent);
    }


    private void RefreshViews()
    {
        if (quitting) return;
        var state = live.State(update.State());
        Publish(state);
        tray.Publish(state);
    }

    private async void Run(string command)
    {
        if (quitting) return;
        switch (command)
        {
            case "viewError":
                quitting = true;
                MessageBox.Show("Switchover could not display its window. Check the WebView2 runtime and the ui folder, then reopen Switchover.", "Switchover");
                BeginInvoke(Close);
                return;
            case "ready":
                RefreshViews();
                if (!started)
                {
                    started = true;
                    await live.Run("detect");
                    await update.CheckWhenDue();
                }
                return;
            case "updateCheck": await update.Check(); return;
            case "updateInstall": await update.Install(); return;
            case "hide": Hide(); return;
            case "minimize": WindowState = FormWindowState.Minimized; return;
            case "tray": ShowTray(new Point(Right, Bottom)); return;
            case "dismiss": tray.Hide(); return;
            case "open": tray.Hide(); Open(); return;
            case "quit":
                quitting = true;
                if (live.Busy)
                {
                    live.Stop();
                    for (int wait = 0; wait < 50 && live.Busy; wait++) await Task.Delay(80);
                }
                BeginInvoke(Close); return;
        }
        await live.Run(command);
    }
}
