using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Launcher.App.Services;

/// <summary>桌面上开着的一个窗口：标题、属于哪个程序。</summary>
public sealed record OpenWindow(IntPtr Handle, string Title, string App, string? ExePath);

/// <summary>
/// 列出任务栏上能看到的那些窗口，搜索框里可以搜到并切过去。
/// 不算：隐藏的、没有标题的、工具小窗、别的窗口弹出来的子窗口、被系统藏起来的（其他虚拟桌面、挂起的应用），以及启动器自己。
/// 结果缓存 2 秒，打字时不会每个字都重新列一遍。
/// </summary>
public static class WindowList
{
    private static IReadOnlyList<OpenWindow> _cache = [];
    private static DateTime _at = DateTime.MinValue;
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    public static void Invalidate() => _at = DateTime.MinValue;

    /// <summary>窗口关掉、回收内存时把缓存的标题和程序名都丢掉。</summary>
    public static void Clear()
    {
        _cache = [];
        _at = DateTime.MinValue;
        Names.Clear();
    }

    public static IReadOnlyList<OpenWindow> Get()
    {
        if (DateTime.UtcNow - _at < TimeSpan.FromSeconds(2)) return _cache;
        var list = new List<OpenWindow>();
        var self = (uint)Environment.ProcessId;
        Native.EnumWindows((h, _) =>
        {
            if (list.Count >= 200) return false;
            if (!Native.IsWindowVisible(h) || Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return true;
            var ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && (ex & Native.WS_EX_APPWINDOW) == 0) return true;
            if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            var len = Native.GetWindowTextLength(h);
            if (len == 0) return true;
            var sb = new StringBuilder(len + 1);
            Native.GetWindowText(h, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length == 0 || title is "Program Manager" or "Windows 输入体验" or "Windows Input Experience") return true;
            Native.GetWindowThreadProcessId(h, out var pid);
            if (pid == self) return true;
            var exe = ExePath(pid);
            list.Add(new OpenWindow(h, title, AppName(exe), exe));
            return true;
        }, IntPtr.Zero);
        _cache = list;
        _at = DateTime.UtcNow;
        return list;
    }

    /// <summary>切到这个窗口：最小化了就先还原。</summary>
    public static bool Activate(IntPtr h)
    {
        if (!Native.IsWindow(h)) return false;
        if (Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);
        return Native.SetForegroundWindow(h);
    }

    private static string? ExePath(uint pid)
    {
        var p = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (p == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return Native.QueryFullProcessImageName(p, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { Native.CloseHandle(p); }
    }

    /// <summary>程序的名字：先用文件说明（“Microsoft Edge”“微信”），没有就用文件名。</summary>
    private static string AppName(string? exe)
    {
        if (exe is null) return "";
        if (Names.TryGetValue(exe, out var n)) return n;
        try { n = FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim() ?? ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { n = ""; }
        if (n.Length == 0) n = Path.GetFileNameWithoutExtension(exe);
        if (Names.Count > 500) Names.Clear();
        return Names[exe] = n;
    }

    private static class Native
    {
        public const int GW_OWNER = 4;
        public const int GWL_EXSTYLE = -20;
        public const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
        public const int DWMWA_CLOAKED = 14;
        public const int SW_RESTORE = 9;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        public delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, int cmd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder text, int max);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr p, int flags, StringBuilder name, ref int size);
    }
}
