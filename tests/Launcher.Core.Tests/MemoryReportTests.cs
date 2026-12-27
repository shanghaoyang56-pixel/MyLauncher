using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public class MemoryReportTests
{
    private static MemorySample S(double ws, double managed) =>
        new(new DateTime(2026, 12, 26, 3, 0, 0), (long)(ws * 1048576), (long)(ws * 1048576), (long)(managed * 1048576), (long)(ws * 1048576));

    [Fact]
    public void TextHasIdleAndNow()
    {
        var r = new MemoryReport
        {
            Now = S(92, 8.4), Idle = S(31, 3.2), WindowOpen = true, Items = 24, StartMenuItems = 180,
            ClipboardItems = 12, ClipboardChars = 3400, JitMethods = 5200, JitTime = TimeSpan.FromMilliseconds(830),
            Uptime = TimeSpan.FromMinutes(75), Runtime = ".NET 10",
        };
        var text = r.ToText();
        Assert.Contains("收起后（常驻）：31 MB，程序自己用 3.2 MB", text);
        Assert.Contains("现在（窗口开着）：92 MB", text);
        Assert.Contains("开始菜单 180 个", text);
        Assert.Contains("3,400 字", text);
        Assert.Contains("（没预编译）", text);
        Assert.Contains("已运行 1 小时 15 分", text);
    }

    [Fact]
    public void SaysWhenIdleNotMeasuredYet()
    {
        var r = new MemoryReport { Now = S(40, 5) };
        Assert.Contains("还没量到", r.ToText());
        Assert.Equal("0.5 MB", MemoryReport.Mb(524288));
        Assert.Equal("0.0 MB", MemoryReport.Mb(-1363148)); // 读数出错时不显示负数
    }

    [Fact]
    public void SeparateProcessesShowBoth()
    {
        var text = new MemoryReport { Now = S(70, 4), Tray = S(12, 1.5) }.ToText();
        Assert.Contains("托盘进程（常驻）：12 MB，程序自己用 1.5 MB", text);
        Assert.Contains("界面进程（收起后退出）：70 MB", text);
        Assert.DoesNotContain("收起后（常驻）", text);
    }

    [Fact]
    public void DefaultConfigUsesTwoProcessesAndShortKeepAlive()
    {
        var s = ConfigService.Parse(DefaultConfig.Json).Config.Settings;
        Assert.True(s.SeparateUiProcess);
        Assert.Equal(20, s.UiKeepAliveSeconds);
        var round = ConfigService.Parse(ConfigService.ToJson(ConfigService.Parse(DefaultConfig.Json).Config)).Config.Settings;
        Assert.Equal(20, round.UiKeepAliveSeconds);
    }
}
