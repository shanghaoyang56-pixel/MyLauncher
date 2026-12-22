using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace Launcher.App;

/// <summary>托盘图标和右键菜单（用 WinForms 的 NotifyIcon，最省事）。</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Icon _icon;

    public event Action? ShowPanelRequested;
    public event Action? TogglePanelRequested;
    public event Action? OpenConfigRequested;
    public event Action? OpenDataFolderRequested;
    public event Action? ReloadRequested;
    public event Action? ExitRequested;

    public TrayIcon()
    {
        _icon = CreateIcon();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("显示面板", null, (_, _) => ShowPanelRequested?.Invoke());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("打开配置文件", null, (_, _) => OpenConfigRequested?.Invoke());
        menu.Items.Add("打开配置文件夹", null, (_, _) => OpenDataFolderRequested?.Invoke());
        menu.Items.Add("重新加载配置", null, (_, _) => ReloadRequested?.Invoke());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = "MyLauncher",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) TogglePanelRequested?.Invoke();
        };
    }

    public void SetTooltip(string text) =>
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text; // NotifyIcon 提示最长 63 字

    public void ShowBalloon(string title, string text, bool isError = false) =>
        _notifyIcon.ShowBalloonTip(4000, title, text, isError ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

    /// <summary>画一个简单的圆角方块图标，第二步再换成正式的 .ico。</summary>
    private static Icon CreateIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var path = new GraphicsPath();
            const int r = 8;
            path.AddArc(1, 1, r * 2, r * 2, 180, 90);
            path.AddArc(30 - r * 2, 1, r * 2, r * 2, 270, 90);
            path.AddArc(30 - r * 2, 30 - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(1, 30 - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            using var fill = new SolidBrush(Color.FromArgb(58, 110, 165));
            g.FillPath(fill, path);
            using var font = new Font("Segoe UI", 15, FontStyle.Bold, GraphicsUnit.Pixel);
            using var textBrush = new SolidBrush(Color.White);
            var size = g.MeasureString("L", font);
            g.DrawString("L", font, textBrush, (32 - size.Width) / 2, (32 - size.Height) / 2);
        }
        var hIcon = bitmap.GetHicon();
        // Icon.FromHandle 不拥有句柄，克隆一份后释放原句柄
        using var temp = Icon.FromHandle(hIcon);
        var icon = (Icon)temp.Clone();
        Interop.NativeMethods.DestroyIcon(hIcon);
        return icon;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
