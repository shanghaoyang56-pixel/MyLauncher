using System.Globalization;
using System.Text.RegularExpressions;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>
/// 一句话建任务：“明天下午3点 交周报 #工作 @重要 !高 每周”。
/// 日期、时间、重复只在句首，或者前后有空格单独写时才识别，
/// 所以“总结今天的会议”不会被当成日期。
/// </summary>
public static partial class QuickAddParser
{
    private const string DateWords = @"今天|明天|大后天|后天|今晚|明晚|下周[一二三四五六日天]|(?:本周|这周|周|星期)[一二三四五六日天]|\d{4}-\d{1,2}-\d{1,2}|\d{1,2}月\d{1,2}[日号]";
    private const string TimeWords = @"(?:凌晨|早上|上午|中午|下午|晚上)?\s?(?:[01]?\d|2[0-3])(?:[:：][0-5]\d|点(?:半|[0-5]?\d分?)?)";
    private const string RepeatWords = @"每天|每个?工作日|每周[一二三四五六日天]|每周|每个?月";

    [GeneratedRegex($@"^(?:(?<date>{DateWords})|(?<time>{TimeWords})|(?<repeat>{RepeatWords}))(?<rest>.*)$", RegexOptions.Singleline)]
    private static partial Regex Prefix();

    [GeneratedRegex(@"(?<=^|\s)(?:(?<kind>[#@])(?<v>[^\s#@!]+)|[!！](?<p>[高中低0-3]))(?=\s|$)")]
    private static partial Regex Marks();

    [GeneratedRegex(@"^\d{1,2}/\d{1,2}$")]
    private static partial Regex SlashDate();

    [GeneratedRegex(@"(?<=^|\s)([今明])晚(?=\s*\d{1,2}[点:：])")]
    private static partial Regex Tonight();

    public static TaskItem Parse(string text, DateTime now)
    {
        var task = new TaskItem();
        var s = Marks().Replace(text.Trim(), m =>
        {
            if (m.Groups["p"].Success)
                task.Priority = m.Groups["p"].Value switch { "高" or "3" => 3, "中" or "2" => 2, "低" or "1" => 1, _ => 0 };
            else if (m.Groups["kind"].Value == "#") task.Project = m.Groups["v"].Value;
            else if (!task.Tags.Contains(m.Groups["v"].Value)) task.Tags.Add(m.Groups["v"].Value);
            return "";
        }).Trim();
        s = Tonight().Replace(s, "$1天晚上"); // “今晚9点”是 21 点

        // 句首可以连写：“明天下午3点开会”
        while (Prefix().Match(s) is { Success: true } m && Take(task, m, now)) s = m.Groups["rest"].Value.TrimStart(' ', '，', ',');

        // 其他位置要单独成词
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        for (var i = words.Count - 1; i >= 0; i--)
        {
            var w = words[i];
            if (SlashDate().IsMatch(w) && task.Due is null)
            {
                var md = w.Split('/');
                if (MonthDay(int.Parse(md[0]), int.Parse(md[1]), now) is { } sd) { task.Due = sd; words.RemoveAt(i); }
                continue;
            }
            var rest = w;
            var draft = new TaskItem { Due = task.Due, Time = task.Time, Repeat = task.Repeat };
            while (rest.Length > 0 && Prefix().Match(rest) is { Success: true } m && Take(draft, m, now)) rest = m.Groups["rest"].Value;
            if (rest.Length > 0) continue;
            (task.Due, task.Time, task.Repeat) = (draft.Due, draft.Time, draft.Repeat);
            words.RemoveAt(i);
        }

        // 全是标记、没剩下标题时，原话当标题
        task.Title = words.Count > 0 ? string.Join(' ', words) : text.Trim();
        var today = DateOnly.FromDateTime(now);
        if (task.Time is { } t && task.Due is null)
            task.Due = today.ToDateTime(t) > now ? today : today.AddDays(1); // 只写了时间：过了就算明天
        if (task.Repeat is not null) task.Due ??= today;
        return task;
    }

