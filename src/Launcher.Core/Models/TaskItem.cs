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

    // ---------- 人机协作计划 ----------

    /// <summary>空表示普通任务；draft 是草稿，还不能执行；active 是用户确认过的计划。</summary>
    public string? Plan { get; set; }

    /// <summary>边界：不能碰什么、做到什么程度停。每次发给 AI 都会带上，接口不能改。</summary>
    public string? Rules { get; set; }

    /// <summary>命令行 AI 在哪个文件夹里工作。</summary>
    public string? Folder { get; set; }

    /// <summary>起草计划时 AI 提出的、要用户先决定的问题。确认计划后清空。</summary>
    public List<string>? Questions { get; set; }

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
    public string? Id { get; set; }
    public string Text { get; set; } = "";

    /// <summary>计划里只有用户采用了结果，才会变成 true。</summary>
    public bool Done { get; set; }

    /// <summary>具体要求，发给 AI 的内容。</summary>
    public string? Ask { get; set; }

    /// <summary>谁来做：空是用户自己，其他是 AI 的 id，见 <see cref="Assistant"/>。</summary>
    public string? By { get; set; }

    /// <summary>这一步允许命令行 AI 改文件。只能由用户在界面上打开。</summary>
    public bool CanEdit { get; set; }

    /// <summary>交上来的结果。有结果但没有 Done，就是在等用户决定。</summary>
    public string? Result { get; set; }

    /// <summary>用户退回时写的意见，重做时会带给 AI。</summary>
    public string? Feedback { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool WaitingForUser => !Done && !string.IsNullOrEmpty(Result) && Feedback is null;

    public TaskStep Copy() => (TaskStep)MemberwiseClone();
}

public static class Plans
{
    public const string Draft = "draft";
    public const string Active = "active";

    /// <summary>按顺序做，当前步骤就是第一个没完成的。</summary>
    public static TaskStep? Current(TaskItem t) => t.Steps.Find(s => !s.Done);

    /// <summary>轮到用户了：草稿要确认、结果要审、这一步本来就是用户做，或者全做完了等验收。</summary>
    public static bool NeedsUser(TaskItem t) =>
        !t.IsDone && (t.Plan == Draft && t.Steps.Count > 0 || t.Plan == Active && (Current(t) is null or { WaitingForUser: true } or { By: null }));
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
