using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public class SearchMatcherTests
{
    [Theory]
    [InlineData("微信", "weixin")]
    [InlineData("微信", "wx")]
    [InlineData("微信", "weix")]
    [InlineData("网易云音乐", "wyyyy")]
    [InlineData("网易云音乐", "wangyiy")]
    [InlineData("网易云音乐", "yunyinyue")]   // 从中间开始
    [InlineData("哔哩哔哩", "blbl")]
    [InlineData("重庆银行", "cq")]
    [InlineData("重庆银行", "zq")]            // 多音字的另一种读法也算
    [InlineData("长江", "changjiang")]
    [InlineData("Visual Studio Code", "vsc")]
    [InlineData("VS Code 编辑器", "vscbj")]
    [InlineData("QQ邮箱", "qqyx")]
    [InlineData("记事本", "jsb")]
    [InlineData("下载", "xia zai")]           // 中间带空格
    [InlineData("微信", "微")]
    public void Matches(string name, string q) => Assert.True(SearchMatcher.Score(name, q) > 0);

    [Theory]
    [InlineData("微信", "wxx")]
    [InlineData("微信", "xin1")]
    [InlineData("记事本", "jbs")]
    [InlineData("记事本", "笔记")]
    public void DoesNotMatch(string name, string q) => Assert.Equal(0, SearchMatcher.Score(name, q));

    [Fact]
    public void OrderIsSensible()
    {
        Assert.Equal(100, SearchMatcher.Score("微信", "微信"));
        Assert.True(SearchMatcher.Score("微信", "wx") > SearchMatcher.Score("网易云音乐", "yy"));
        Assert.True(SearchMatcher.Score("微信", "weixin") > SearchMatcher.Score("企业微信", "weixin"));
        Assert.True(SearchMatcher.Score("Code", "co") > SearchMatcher.Score("VS Code", "co"));
    }
}

public class CalculatorTests
{
    [Theory]
    [InlineData("=1200*0.8", "960")]
    [InlineData("1200*0.8", "960")]
    [InlineData("1200×80%", "960")]
    [InlineData("（1+2）×3", "9")]
    [InlineData("2^10", "1024")]
    [InlineData("2**3**2", "512")]           // 乘方右结合
    [InlineData("=10-2-3", "5")]
    [InlineData("=-3+5", "2")]
    [InlineData("1/3", "0.3333333333")]
    [InlineData("0.1+0.2", "0.3")]
    [InlineData("＝８÷２", "4")]
    public void Evaluates(string text, string expected)
    {
        Assert.True(Calculator.LooksLikeMath(text));
        Assert.True(Calculator.TryEvaluate(text, out var v));
        Assert.Equal(expected, Calculator.Format(v));
    }

    [Theory]
    [InlineData("2026-12-25")]   // 日期不算
    [InlineData("v1.0")]
    [InlineData("微信")]
    [InlineData("123")]
    [InlineData("=")]
    public void NotMath(string text) => Assert.False(Calculator.LooksLikeMath(text));

    [Theory]
    [InlineData("1/0")]
    [InlineData("(1+2")]
    [InlineData("1+")]
    [InlineData("=abc")]
    [InlineData("1..2+1")]
    public void BadInputGivesNoResult(string text) => Assert.False(Calculator.TryEvaluate(text, out _));

    [Fact]
    public void DeepNestingIsRefused() => Assert.False(Calculator.TryEvaluate("=" + new string('(', 40) + "1" + new string(')', 40), out _));
}

