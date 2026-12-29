using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Switchover;

internal class BrowserWindow : Form
{
    private const string Origin = "https://switchover.invalid/";
    public static string WebData { get; set; } = "";
    private readonly WebView2 view = new() { Dock = DockStyle.Fill, AllowExternalDrop = false };
    private readonly bool tray;
    public event Action<string>? Command;
    private bool ready;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    public BrowserWindow(bool tray)
    {
        this.tray = tray;
        Text = tray ? "Switchover tray" : "Switchover";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = tray ? FormStartPosition.Manual : FormStartPosition.CenterScreen;
        ShowInTaskbar = !tray;
        TopMost = tray;
        BackColor = tray ? Color.FromArgb(35, 36, 50) : Color.White;
        view.DefaultBackgroundColor = BackColor;
        Controls.Add(view);
        if (!tray)
        {
            Padding = new Padding(4);
            MinimumSize = LogicalToDeviceUnits(new Size(326, 360));
        }
        Size = LogicalToDeviceUnits(tray ? new Size(356, 384) : new Size(730, 690));
        FitScreen();
    }

    public void FitScreen()
    {
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
    }

    public async Task InitializeView()
    {
        string uri = Origin + "index.html" + (tray ? "?tray" : "");
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(WebData, "WebView"));
        if (IsDisposed) return;
        _ = view.Handle; // A window that starts hidden has not created it yet.
        await view.EnsureCoreWebView2Async(env);
        if (IsDisposed) return;
        var core = view.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsNonClientRegionSupportEnabled = !tray;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsBuiltInErrorPageEnabled = false;
        core.SetVirtualHostNameToFolderMapping("switchover.invalid", Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != uri;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += (_, e) =>
        {
            if (e.Source != uri) return;
            string command = e.TryGetWebMessageAsString();
            if (command == "ready") ready = true;
            if (command is "lightFrame" or "darkFrame")
                BackColor = command == "lightFrame" ? Color.FromArgb(243,243,241) : Color.FromArgb(25,25,24);
            else Command?.Invoke(command);
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (!e.IsSuccess && !IsDisposed) Command?.Invoke("viewError");
        };
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                Command?.Invoke("viewError");
        };
        core.Navigate(uri);
    }

    public void Publish(object state)
    {
        if (ready && !IsDisposed) view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(state));
    }

    public void Open()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        view.Focus();
    }

    public void FocusContent()
    {
        if (Visible) { Activate(); view.Focus(); }
    }

    protected override void WndProc(ref Message m)
    {
        const int wmNcHitTest = 0x84;
        if (m.Msg == wmNcHitTest && !tray && WindowState == FormWindowState.Normal)
        {
            var point = PointToClient(new Point(m.LParam.ToInt32()));
            int edge = Padding.Left;
            bool left = point.X < edge, right = point.X >= Width - edge;
            bool top = point.Y < edge, bottom = point.Y >= Height - edge;
            int hit = top ? left ? 13 : right ? 14 : 12 :
                bottom ? left ? 16 : right ? 17 : 15 : left ? 10 : right ? 11 : 0;
            if (hit != 0) { m.Result = hit; return; }
        }
        base.WndProc(ref m);
    }
}
