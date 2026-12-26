using System.Runtime.InteropServices;
using System.Windows.Interop;
using Launcher.App.Interop;

namespace Launcher.App;

/// <summary>托盘图标、右键菜单和系统通知。直接调系统接口，不加载 WinForms。</summary>
public sealed class TrayIcon : IDisposable
{
    private const uint WM_TRAY = 0x8001;
    private const int WM_TIMECHANGE = 0x001E, WM_POWERBROADCAST = 0x0218, PBT_APMRESUMEAUTOMATIC = 0x12, PBT_APMRESUMESUSPEND = 0x7;
    private const uint WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, NIN_BALLOONUSERCLICK = 0x0405;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10;

    private readonly HwndSource _window;
    private readonly uint _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
    private NativeMethods.NOTIFYICONDATA _data;
    private readonly List<(string Text, Action? Run)> _menu;

    public event Action? Clicked;
    public event Action? BalloonClicked;
    /// <summary>电脑从睡眠醒来，或者系统时间被改了。这个窗口是隐藏的顶层窗口，能收到这两种广播。</summary>
    public event Action? ClockChanged;

    public TrayIcon(List<(string Text, Action? Run)> menu)
    {
        _menu = menu;
        // 要用普通的隐藏窗口：纯消息窗口收不到“资源管理器重启了”的广播，图标会丢
        _window = new HwndSource(new HwndSourceParameters("MyLauncher.Tray") { WindowStyle = unchecked((int)0x80000000), Width = 0, Height = 0 });
        _window.AddHook(WndProc);

        const int applicationIcon = 32512; // 编译时嵌入的 app.ico
        var icon = NativeMethods.LoadImage(NativeMethods.GetModuleHandle(null), applicationIcon, 1, 0, 0, 0x40);
        if (icon == IntPtr.Zero) icon = NativeMethods.LoadImage(IntPtr.Zero, applicationIcon, 1, 0, 0, 0x8040); // 用 dotnet xx.dll 启动时没有嵌入图标
        _data = new NativeMethods.NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(), hWnd = _window.Handle, uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP, uCallbackMessage = WM_TRAY, hIcon = icon,
            szTip = "MyLauncher", szInfo = "", szInfoTitle = "",
        };
        NativeMethods.Shell_NotifyIcon(NIM_ADD, ref _data);
    }

    public void SetTooltip(string text)
    {
        _data.szTip = Cut(text, 127);
        _data.uFlags = NIF_TIP;
        NativeMethods.Shell_NotifyIcon(NIM_MODIFY, ref _data);
    }

    public void ShowBalloon(string title, string text, bool isError = false)
    {
        var d = _data;
        d.uFlags = NIF_INFO;
        d.szInfoTitle = Cut(title, 63);
        d.szInfo = Cut(text, 255);
        d.dwInfoFlags = isError ? 2u : 1u;
        NativeMethods.Shell_NotifyIcon(NIM_MODIFY, ref d);
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..(max - 1)] + "…" : s;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == _taskbarCreated)
        {
            _data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            NativeMethods.Shell_NotifyIcon(NIM_ADD, ref _data);
        }
        else if (msg == WM_TIMECHANGE || (msg == WM_POWERBROADCAST && wParam.ToInt64() is PBT_APMRESUMEAUTOMATIC or PBT_APMRESUMESUSPEND))
        {
            ClockChanged?.Invoke();
        }
        else if ((uint)msg == WM_TRAY)
        {
            handled = true;
            switch ((uint)(lParam.ToInt64() & 0xFFFF))
            {
                case WM_LBUTTONUP: Clicked?.Invoke(); break;
                case WM_RBUTTONUP: ShowMenu(); break;
                case NIN_BALLOONUSERCLICK: BalloonClicked?.Invoke(); break;
            }
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        var menu = NativeMethods.CreatePopupMenu();
        for (var i = 0; i < _menu.Count; i++)
            NativeMethods.AppendMenu(menu, _menu[i].Run is null ? 0x800u : 0u, i + 1, _menu[i].Text);
        NativeMethods.GetCursorPos(out var p);
        NativeMethods.SetForegroundWindow(_window.Handle); // 不这样做，点别处菜单不会消失
        var picked = NativeMethods.TrackPopupMenuEx(menu, 0x100 | 0x2 | 0x20, p.X, p.Y, _window.Handle, IntPtr.Zero);
        NativeMethods.PostMessage(_window.Handle, 0, 0, 0);
        NativeMethods.DestroyMenu(menu);
        if (picked > 0) _menu[picked - 1].Run?.Invoke();
    }

    public void Dispose()
    {
        NativeMethods.Shell_NotifyIcon(NIM_DELETE, ref _data);
        _window.Dispose();
    }
}
