namespace Launcher.Core.Models;

/// <summary>一天的计划，像一张便利贴：几点做什么、勾掉，再加一段备注。存在 plans\yyyy-MM-dd.json。</summary>
public sealed class DayPlan
{
    public string Date { get; set; } = "";
    public List<PlanItem> Items { get; set; } = [];
    public string? Note { get; set; }
    /// <summary>备注是 AI 改的，用户还没看过。</summary>
    public bool NoteByAi { get; set; }
    /// <summary>AI 每次改之前的样子，最近的在最后。用户点“撤回”就退回上一份；点“保留”就清空。</summary>
    public List<PlanSnapshot> Undo { get; set; } = [];

    public int PendingAi => Items.Count(i => i.Ai) + (NoteByAi ? 1 : 0) + RemovedByAi;
    /// <summary>AI 删掉、用户还没看过的条数（删掉的条目不在 Items 里，单独记个数）。</summary>
    public int RemovedByAi { get; set; }

    public DayPlan Copy() => new()
    {
        Date = Date, Note = Note, NoteByAi = NoteByAi, RemovedByAi = RemovedByAi,
        Items = Items.Select(i => i.Copy()).ToList(),
        Undo = Undo.Select(u => u.Copy()).ToList(),
    };
}

public sealed class PlanItem
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>开始时间 HH:mm，可以没有。</summary>
    public string? Start { get; set; }
    /// <summary>结束时间 HH:mm，可以没有。</summary>
    public string? End { get; set; }
    public bool Done { get; set; }
    /// <summary>对应的任务；勾掉这条时任务也一起完成。</summary>
    public string? TaskId { get; set; }
    /// <summary>这条是 AI 加的或改的，用户还没看过。</summary>
    public bool Ai { get; set; }

    public PlanItem Copy() => new() { Id = Id, Text = Text, Start = Start, End = End, Done = Done, TaskId = TaskId, Ai = Ai };

    public bool SameContent(PlanItem o) => Text == o.Text && Start == o.Start && End == o.End && Done == o.Done && TaskId == o.TaskId;
}

public sealed class PlanSnapshot
{
    public DateTime At { get; set; }
    public List<PlanItem> Items { get; set; } = [];
    public string? Note { get; set; }
    public bool NoteByAi { get; set; }
    public int RemovedByAi { get; set; }

    public PlanSnapshot Copy() => new() { At = At, Note = Note, NoteByAi = NoteByAi, RemovedByAi = RemovedByAi, Items = Items.Select(i => i.Copy()).ToList() };
}
