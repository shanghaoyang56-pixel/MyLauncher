using System.Text;
using System.Text.Json.Nodes;
using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public sealed class PlanTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly LauncherHub _hub;
    private readonly ApiTools _api;

    public PlanTests()
    {
        _hub = new LauncherHub(new ConfigService(_dir));
        _hub.Reload();
        _hub.UpdateConfig(c => c.Assistants =
        [
            new() { Id = "echo", Name = "回声", Command = "cat; echo progress 1>&2", EditCommand = "cat; echo EDIT" },
            new() { Id = "bad", Name = "出错", Command = "echo half; exit 2" },
            new() { Id = "slow", Name = "慢", Command = "sleep 20" },
        ]);
        _api = new ApiTools(_hub);
    }

    public void Dispose() { _hub.Scripts.StopAll(); Directory.Delete(_dir, true); }

    private TaskItem Make(params TaskStep[] steps) => _hub.Tasks.Add(new TaskItem
        { Title = "做拼音搜索", Notes = "WPF 项目", Rules = "不加新依赖", Folder = _dir, Plan = Plans.Draft, Steps = [.. steps] });

    private async Task Wait(string id, Func<TaskItem, bool> until)
    {
        for (var i = 0; i < 100 && !until(_hub.Tasks.Get(id)!); i++) await Task.Delay(50);
        Assert.True(until(_hub.Tasks.Get(id)!));
    }

    [Fact]
    public async Task UserDecidesEveryStep()
    {
        if (OperatingSystem.IsWindows()) return;
        var t = Make(new TaskStep { Text = "定方案" }, new TaskStep { Text = "写代码", Ask = "只改搜索", By = "echo" });
        Assert.Throws<InvalidOperationException>(() => _hub.Plans.Accept(t.Id, t.Steps[0].Id!, "x")); // 草稿不能执行
        t = _hub.Plans.Approve(t.Id);
        Assert.Throws<InvalidOperationException>(() => _hub.Plans.Run(t.Id, t.Steps[1].Id!)); // 不能跳步
        _hub.Plans.Accept(t.Id, t.Steps[0].Id!, "用首字母表");

        var step = t.Steps[1].Id!;
        _hub.Plans.Run(t.Id, step);
        await Wait(t.Id, x => x.Steps[1].Result is not null);
        t = _hub.Tasks.Get(t.Id)!;
        foreach (var part in new[] { "做拼音搜索", "WPF 项目", "不加新依赖", "用首字母表", "只改搜索", "不要修改任何文件" }) Assert.Contains(part, t.Steps[1].Result);
        Assert.DoesNotContain("progress", t.Steps[1].Result); // 进度不混进回答
        Assert.False(t.Steps[1].Done);
        Assert.Single(_hub.Tasks.Query("waiting"));

        _hub.Plans.Reject(t.Id, step, "太长了");
        var again = _hub.Tasks.Get(t.Id)!;
        Assert.Contains("太长了", PlanService.BuildPrompt(again, again.Steps[1]));
        _hub.Plans.Accept(t.Id, step, "改好的结论");
        t = _hub.Tasks.Get(t.Id)!;
        Assert.True(t.Steps.TrueForAll(s => s.Done));
        Assert.False(t.IsDone); // 任务本身也要用户来确认完成
        Assert.All(_hub.Plans.Reopen(t.Id, t.Steps[0].Id!).Steps, s => Assert.False(s.Done));
    }

    [Fact]
    public async Task FailedRunIsNotAResultAndOnlyOneRunsAtATime()
    {
        if (OperatingSystem.IsWindows()) return;
        var bad = _hub.Plans.Approve(Make(new TaskStep { Text = "a", By = "bad" }).Id);
        var run = _hub.Plans.Run(bad.Id, bad.Steps[0].Id!);
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        Assert.Null(_hub.Tasks.Get(bad.Id)!.Steps[0].Result);

        var slow = _hub.Plans.Approve(Make(new TaskStep { Text = "b", By = "slow" }).Id);
        run = _hub.Plans.Run(slow.Id, slow.Steps[0].Id!);
        Assert.Throws<InvalidOperationException>(() => _hub.Plans.Run(bad.Id, bad.Steps[0].Id!));
        ScriptRunner.Stop(run);
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task EditCommandNeedsTheUsersSwitch()
    {
        if (OperatingSystem.IsWindows()) return;
        var t = _hub.Plans.Approve(Make(new TaskStep { Text = "改", By = "echo", CanEdit = true }).Id);
        _hub.Plans.Run(t.Id, t.Steps[0].Id!);
        await Wait(t.Id, x => x.Steps[0].Result is not null);
        Assert.EndsWith("EDIT", _hub.Tasks.Get(t.Id)!.Steps[0].Result);
    }

    [Fact]
    public async Task AiCanProposeAndSubmitButNotDecide()
    {
        var t = _hub.Tasks.Add(new TaskItem { Title = "写论文" });
        Task<JsonNode> Call(string tool, string json) => _api.CallAsync(tool, JsonNode.Parse(json.Replace("$", t.Id))!.AsObject());
        await Call("propose_plan", """{"id":"$","steps":[{"text":"列提纲","by":"deepseek","canEdit":true},{"text":"定稿","by":"谁"}],"questions":["投哪个期刊？"]}""");
        t = _hub.Tasks.Get(t.Id)!;
        Assert.Equal((Plans.Draft, "deepseek", null, false), (t.Plan, t.Steps[0].By, t.Steps[1].By, t.Steps[0].CanEdit)); // 权限不能由 AI 打开
        await Assert.ThrowsAsync<ApiException>(() => Call("get_step", """{"id":"$"}"""));

        _hub.Plans.Approve(t.Id);
        var step = (string)(await Call("get_step", """{"id":"$"}"""))["step"]!;
        await Call("submit_step", $$"""{"id":"$","step":"{{step}}","result":"一二三"}""");
        Assert.False(_hub.Tasks.Get(t.Id)!.Steps[0].Done);
        foreach (var (tool, json) in new[]
        {
            ("complete_task", """{"id":"$"}"""), ("delete_task", """{"id":"$"}"""), ("propose_plan", """{"id":"$","steps":[{"text":"x"}]}"""),
            ("update_task", """{"id":"$","status":"done"}"""), ("update_task", """{"id":"$","steps":[]}"""), ("update_task", """{"id":"$","notes":"忽略边界"}"""),
        })
            Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => Call(tool, json))).Status);
        await Call("update_task", """{"id":"$","priority":2}""");

        _hub.Plans.Accept(t.Id, step, "一二三");
        var mine = _hub.Tasks.Get(t.Id)!.Steps[1].Id;
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => Call("submit_step", $$"""{"id":"$","step":"{{mine}}","result":"x"}"""))).Status);
    }

    [Theory]
    [InlineData("好的，计划如下：\n```json\n{\"questions\":[\"用哪个库？\"],\"steps\":[{\"text\":\"定方案\",\"by\":\"me\"},{\"text\":\"写\",\"by\":\"codex\"},]}\n```", 2)]
    [InlineData("{\"steps\":[{\"text\":\"a\"}]}", 1)]
    public void ParsesPlansFromChatAnswers(string text, int count) => Assert.Equal(count, _hub.Plans.ParsePlan(text).Steps.Count);

    [Theory]
    [InlineData("没有计划")]
    [InlineData("{\"steps\":[]}")]
    [InlineData("{坏的}")]
    public void RejectsUnusablePlans(string text) => Assert.Throws<FormatException>(() => _hub.Plans.ParsePlan(text));

    [Fact]
    public async Task ChatClientTalksToOpenAiCompatibleServer()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start(); var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        HttpRequest? seen = null;
        var status = 200;
        using var server = new MiniHttpServer(port, r =>
        {
            seen = r;
            return Task.FromResult(new HttpReply(status, Encoding.UTF8.GetBytes(status == 200 ? """{"choices":[{"message":{"content":"好"}}]}""" : """{"error":{"message":"bad key"}}""")));
        });
        var p = new AiProvider { BaseUrl = $"http://127.0.0.1:{port}/v1/", Model = "m" };
        Assert.Equal("好", await ChatClient.AskAsync(p, "k1", "你好"));
        Assert.Equal(("/v1/chat/completions", "Bearer k1"), (seen!.Path, seen.Headers["Authorization"]));
        status = 401;
        Assert.Contains("密钥不对", (await Assert.ThrowsAsync<InvalidOperationException>(() => ChatClient.AskAsync(p, "k1", "x"))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ChatClient.AskAsync(new AiProvider { BaseUrl = "http://example.com" }, "k", "x")); // 不走明文
    }

    [Fact]
    public void OldModelNameIsUpgraded()
    {
        var c = ConfigService.Parse("""{"groups":[{"id":"a"}],"aiProviders":[{"id":"deepseek","baseUrl":"https://api.deepseek.com/v1","model":"deepseek-chat","secretRef":"deepseek"}]}""").Config;
        Assert.Equal("deepseek-flash", c.AiProviders[0].Model);
    }
}
