using System.Globalization;
using System.Text.Json.Nodes;

namespace Launcher.Core.Services;

/// <summary>倒计时里的一条：名字和日期。</summary>
public sealed record Countdown(string Title, DateOnly Date)
{
    /// <summary>离今天还有几天；今天是 0，已经过去是负数。</summary>
    public int DaysFrom(DateOnly today) => Date.DayNumber - today.DayNumber;
}

/// <summary>
/// 倒计时卡片的数据，存在 widgets.json 的 countdowns 里：[{ "title": "软考", "date": "2027-05-23" }]。
/// 没到的按日期从近到远排在前面，过了的排在最后。
/// </summary>
public static class Countdowns
{
    public const int Max = 20;

    public static IReadOnlyList<Countdown> Read(JsonNode? widgets)
    {
        var list = new List<Countdown>();
        if (widgets?["countdowns"] is not JsonArray arr) return list;
        foreach (var n in arr)
        {
            var title = n?["title"]?.ToString()?.Trim() ?? "";
            if (title.Length == 0 || !DateOnly.TryParseExact(n?["date"]?.ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) continue;
            list.Add(new Countdown(title.Length > 30 ? title[..30] : title, d));
            if (list.Count >= Max) break;
        }
        return list;
    }

    public static IReadOnlyList<Countdown> Sorted(IEnumerable<Countdown> items, DateOnly today) =>
        items.OrderBy(c => c.DaysFrom(today) < 0 ? 1 : 0).ThenBy(c => Math.Abs(c.DaysFrom(today))).ToList();

    public static JsonArray ToJson(IEnumerable<Countdown> items)
    {
        var arr = new JsonArray();
        foreach (var c in items.Take(Max)) arr.Add((JsonNode)new JsonObject { ["title"] = c.Title, ["date"] = c.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        return arr;
    }

    /// <summary>卡片右边写的字：还有几天、今天、已过几天。</summary>
    public static string Label(int days) => days > 0 ? $"{days} 天" : days == 0 ? "就是今天" : $"已过 {-days} 天";

    /// <summary>“2027-5-23”“2027/05/23”“2027年5月23日”都认。</summary>
    public static bool TryParseDate(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text.Trim(), ["yyyy-M-d", "yyyy/M/d", "yyyy.M.d", "yyyy年M月d日"], CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}

/// <summary>月历：一行一周，周一在前，不是这个月的日子是 null。</summary>
public static class MonthGrid
{
    public static IReadOnlyList<DateOnly?[]> Build(int year, int month)
    {
        var first = new DateOnly(year, month, 1);
        var lead = ((int)first.DayOfWeek + 6) % 7; // 周一是 0
        var days = DateTime.DaysInMonth(year, month);
        var weeks = new List<DateOnly?[]>();
        var week = new DateOnly?[7];
        for (var i = 0; i < lead; i++) week[i] = null;
        var col = lead;
        for (var d = 1; d <= days; d++)
        {
            week[col++] = new DateOnly(year, month, d);
            if (col == 7) { weeks.Add(week); week = new DateOnly?[7]; col = 0; }
        }
        if (col > 0) weeks.Add(week);
        return weeks;
    }
}
