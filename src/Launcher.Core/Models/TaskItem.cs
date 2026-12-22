using System.Globalization;

namespace Launcher.Core.Models;

/// <summary>一条任务，存在 tasks.json。</summary>
public sealed class TaskItem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Notes { get; set; }

    /// <summary>todo / doing / done</summary>
    public string Status { get; set; } = TaskStatuses.Todo;

    /// <summary>0 没有，1 低，2 中，3 高</summary>
    public int Priority { get; set; }

    public string? Project { get; set; }
    public List<string> Tags { get; set; } = [];

    public DateOnly? Due { get; set; }
    /// <summary>到点提醒；只有写了日期才有意义。</summary>
    public TimeOnly? Time { get; set; }

    /// <summary>daily / workdays / weekly / monthly，空表示不重复</summary>
    public string? Repeat { get; set; }

    public List<TaskStep> Steps { get; set; } = [];

    public DateTime Created { get; set; }
    public DateTime? Completed { get; set; }

    /// <summary>删除时间。删掉的任务留 30 天，可以恢复。</summary>
    public DateTime? Deleted { get; set; }

    /// <summary>已经为哪个时间点提醒过，改了时间会重新提醒。</summary>
    public DateTime? Reminded { get; set; }

    /// <summary>"api" 表示由 AI 或其他程序通过接口添加。</summary>
    public string? Source { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDone => Status == TaskStatuses.Done;

    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? DueAt => Due is { } d && Time is { } t ? d.ToDateTime(t) : null;

    public bool IsOverdue(DateTime now) =>
        !IsDone && Due is { } d && (d < DateOnly.FromDateTime(now) || DueAt is { } at && at < now);
}

public sealed class TaskStep
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

public static class TaskStatuses
{
    public const string Todo = "todo";
    public const string Doing = "doing";
    public const string Done = "done";
    public static bool IsKnown(string? s) => s is Todo or Doing or Done;
}

public static class TaskRepeats
{
    public const string Daily = "daily";
    public const string Workdays = "workdays";
    public const string Weekly = "weekly";
    public const string Monthly = "monthly";
    public static bool IsKnown(string? s) => s is Daily or Workdays or Weekly or Monthly;

    public static string Label(string? s) => s switch
    {
        Daily => "每天", Workdays => "工作日", Weekly => "每周", Monthly => "每月", _ => "不重复",
    };

    /// <summary>从 due 往后推，直到日期晚于 after（隔了几期没做也只生成一条）。</summary>
    public static DateOnly Next(string repeat, DateOnly due, DateOnly after)
    {
        var step = 0;
        var d = due;
        do
        {
            step++;
            d = repeat switch
            {
                Weekly => due.AddDays(7 * step),
                Monthly => due.AddMonths(step), // 从原日期推，31 号不会越推越早
                Workdays => NextWorkday(d),
                _ => due.AddDays(step),
            };
        } while (d <= after);
        return d;
    }

    private static DateOnly NextWorkday(DateOnly d)
    {
        do d = d.AddDays(1); while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
        return d;
    }
}

public sealed class TaskFile
{
    public int Version { get; set; } = 1;
    public List<TaskItem> Tasks { get; set; } = [];
}
