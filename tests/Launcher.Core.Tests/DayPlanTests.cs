using System.Text.Json.Nodes;
using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public sealed class DayPlanTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private DateTime _now = new(2026, 12, 27, 8, 0, 0);
    private readonly LauncherHub _hub;
    private readonly ApiTools _api;
    private DateOnly Today => DateOnly.FromDateTime(_now);

    public DayPlanTests()
    {
        _hub = new LauncherHub(new ConfigService(_dir), null, () => _now);
        _hub.Reload();
        _api = new ApiTools(_hub);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private Task<JsonNode> Call(string tool, string json) => _api.CallAsync(tool, JsonNode.Parse(json)!.AsObject());

    [Theory]
    [InlineData("9:00 写论文", "09:00", null, "写论文")]
    [InlineData("09:30-11:00 组会", "09:30", "11:00", "组会")]
    [InlineData("14:00～15:30 改第三章", "14:00", "15:30", "改第三章")]
    [InlineData("下午3点 开会", "15:00", null, "开会")]
    [InlineData("下午3点-5点 跑仿真", "15:00", "17:00", "跑仿真")]
    [InlineData("9点半 背单词", "09:30", null, "背单词")]
    [InlineData("写论文", null, null, "写论文")]
    [InlineData("2026 年终总结", null, null, "2026 年终总结")]
    [InlineData("25:00 不对", null, null, "25:00 不对")]
    public void ParsesTimeAtStart(string line, string? start, string? end, string text)
    {
        var (s, e, t) = DailyPlans.ParseLine(line);
        Assert.Equal(start, s);
        Assert.Equal(end, e);
        Assert.Equal(text, t);
    }

    [Fact]
    public void ItemsWithTimeComeFirstInOrder()
    {
        var p = _hub.Daily.Change(Today, false, p =>
        {
            p.Items.Add(new PlanItem { Text = "回邮件" });
            p.Items.Add(new PlanItem { Text = "组会", Start = "14:00" });
            p.Items.Add(new PlanItem { Text = "写论文", Start = "9:00" });
        });
        Assert.Equal(["写论文", "组会", "回邮件"], p.Items.Select(i => i.Text).ToArray());
        Assert.Equal("09:00", p.Items[0].Start);
        Assert.True(File.Exists(Path.Combine(_dir, "plans", "2026-12-27.json")));
    }

    [Fact]
    public void AiChangesAreMarkedAndCanBeUndoneOrKept()
    {
        var mine = _hub.Daily.Change(Today, false, p => p.Items.Add(new PlanItem { Text = "我自己写的" })).Items[0];
        var p = _hub.Daily.Change(Today, true, p =>
        {
            p.Items.Add(new PlanItem { Text = "AI 加的", Start = "10:00" });
            p.Note = "今天重点是第三章";
        });
        Assert.True(p.Items.Single(i => i.Text == "AI 加的").Ai);
        Assert.False(p.Items.Single(i => i.Id == mine.Id).Ai);
        Assert.True(p.NoteByAi);
        Assert.Equal(2, p.PendingAi);

        // AI 再删掉用户那条，撤回一次就回来
        p = _hub.Daily.Change(Today, true, p => p.Items.RemoveAll(i => i.Id == mine.Id));
        Assert.Equal(1, p.RemovedByAi);
        Assert.True(_hub.Daily.UndoAi(Today));
        p = _hub.Daily.Get(Today);
        Assert.Contains(p.Items, i => i.Id == mine.Id);
        Assert.Equal(0, p.RemovedByAi);
        Assert.Equal(2, p.PendingAi);

        // 用户改了 AI 的那条，那条就不算待确认了；再点保留，全部清掉
        var aiItem = p.Items.Single(i => i.Ai);
        p = _hub.Daily.Change(Today, false, p => p.Items.Single(i => i.Id == aiItem.Id).Text = "改成我的");
        Assert.False(p.Items.Single(i => i.Id == aiItem.Id).Ai);
        p = _hub.Daily.AcceptAi(Today);
        Assert.Equal(0, p.PendingAi);
        Assert.Empty(p.Undo);
        Assert.False(_hub.Daily.UndoAi(Today));
    }

    [Fact]
    public void NoChangeFromAiLeavesNoUndo()
    {
        _hub.Daily.Change(Today, false, p => p.Items.Add(new PlanItem { Text = "a" }));
        var p = _hub.Daily.Change(Today, true, _ => { });
        Assert.Empty(p.Undo);
        Assert.Equal(0, p.PendingAi);
    }

    [Fact]
    public void TickingLinkedItemCompletesTask()
    {
        var t = _hub.Tasks.Add(new TaskItem { Title = "交周报" });
        var item = _hub.Daily.Change(Today, false, p => p.Items.Add(new PlanItem { Text = "交周报", TaskId = t.Id })).Items[0];
        _hub.SetPlanDone(Today, item.Id, true, byAi: false);
        Assert.True(_hub.Tasks.Get(t.Id)!.IsDone);
        _hub.SetPlanDone(Today, item.Id, false, byAi: false);
        Assert.False(_hub.Tasks.Get(t.Id)!.IsDone);
    }

    [Fact]
    public void CarriesOverUnfinishedItems()
    {
        var yesterday = Today.AddDays(-1);
        _hub.Daily.Change(yesterday, false, p =>
        {
            p.Items.Add(new PlanItem { Text = "做完的", Done = true });
            p.Items.Add(new PlanItem { Text = "没做完", Start = "16:00" });
        });
        Assert.Equal(1, _hub.Daily.CarryOver(yesterday, Today));
        var p = _hub.Daily.Get(Today);
        Assert.Equal("没做完", Assert.Single(p.Items).Text);
        Assert.False(p.Items[0].Ai);
    }

    [Fact]
    public void TwoProcessesSeeEachOthersChanges()
    {
        var other = new DailyPlans(_dir, () => _now);
        _hub.Daily.Change(Today, false, p => p.Items.Add(new PlanItem { Text = "托盘这边写的" }));
        Assert.Single(other.Get(Today).Items);
        other.Change(Today, true, p => p.Items.Add(new PlanItem { Text = "界面那边写的" }));
        var fired = 0;
        _hub.Daily.Changed += _ => fired++;
        Assert.True(_hub.Daily.Refresh(Today));
        Assert.Equal(1, fired);
        Assert.Equal(2, _hub.Daily.Get(Today).Items.Count);
    }

    [Fact]
    public async Task AiToolsReadAndWriteThePlan()
    {
        var added = await Call("add_day_plan_item", """{"text":"9:00-10:30 写论文第三章"}""");
        var id = (string)added["changed"]!;
        Assert.Equal("09:00", (string?)added["items"]![0]!["start"]);
        Assert.True((bool)added["items"]![0]!["ai"]!);

        await Call("update_day_plan_item", $$"""{"id":"{{id}}","done":true}""");
        Assert.True(_hub.Daily.Get(Today).Items[0].Done);

        await Call("update_day_plan_item", $$"""{"id":"{{id}}","start":"","text":"写论文"}""");
        Assert.Null(_hub.Daily.Get(Today).Items[0].Start);

        var set = await Call("set_day_plan", $$"""{"items":[{"id":"{{id}}","text":"写论文","done":true},{"text":"14:00 组会"}],"note":"别忘了带电脑"}""");
        Assert.Equal(2, ((JsonArray)set["items"]!).Count);
        Assert.Equal("组会", (string?)set["items"]![0]!["text"]); // 有时间的排前面
        Assert.Equal("别忘了带电脑", (string?)set["note"]);

        var tomorrow = await Call("add_day_plan_item", """{"date":"明天","text":"复习"}""");
        Assert.Equal("2026-12-28", (string?)tomorrow["date"]);

        await Call("remove_day_plan_item", $$"""{"id":"{{id}}"}""");
        var plan = await Call("get_day_plan", "{}");
        Assert.Single((JsonArray)plan["items"]!);
        Assert.True((int)plan["waitingForUser"]! > 0);

        var summary = await Call("get_summary", "{}");
        Assert.NotNull(summary["dayPlan"]);
        await Assert.ThrowsAsync<ApiException>(() => Call("get_day_plan", """{"date":"下辈子"}"""));
        await Assert.ThrowsAsync<ApiException>(() => Call("remove_day_plan_item", """{"id":"nope"}"""));
    }
}