public sealed class UsageAndStartMenuTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private DateTime _now = new(2026, 12, 25, 10, 0, 0);

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void UsageIsSavedAndBoostIsCapped()
    {
        var u = new UsageStore(_dir, () => _now);
        for (var i = 0; i < 200; i++) u.Record("wechat");
        u.Record("notes");
        Assert.Equal(200, new UsageStore(_dir, () => _now).Count("WECHAT"));
        Assert.True(u.Boost("wechat") > u.Boost("notes"));
        Assert.True(u.Boost("wechat") <= 14);
        Assert.Equal(0, u.Boost("never"));
        Assert.Equal(["wechat"], u.Frequent(3));
    }

    [Fact]
    public void UsageFromBothProcessesAddsUp()
    {
        var ui = new UsageStore(_dir, () => _now);
        var tray = new UsageStore(_dir, () => _now);
        ui.Record("wechat");
        tray.Record("wechat"); // 托盘进程记之前先读到界面进程记的那次
        ui.Refresh();
        Assert.Equal(2, ui.Count("wechat"));
    }

    [Fact]
    public void ClipboardReplaceAllDoesNotReportRemovals()
    {
        var h = new ClipboardHistory(_dir);
        var removed = new List<string?>();
        h.RemovedByUser += removed.Add;
        h.ReplaceAll([new("a", _now), new("b", _now)]);
        Assert.Equal(2, h.Items.Count);
        h.Remove("a");
        h.Clear();
        Assert.Equal(["a", null], removed);
    }

    [Fact]
    public void BrokenUsageFileStartsEmpty()
    {
        File.WriteAllText(Path.Combine(_dir, "usage.json"), "{oops");
        Assert.Equal(0, new UsageStore(_dir).Count("x"));
    }

    [Fact]
    public void FrequentItemsRankFirstButExactNameStillWins()
    {
        var starter = new CountingStarter();
        var hub = new LauncherHub(new ConfigService(_dir), new LaunchService(starter), () => _now);
        hub.Reload();
        var a = hub.AddItem("https://a.example.com", "微信读书", "home");
        var b = hub.AddItem("https://b.example.com", "微信", "home");
        var c = hub.AddItem("https://c.example.com", "微信支付", "home");
        Assert.Equal("微信", hub.Search("wx", 5)[0].Name); // 都没用过：短的、完全对上的在前

        for (var i = 0; i < 10; i++) Assert.True(hub.Launch(c).Ok);
        var r = hub.Search("weixin", 5);
        Assert.Equal("微信支付", r[0].Name);              // 常用的排到前面
        Assert.Equal("微信", hub.Search("微信", 5)[0].Name); // 名字完全一样还是第一
        Assert.Equal(0, hub.Usage.Count(a.Id));
        hub.Launch(new Item { Id = "search", Name = "网页", Type = ItemTypes.Url, Target = "https://x.example.com" });
        Assert.Equal(0, hub.Usage.Count("search"));         // 临时条目不记
    }

    [Fact]
    public void ScansStartMenuSkippingUninstallersAndDuplicates()
    {
        var user = Directory.CreateDirectory(Path.Combine(_dir, "user")).FullName;
        var common = Directory.CreateDirectory(Path.Combine(_dir, "common")).FullName;
        Directory.CreateDirectory(Path.Combine(common, "Tencent"));
        File.WriteAllText(Path.Combine(user, "微信.lnk"), "");
        File.WriteAllText(Path.Combine(common, "Tencent", "微信.lnk"), "");
        File.WriteAllText(Path.Combine(common, "Tencent", "卸载微信.lnk"), "");
        File.WriteAllText(Path.Combine(common, "Uninstall Foo.lnk"), "");
        File.WriteAllText(Path.Combine(common, "Notes.txt"), "");
        File.WriteAllText(Path.Combine(common, "Site.url"), "");
        var found = StartMenuScanner.Scan([user, common, Path.Combine(_dir, "missing")]);
        Assert.Equal(["微信", "Site"], found.Select(f => f.Name).ToArray());
        Assert.StartsWith(user, found[0].Path);

        var hub = new LauncherHub(new ConfigService(_dir), new LaunchService(new CountingStarter()), () => _now);
        hub.Reload();
        var item = LauncherHub.StartMenuItem(found[0]);
        Assert.Equal("微信", hub.Search("wx", 5, [item])[0].Name);
        Assert.True(hub.Launch(item).Ok);
        Assert.Equal(1, hub.Usage.Count(item.Id));
    }

    [Fact]
    public void ClipboardHistoryKeepsRecentUniqueText()
    {
        var h = new ClipboardHistory(_dir);
        h.Add("a", _now);
        h.Add("b", _now.AddSeconds(1));
        h.Add("a", _now.AddSeconds(2));
        h.Add("  ", _now);
        h.Add(new string('x', ClipboardHistory.MaxChars + 1), _now);
        Assert.Equal(["a", "b"], h.Items.Select(c => c.Text).ToArray());
        for (var i = 0; i < 60; i++) h.Add("n" + i, _now);
        Assert.Equal(ClipboardHistory.MaxItems, h.Items.Count);
        Assert.Equal("n59", h.Items[0].Text);
        Assert.Equal(["n59", "n58"], h.Search("N5", 2).Select(c => c.Text).ToArray());
        Assert.False(File.Exists(h.FilePath)); // 默认不写文件
        Assert.Equal("一 二 …", ClipboardHistory.Preview("一\r\n  二\t三四五", 4));
    }

    [Fact]
    public void ClipboardHistoryPersistsOnlyWhenAsked()
    {
        var h = new ClipboardHistory(_dir);
        h.Add("first", _now);
        h.SetPersist(true);
        Assert.True(File.Exists(h.FilePath));
        h.Add("second", _now.AddMinutes(1));

        var again = new ClipboardHistory(_dir);
        again.SetPersist(true);
        Assert.Equal(["second", "first"], again.Items.Select(c => c.Text).ToArray());
        again.SetPersist(false);
        Assert.False(File.Exists(h.FilePath));
        Assert.Equal(2, again.Items.Count); // 关掉保存只删文件，内存里的还在
    }

    private sealed class CountingStarter : IProcessStarter
    {
        public void Start(System.Diagnostics.ProcessStartInfo s) { }
    }
}

public class PinyinTableTests
{
    [Fact]
    public void HasCommonAndPolyphonicReadings()
    {
        Assert.Equal("wei", PinyinTable.Readings('微')[0]);
        Assert.Contains("zhang", PinyinTable.Readings('长'));
        Assert.Contains("chang", PinyinTable.Readings('长'));
        Assert.Contains("chong", PinyinTable.Readings('重'));
        Assert.Empty(PinyinTable.Readings('a'));
        Assert.Empty(PinyinTable.Readings('，'));
    }
}