    private static bool Take(TaskItem task, Match m, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        if (m.Groups["date"] is { Success: true } d)
        {
            if (task.Due is not null || ParseDate(d.Value, now) is not { } date) return false;
            task.Due = date;
            if (d.Value is "今晚" or "明晚")
                task.Time ??= new TimeOnly(20, 0);
            return true;
        }
        if (m.Groups["time"] is { Success: true } t)
        {
            if (task.Time is not null || ParseTime(t.Value) is not { } time) return false;
            task.Time = time;
            return true;
        }
        if (task.Repeat is not null) return false;
        var r = m.Groups["repeat"].Value;
        task.Repeat = r switch
        {
            "每天" => TaskRepeats.Daily,
            _ when r.EndsWith("工作日") => TaskRepeats.Workdays,
            _ when r.StartsWith("每周") => TaskRepeats.Weekly,
            _ => TaskRepeats.Monthly,
        };
        if (r.Length == 3 && r.StartsWith("每周")) task.Due ??= Upcoming(today, Weekday(r[2]));
        if (task.Repeat == TaskRepeats.Workdays && today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            task.Due ??= Upcoming(today, DayOfWeek.Monday);
        return true;
    }

    /// <summary>界面和接口里单独填日期时也用它，认不出返回 null。</summary>
    public static DateOnly? ParseDate(string? text, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var s = text?.Trim() ?? "";
        switch (s)
        {
            case "": return null;
            case "今天" or "今晚": return today;
            case "明天" or "明晚": return today.AddDays(1);
            case "后天": return today.AddDays(2);
            case "大后天": return today.AddDays(3);
        }
        if (s.StartsWith("下周") && s.Length == 3)
        {
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) + 7);
            return monday.AddDays(((int)Weekday(s[2]) + 6) % 7);
        }
        if (s.Length is 2 or 3 && "一二三四五六日天".Contains(s[^1]) && (s.Contains('周') || s.StartsWith("星期")))
            return Upcoming(today, Weekday(s[^1]));
        if (DateOnly.TryParseExact(s, ["yyyy-M-d", "yyyy/M/d", "yyyy.M.d", "yyyy年M月d日"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var full))
            return full;
        var md = s.TrimEnd('日', '号').Split('月', '/', '-', '.');
        return md.Length == 2 && int.TryParse(md[0], out var mo) && int.TryParse(md[1], out var da) ? MonthDay(mo, da, now) : null;
    }

    public static TimeOnly? ParseTime(string? text)
    {
        var s = (text ?? "").Replace(" ", "").Replace('：', ':');
        if (s.Length == 0) return null;
        var period = "";
        foreach (var p in new[] { "凌晨", "早上", "上午", "中午", "下午", "晚上" })
            if (s.StartsWith(p)) { period = p; s = s[2..]; break; }
        var half = s.EndsWith("点半");
        s = s.Replace("点半", ":30").Replace('点', ':').TrimEnd('分').TrimEnd(':');
        var parts = s.Split(':');
        if (parts.Length > 2 || !int.TryParse(parts[0], out var h)) return null;
        var min = 0;
        if (!half && parts.Length == 2 && !int.TryParse(parts[1], out min)) return null;
        if (half) min = 30;
        if (period is "下午" or "晚上" && h is >= 1 and < 12) h += 12;
        if (period == "中午" && h is >= 1 and < 4) h += 12;
        return h is >= 0 and < 24 && min is >= 0 and < 60 ? new TimeOnly(h, min) : null;
    }

    private static DateOnly? MonthDay(int month, int day, DateTime now)
    {
        // 已经过去的日子算明年；2 月 29 日这类找最近的有效年份
        for (var y = now.Year; y <= now.Year + 4; y++)
            if (month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(y, month) &&
                new DateOnly(y, month, day) is var d && d >= DateOnly.FromDateTime(now))
                return d;
        return null;
    }

    private static DayOfWeek Weekday(char c) => (DayOfWeek)("日一二三四五六".IndexOf(c == '天' ? '日' : c));

    private static DateOnly Upcoming(DateOnly from, DayOfWeek day) => from.AddDays(((int)day - (int)from.DayOfWeek + 7) % 7);
}
