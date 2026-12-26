using System.Diagnostics;

namespace Launcher.App.Services;

/// <summary>
/// 找本机文件：装了 Everything 就交给它（秒出结果），没装就用资源管理器的搜索。
/// 只负责把搜索打开，结果在 Everything 或资源管理器的窗口里看。
/// </summary>
public static class FileSearch
{
    private static string? _everything;
    private static DateTime _checkedAt = DateTime.MinValue;

    /// <summary>Everything.exe 的位置，找不到返回 null。结果缓存 5 分钟。</summary>
    public static string? Everything
    {
        get
        {
            if (DateTime.UtcNow - _checkedAt < TimeSpan.FromMinutes(5)) return _everything;
            _checkedAt = DateTime.UtcNow;
            return _everything = FindEverything();
        }
    }

    private static string? FindEverything()
    {
        foreach (var name in new[] { "Everything", "Everything64" })
            foreach (var p in Process.GetProcessesByName(name))
                using (p)
                {
                    try { if (p.MainModule?.FileName is { } f && File.Exists(f)) return f; }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                }
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        };
        foreach (var root in roots.Where(r => r.Length > 0))
            foreach (var sub in new[] { "Everything", "Everything 1.5a" })
                foreach (var exe in new[] { "Everything.exe", "Everything64.exe" })
                {
                    var f = Path.Combine(root, sub, exe);
                    if (File.Exists(f)) return f;
                }
        return null;
    }

    public static bool Open(string query, out string? error)
    {
        error = null;
        var q = query.Replace("\"", "").Trim();
        try
        {
            if (Everything is { } exe)
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, ArgumentList = { "-search", q } })?.Dispose();
            else
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var uri = $"search-ms:query={Uri.EscapeDataString(q)}&crumb=location:{Uri.EscapeDataString(home)}";
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
            }
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            error = "打不开文件搜索：" + ex.Message;
            return false;
        }
    }
}
