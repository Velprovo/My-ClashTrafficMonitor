using System.Windows;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace ClashTrafficMonitor.Services;

public enum TrayStatusVisual
{
    Waiting,
    Monitoring,
    Alert
}

public sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ToolStripMenuItem _statusItem;
    private readonly Forms.ToolStripMenuItem _toggleAlertItem;
    private Drawing.Icon? _currentIcon;

    public event Action? OpenRequested;
    public event Action? RefreshSubscriptionsRequested;
    public event Action? ToggleAlertsRequested;
    public event Action? ExitRequested;

    public TrayService()
    {
        var menu = new Forms.ContextMenuStrip();
        var openItem = new Forms.ToolStripMenuItem("打开主界面");
        openItem.Font = new Drawing.Font(openItem.Font, Drawing.FontStyle.Bold);
        openItem.Click += (_, _) => OpenRequested?.Invoke();

        _statusItem = new Forms.ToolStripMenuItem("状态: 等待 Clash 启动") { Enabled = false };
        var refreshSubItem = new Forms.ToolStripMenuItem("刷新订阅信息");
        refreshSubItem.Click += (_, _) => RefreshSubscriptionsRequested?.Invoke();

        _toggleAlertItem = new Forms.ToolStripMenuItem("暂停异常预警");
        _toggleAlertItem.Click += (_, _) => ToggleAlertsRequested?.Invoke();

        var exitItem = new Forms.ToolStripMenuItem("退出监控");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(openItem);
        menu.Items.Add(_statusItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(refreshSubItem);
        menu.Items.Add(_toggleAlertItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _currentIcon = CreateTrayIcon(TrayStatusVisual.Waiting);
        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _currentIcon,
            Text = "Clash 流量监控 · 等待 Clash 启动",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke();
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                OpenRequested?.Invoke();
        };
    }

    public void UpdateStatus(TrayStatusVisual visual, string tooltipText, string menuStatusText, bool alertsEnabled)
    {
        void Apply()
        {
            var newIcon = CreateTrayIcon(visual);
            var oldIcon = _currentIcon;
            _currentIcon = newIcon;
            _notifyIcon.Icon = newIcon;
            oldIcon?.Dispose();

            // NotifyIcon.Text limit is 63 chars on older Windows shells; keep safe under 63
            _notifyIcon.Text = tooltipText.Length > 62 ? tooltipText[..59] + "..." : tooltipText;
            _statusItem.Text = menuStatusText;
            _toggleAlertItem.Text = alertsEnabled ? "暂停异常预警" : "启用异常预警";
        }

        if (System.Windows.Application.Current?.Dispatcher?.CheckAccess() == false)
            System.Windows.Application.Current.Dispatcher.BeginInvoke(Apply);
        else
            Apply();
    }

    public void ShowAlertNotification(string title, string message)
    {
        void Apply()
        {
            try
            {
                _notifyIcon.ShowBalloonTip(6000, title, message, Forms.ToolTipIcon.Warning);
            }
            catch
            {
                // Ignore balloon notification failure
            }
        }

        if (System.Windows.Application.Current?.Dispatcher?.CheckAccess() == false)
            System.Windows.Application.Current.Dispatcher.BeginInvoke(Apply);
        else
            Apply();
    }

    private static Drawing.Icon CreateTrayIcon(TrayStatusVisual visual)
    {
        using var bmp = new Drawing.Bitmap(32, 32, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);

            var bgColor = visual switch
            {
                TrayStatusVisual.Monitoring => Drawing.Color.FromArgb(0, 103, 192),
                TrayStatusVisual.Alert => Drawing.Color.FromArgb(220, 38, 38),
                _ => Drawing.Color.FromArgb(100, 116, 139)
            };

            using (var path = CreateRoundedRect(new Drawing.RectangleF(2, 2, 28, 28), 7))
            using (var brush = new Drawing.SolidBrush(bgColor))
            {
                g.FillPath(brush, path);
            }

            // Up/down arrows representing upload/download traffic
            using var pen = new Drawing.Pen(Drawing.Color.White, 2.4f)
            {
                StartCap = Drawing2D.LineCap.Round,
                EndCap = Drawing2D.LineCap.Round,
                LineJoin = Drawing2D.LineJoin.Round
            };
            // Up arrow (left)
            g.DrawLine(pen, 11, 22, 11, 10);
            g.DrawLine(pen, 7.5f, 13.5f, 11, 10);
            g.DrawLine(pen, 14.5f, 13.5f, 11, 10);
            // Down arrow (right)
            g.DrawLine(pen, 21, 10, 21, 22);
            g.DrawLine(pen, 17.5f, 18.5f, 21, 22);
            g.DrawLine(pen, 24.5f, 18.5f, 21, 22);

            // Corner status dot
            var dotColor = visual switch
            {
                TrayStatusVisual.Monitoring => Drawing.Color.FromArgb(52, 211, 153),
                TrayStatusVisual.Alert => Drawing.Color.FromArgb(251, 191, 36),
                _ => Drawing.Color.FromArgb(203, 213, 225)
            };
            using (var border = new Drawing.SolidBrush(Drawing.Color.White))
                g.FillEllipse(border, 21, 21, 10, 10);
            using (var dot = new Drawing.SolidBrush(dotColor))
                g.FillEllipse(dot, 22.5f, 22.5f, 7, 7);
        }

        var hIcon = bmp.GetHicon();
        var icon = (Drawing.Icon)Drawing.Icon.FromHandle(hIcon).Clone();
        DestroyIcon(hIcon);
        return icon;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern bool DestroyIcon(IntPtr handle);

    private static Drawing2D.GraphicsPath CreateRoundedRect(Drawing.RectangleF rect, float radius)
    {
        float d = radius * 2;
        var path = new Drawing2D.GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _currentIcon?.Dispose();
    }
}
