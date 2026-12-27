using System.Globalization;
using System.Text;

namespace Launcher.Core.Services;

/// <summary>某一刻量到的内存。字节数，没量到的是 null。</summary>
public sealed record MemorySample(DateTime At, long WorkingSet, long Private, long Managed, long Committed);

/// <summary>设置里“内存明细”的数字，能拼成一段文字复制出去。</summary>
public sealed class MemoryReport
{
    public required MemorySample Now { get; init; }
    /// <summary>上一次窗口收起、回收完之后量的，常驻托盘时就是这个数（界面和托盘在同一个进程时用）。</summary>
    public MemorySample? Idle { get; init; }
    /// <summary>界面单独一个进程时，托盘进程现在的内存；这时 Now 是界面进程的。</summary>
    public MemorySample? Tray { get; init; }
    public bool WindowOpen { get; init; }
    public int Items { get; init; }
    public int StartMenuItems { get; init; }
    public int ClipboardItems { get; init; }
    public long ClipboardChars { get; init; }
    public int Tasks { get; init; }
    public int IconFiles { get; init; }
    public long IconBytes { get; init; }
    public int Threads { get; init; }
    public int Handles { get; init; }
    public long JitMethods { get; init; }
    public TimeSpan JitTime { get; init; }
    public bool Precompiled { get; init; }
    public TimeSpan Uptime { get; init; }
    public string Runtime { get; init; } = "";

    public static string Mb(long bytes) => MbOf(Math.Max(0, bytes));

    private static string MbOf(long bytes) => (bytes / 1048576.0).ToString(bytes < 10 * 1048576L ? "0.0" : "0", CultureInfo.InvariantCulture) + " MB";

    /// <summary>界面上一行一行显示的：(名字, 数值)。</summary>
    public IReadOnlyList<(string Name, string Value)> Rows()
    {
        var rows = new List<(string, string)>();
        if (Tray is { } tray)
        {
            rows.Add(("托盘进程（常驻）", $"{Mb(tray.WorkingSet)}，程序自己用 {Mb(tray.Managed)}"));
            rows.Add(("界面进程（收起后退出）", $"{Mb(Now.WorkingSet)}，程序自己用 {Mb(Now.Managed)}"));
            rows.Add(("专用内存", $"托盘 {Mb(tray.Private)}，界面 {Mb(Now.Private)}"));
        }
        else
        {
            if (Idle is { } idle)
                rows.Add(("收起后（常驻）", $"{Mb(idle.WorkingSet)}，程序自己用 {Mb(idle.Managed)}"));
            else
                rows.Add(("收起后（常驻）", "还没量到，窗口收起后大约 50 秒会量一次"));
            rows.Add((WindowOpen ? "现在（窗口开着）" : "现在", $"{Mb(Now.WorkingSet)}，程序自己用 {Mb(Now.Managed)}"));
            rows.Add(("专用内存", Mb(Now.Private)));
        }
        rows.Add(("条目", $"{Items} 个，开始菜单 {StartMenuItems} 个"));
        rows.Add(("剪贴板历史", $"{ClipboardItems} 条，{ClipboardChars:N0} 字"));
        rows.Add(("任务", $"{Tasks} 个"));
        rows.Add(("图标缓存（硬盘）", $"{IconFiles} 个，{Mb(IconBytes)}"));
        rows.Add(("线程 / 句柄", $"{Threads} / {Handles}"));
        rows.Add(("临时编译", $"{JitMethods:N0} 个方法，{JitTime.TotalMilliseconds:0} ms" + (Precompiled ? "（已预编译）" : "（没预编译）")));
        return rows;
    }

    /// <summary>复制出去的整段文字。</summary>
    public string ToText()
    {
        var b = new StringBuilder();
        b.AppendLine($"MyLauncher 内存明细（{Now.At:yyyy-MM-dd HH:mm}，已运行 {(int)Uptime.TotalHours} 小时 {Uptime.Minutes} 分）");
        foreach (var (name, value) in Rows()) b.AppendLine($"{name}：{value}");
        b.Append($"已提交：{Mb(Now.Committed)}；运行时：{Runtime}");
        return b.ToString();
    }
}
