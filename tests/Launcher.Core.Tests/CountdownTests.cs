using System.Text.Json.Nodes;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public class CountdownTests
{
    private static readonly DateOnly Today = new(2026, 12, 26);

    [Fact]
    public void ReadsAndSortsUpcomingFirst()
    {
        var node = JsonNode.Parse("""
        { "countdowns": [
            { "title": "过去的", "date": "2026-12-20" },
            { "title": "远的", "date": "2027-06-01" },
            { "title": "近的", "date": "2027-01-05" },
            { "title": "今天", "date": "2026-12-26" },
            { "title": "", "date": "2027-01-01" },
            { "title": "坏日期", "date": "明年" }
        ] }
        """);
        var sorted = Countdowns.Sorted(Countdowns.Read(node), Today);
        Assert.Equal(["今天", "近的", "远的", "过去的"], sorted.Select(c => c.Title).ToArray());
        Assert.Equal(["就是今天", "10 天", "157 天", "已过 6 天"], sorted.Select(c => Countdowns.Label(c.DaysFrom(Today))).ToArray());
        Assert.Empty(Countdowns.Read(JsonNode.Parse("{}")));
    }

    [Fact]
    public void RoundTripsThroughJson()
    {
        var items = new[] { new Countdown("软考", new DateOnly(2027, 5, 23)) };
        var back = Countdowns.Read(new JsonObject { ["countdowns"] = Countdowns.ToJson(items) });
        Assert.Equal(items, back);
    }

    [Theory]
    [InlineData("2027-5-23")]
    [InlineData("2027/05/23")]
    [InlineData("2027.5.23")]
    [InlineData("2027年5月23日")]
    public void ParsesCommonDateForms(string text)
    {
        Assert.True(Countdowns.TryParseDate(text, out var d));
        Assert.Equal(new DateOnly(2027, 5, 23), d);
    }

    [Fact]
    public void MonthGridStartsOnMonday()
    {
        var weeks = MonthGrid.Build(2026, 12); // 2026-12-01 是星期二
        Assert.Equal(5, weeks.Count);
        Assert.Null(weeks[0][0]);
        Assert.Equal(new DateOnly(2026, 12, 1), weeks[0][1]);
        Assert.Equal(new DateOnly(2026, 12, 31), weeks[4][3]);
        Assert.Null(weeks[4][4]);
        Assert.Equal(6, MonthGrid.Build(2026, 8).Count); // 8 月 1 日是周六，31 天占 6 行
        Assert.Equal(4, MonthGrid.Build(2027, 2).Count);  // 2027 年 2 月 1 日是周一，正好 4 行
    }
}
