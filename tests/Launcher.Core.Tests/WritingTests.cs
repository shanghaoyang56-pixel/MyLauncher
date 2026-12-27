using System.Text.Json.Nodes;
using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public sealed class WritingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly string _docs;
    private DateTime _now = new(2026, 12, 27, 9, 0, 0);
    private readonly LauncherHub _hub;
    private readonly ApiTools _api;

    public WritingTests()
    {
        _docs = Path.Combine(_dir, "文稿");
        _hub = new LauncherHub(new ConfigService(_dir), null, () => _now);
        _hub.Reload();
        _hub.UpdateConfig(c => c.Settings.Writing.Folder = _docs);
        _api = new ApiTools(_hub);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private WritingDesk W => _hub.Writing;

    private Task<JsonNode> Call(string tool, string json) => _api.CallAsync(tool, JsonNode.Parse(json)!.AsObject());

    [Fact]
    public void NewDocStartsByUnderstandingAndWritesMarkdown()
    {
        var d = W.Create("背景第二部分");
        Assert.Equal(WritingStages.Understand, d.Stage);
        Assert.NotNull(d.File);
        Assert.True(File.Exists(d.File));
        Assert.StartsWith(_docs, d.File);
        Assert.Contains("写作台: " + d.Id, File.ReadAllText(d.File!));
    }

    [Fact]
    public void PastedParagraphGoesStraightToReview()
    {
        var d = W.Create("选中的一段", "存内计算把乘加放进存储阵列里做。");
        Assert.Equal(WritingStages.Review, d.Stage);
        Assert.Equal("存内计算把乘加放进存储阵列里做。", d.Draft);
    }

    [Fact]
    public void AiCannotDraftBeforeUserConfirmsUnderstanding()
    {
        var d = W.Create("背景");
        Assert.Throws<InvalidOperationException>(() => W.SetDraft(d.Id, "AI 写的", byAi: true));
        Assert.Throws<InvalidOperationException>(() => W.ConfirmUnderstanding(d.Id)); // 还没写问题
        W.SetBrief(d.Id, "说明为什么要做冗余列", "读者看完知道冗余列解决什么问题", null);
        Assert.Throws<InvalidOperationException>(() => W.ConfirmUnderstanding(d.Id)); // 还没有复述

        W.SubmitUnderstanding(d.Id, "这段要讲冗余列用来校准比较器参考电压", ["冗余列放在阵列哪边？", ""]);
        var after = W.ConfirmUnderstanding(d.Id);
        Assert.True(after.UnderstandingConfirmed);
        Assert.Equal(WritingStages.Draft, after.Stage);
        Assert.Single(after.Questions);

        var drafted = W.SetDraft(d.Id, "冗余列……", byAi: true, "AI 起稿");
        Assert.Equal("冗余列……", drafted.Draft);
    }

    [Fact]
    public void ChangingPurposeAfterConfirmingNeedsANewConfirmation()
    {
        var d = W.Create("背景");
        W.SetBrief(d.Id, "问题 A", "标准", null);
        W.SubmitUnderstanding(d.Id, "复述", []);
        W.ConfirmUnderstanding(d.Id);
        Assert.True(W.SetBrief(d.Id, "问题 A", "标准", "加了点素材").UnderstandingConfirmed); // 只改素材不影响
        var changed = W.SetBrief(d.Id, "问题 B", "标准", "加了点素材");
        Assert.False(changed.UnderstandingConfirmed);
        Assert.Equal(WritingStages.Understand, changed.Stage);
    }

    [Fact]
    public void NewUnderstandingNeedsConfirmingAgainAndKeepsOldQuestions()
    {
        var d = W.Create("背景");
        W.SetBrief(d.Id, "问题", null, null);
        var first = W.SubmitUnderstanding(d.Id, "第一版", ["Q1", "Q2"]);
        W.Answer(d.Id, first.Questions[0].Id, "答 1");
        W.ConfirmUnderstanding(d.Id);
        var second = W.SubmitUnderstanding(d.Id, "第二版", ["Q2", "Q3"]);
        Assert.False(second.UnderstandingConfirmed);
        Assert.Equal(["Q1", "Q2", "Q3"], second.Questions.Select(q => q.Text));
        Assert.Equal("答 1", second.Questions[0].Answer);
        Assert.Equal(2, second.UnderstandRounds);
    }

    [Fact]
    public void ReviseOnlyAppliesAcceptedCommentsAndCanBeUndone()
    {
        var d = W.Create("一段", "第一句。第二句。");
        W.StartReviewRound(d.Id);
        var withComments = W.AddComments(d.Id, "DeepSeek",
        [
            new ReviewComment { Quote = "第一句", Problem = "太短", Suggestion = "展开", Severity = "high" },
            new ReviewComment { Problem = "第二句啰嗦", Severity = "weird" },
            new ReviewComment { Problem = "  " },
        ]);
        Assert.Equal(2, withComments.PendingComments);
        Assert.Equal("medium", withComments.Comments[1].Severity);
        Assert.All(withComments.Comments, c => Assert.Equal(1, c.Round));

        var (a, b) = (withComments.Comments[0], withComments.Comments[1]);
        W.Decide(d.Id, a.Id, ReviewComment.Accept, "改成两句");
        var decided = W.Decide(d.Id, b.Id, ReviewComment.Reject, "这是故意的");
        Assert.Equal(0, decided.PendingComments);
        Assert.Equal([a.Id], WritingDesk.ToApply(decided).Select(c => c.Id));

        var prompt = WritingPrompts.Revise(decided, W.Style(), WritingDesk.ToApply(decided));
        Assert.Contains("太短", prompt);
        Assert.Contains("改成两句", prompt);
        Assert.DoesNotContain("第二句啰嗦", prompt);

        var revised = W.ApplyRevision(d.Id, "第一句，展开说。第二句。", [a.Id]);
        Assert.Empty(WritingDesk.ToApply(revised));
        Assert.Equal("第一句。第二句。", revised.Versions[^1].Text);

        // 下一轮审稿的提示词里带上作者没采纳的，免得再提
        Assert.Contains("这是故意的", WritingPrompts.Review(revised, W.Style(), 0));

        var undone = W.UndoDraft(d.Id)!;
        Assert.Equal("第一句。第二句。", undone.Draft);
        Assert.Single(WritingDesk.ToApply(undone)); // 退回后这条又变成“采纳了、还没改”
    }

    [Fact]
    public void DecisionOnlyTakesAcceptOrReject()
    {
        var d = W.Create("一段", "正文。");
        var c = W.AddComments(d.Id, "x", [new ReviewComment { Problem = "p" }]).Comments[0];
        Assert.Throws<ArgumentException>(() => W.Decide(d.Id, c.Id, "maybe"));
        Assert.Null(W.Decide(d.Id, c.Id, null).Comments[0].Decision);
    }

    [Fact]
    public void ParsesAnswersWithExtraText()
    {
        var (u, q) = WritingPrompts.ParseUnderstanding("好的，下面是我的复述：\n```json\n{\"understanding\":\"讲清冗余列\",\"questions\":[\"读者是谁？\",\"\"]}\n```");
        Assert.Equal("讲清冗余列", u);
        Assert.Equal(["读者是谁？"], q);

        var comments = WritingPrompts.ParseComments("""{"comments":[{"quote":"a","problem":"b","suggestion":"c","severity":"HIGH"},{"problem":""}]}""");
        Assert.Single(comments);
        Assert.Equal("high", comments[0].Severity);

        Assert.Equal(["先讲问题"], WritingPrompts.ParseRules("""{"rules":["先讲问题"]}"""));
        Assert.Throws<FormatException>(() => WritingPrompts.ParseComments("没有 JSON"));
        Assert.Equal("正文第一行\n第二行".ReplaceLineEndings(), WritingPrompts.CleanDraft("```markdown\n正文第一行\n第二行\n```"));
        Assert.Equal("正文", WritingPrompts.CleanDraft("以下是修改后的正文：\n正文"));
    }

    [Fact]
    public void PromptsCarryStyleRulesAndConfirmedUnderstanding()
    {
        var d = W.Create("背景");
        W.SetBrief(d.Id, "为什么要做存内计算", "能说清内存墙", "参考：Horowitz 2014");
        W.SubmitUnderstanding(d.Id, "这一段讲内存墙", []);
        W.ConfirmUnderstanding(d.Id);
        W.AddRules(["先讲问题和代价，再讲方案", "先讲问题和代价，再讲方案", " "]);
        Assert.Single(W.Style().Rules);
        var doc = W.Get(d.Id)!;
        var draft = WritingPrompts.Draft(doc, W.Style());
        Assert.Contains("先讲问题和代价，再讲方案", draft);
        Assert.Contains("作者已经确认是对的", draft);
        Assert.Contains("能说清内存墙", draft);
        Assert.Contains("验收标准", WritingPrompts.Review(doc, W.Style(), 2));
        Assert.Contains("第一次读", WritingPrompts.Review(doc, W.Style(), 1));
    }

    [Fact]
    public void StaleRulesComeUpAfterThirtyDays()
    {
        W.AddRules(["每段第一句是结论"]);
        Assert.Empty(W.StaleRules());
        _now = _now.AddDays(31);
        var stale = Assert.Single(W.StaleRules());
        W.KeepRule(stale.Id);
        Assert.Empty(W.StaleRules());
        W.RemoveRule(stale.Id);
        Assert.Empty(W.Style().Rules);
    }

    [Fact]
    public void EditingTheMarkdownOutsideIsPickedUp()
    {
        var d = W.Create("外面改", "原来的正文。");
        Assert.False(W.PullFromFile(d.Id));
        File.WriteAllText(d.File!, "---\n写作台: " + d.Id + "\n---\n\n在 Obsidian 里改过的正文。\n");
        File.SetLastWriteTimeUtc(d.File!, DateTime.UtcNow.AddMinutes(5));
        Assert.True(W.PullFromFile(d.Id));
        var after = W.Get(d.Id)!;
        Assert.Equal("在 Obsidian 里改过的正文。", after.Draft);
        Assert.Equal("原来的正文。", after.Versions[^1].Text);
        Assert.False(W.PullFromFile(d.Id));
    }

    [Fact]
    public void RenamingMovesTheMarkdownFile()
    {
        var d = W.Create("旧标题", "正文。");
        var old = d.File!;
        var renamed = W.Rename(d.Id, "新标题: 第二版");
        Assert.False(File.Exists(old));
        Assert.EndsWith("新标题  第二版.md", renamed.File);
        Assert.True(File.Exists(renamed.File));
        // 和别人的文件重名时不会覆盖
        File.WriteAllText(Path.Combine(_docs, "别人的.md"), "我自己的笔记");
        var other = W.Create("别人的", "正文二。");
        Assert.EndsWith("别人的 (2).md", other.File);
        Assert.Equal("我自己的笔记", File.ReadAllText(Path.Combine(_docs, "别人的.md")));
    }

    [Fact]
    public void AddingToPlanMakesATaskThatFinishesWithTheDoc()
    {
        var d = W.Create("第三章", addToPlan: true);
        var task = _hub.Tasks.Get(d.TaskId)!;
        Assert.Equal("写作：第三章", task.Title);
        var item = Assert.Single(_hub.Daily.Get(_hub.Daily.Today).Items);
        Assert.Equal(task.Id, item.TaskId);
        W.AddToToday(d.Id); // 再加一次不重复
        Assert.Single(_hub.Daily.Get(_hub.Daily.Today).Items);

        W.SetDraft(d.Id, "正文。", byAi: false);
        W.Finish(d.Id);
        Assert.True(_hub.Tasks.Get(task.Id)!.IsDone);
        Assert.True(_hub.Daily.Get(_hub.Daily.Today).Items[0].Done);
    }

    [Fact]
    public void BreaksNeedASentence()
    {
        var d = W.Create("一段");
        Assert.Throws<InvalidOperationException>(() => W.AddBreak(d.Id, "  "));
        Assert.Equal("写到第二点，因为要先讲代价", W.AddBreak(d.Id, "写到第二点，因为要先讲代价").Breaks[0].Note);
    }

    [Fact]
    public void DiffShowsChangedSentences()
    {
        var diff = WritingPrompts.Diff("第一句。第二句。第三句。", "第一句。改过的第二句。第三句。");
        Assert.Equal(
            [(WritingPrompts.DiffKind.Same, "第一句。"), (WritingPrompts.DiffKind.Removed, "第二句。"), (WritingPrompts.DiffKind.Added, "改过的第二句。"), (WritingPrompts.DiffKind.Same, "第三句。")],
            diff);
    }

    [Fact]
    public async Task ApiCanReviewButNotDecide()
    {
        var d = W.Create("接口审稿", "存内计算很好。");
        var list = await Call("list_writing", "{}");
        Assert.Equal(d.Id, list["docs"]![0]!["id"]!.ToString());

        await Call("add_review_comments", $$"""{"id":"{{d.Id}}","reviewer":"Claude Code","comments":[{"quote":"很好","problem":"没有依据","severity":"high"}]}""");
        var got = await Call("get_writing", $$"""{"id":"{{d.Id}}"}""");
        Assert.Equal("pending", got["comments"]![0]!["decision"]!.ToString());
        Assert.Equal("Claude Code", got["comments"]![0]!["reviewer"]!.ToString());

        await Call("submit_understanding", $$"""{"id":"{{d.Id}}","understanding":"要论证存内计算的好处","questions":["和谁比？"]}""");
        Assert.False(W.Get(d.Id)!.UnderstandingConfirmed);

        // 接口里根本没有确认、采纳、改正文的工具
        Assert.DoesNotContain(ApiTools.All, t => t.Name.Contains("confirm") || t.Name.Contains("decide") || t.Name.Contains("accept") || t.Name == "set_writing_draft");
        var ex = await Assert.ThrowsAsync<ApiException>(() => Call("get_writing", """{"id":"没有"}"""));
        Assert.Equal(404, ex.Status);
    }

    [Fact]
    public void TwoProcessesSeeEachOthersChanges()
    {
        var d = W.Create("两个进程", "正文。");
        var other = new LauncherHub(new ConfigService(_dir), null, () => _now);
        other.Reload();
        other.Writing.AddComments(d.Id, "另一边", [new ReviewComment { Problem = "p" }]);
        Assert.Equal(1, W.Get(d.Id)!.PendingComments);
    }

    [Fact]
    public void AgentsListApiCliAndWeb()
    {
        var agents = W.Agents();
        Assert.Equal("api", agents[0].Id);
        Assert.Equal(WritingDesk.Agent.Api, agents[0].Kind);
        Assert.Contains(agents, a => a.Id == "claude-code" && a.Kind == WritingDesk.Agent.Cli);
        Assert.Contains(agents, a => a.Id == "deepseek" && a.Kind == WritingDesk.Agent.Web);
    }
}
