using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public class QuickAddParserTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 10, 0, 0); // 星期二

    [Theory]
    [InlineData("明天下午3点开会", "开会", "2026-12-23", "15:00", null)]
    [InlineData("明天 15:00 交周报", "交周报", "2026-12-23", "15:00", null)]
    [InlineData("交周报 周五", "交周报", "2026-12-25", null, null)]
    [InlineData("下周一 体检", "体检", "2026-12-28", null, null)]
    [InlineData("每天 晚上9点半 背单词", "背单词", "2026-12-22", "21:30", "daily")]
    [InlineData("每周五交周报", "交周报", "2026-12-25", null, "weekly")]
    [InlineData("1月3日 还书", "还书", "2027-01-03", null, null)]
    [InlineData("还书 12/30", "还书", "2026-12-30", null, null)]
    [InlineData("9:00 晨会", "晨会", "2026-12-23", "09:00", null)]     // 今天 9 点已过
    [InlineData("今晚 看论文", "看论文", "2026-12-22", "20:00", null)]
    [InlineData("今晚9点 看论文", "看论文", "2026-12-22", "21:00", null)]
    [InlineData("总结今天的会议", "总结今天的会议", null, null, null)]   // 句子中间不识别
    [InlineData("3个bug要修", "3个bug要修", null, null, null)]
    [InlineData("每月 交房租", "交房租", "2026-12-22", null, "monthly")]
    public void ParsesDates(string text, string title, string? due, string? time, string? repeat)
    {
        var t = QuickAddParser.Parse(text, Now);
        Assert.Equal((title, due, time, repeat), (t.Title, t.Due?.ToString("yyyy-MM-dd"), t.Time?.ToString("HH:mm"), t.Repeat));
    }

    [Fact]
    public void ParsesMarks()
    {
        var t = QuickAddParser.Parse("改论文 #毕业 @重要 @写作 !高", Now);
        Assert.Equal("改论文", t.Title);
        Assert.Equal("毕业", t.Project);
        Assert.Equal(["重要", "写作"], t.Tags);
        Assert.Equal(3, t.Priority);
        Assert.Equal("学 C# 和 a@b.com", QuickAddParser.Parse("学 C# 和 a@b.com", Now).Title);
        Assert.Equal("明天", QuickAddParser.Parse("明天", Now).Title);
    }
}

public sealed class TaskStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private DateTime _now = new(2026, 12, 22, 10, 0, 0);
    private TaskStore Open() => new(_dir, () => _now);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void SavesAndReloads()
    {
        Open().Add(new TaskItem { Title = "写论文", Due = new(2026, 12, 23), Time = new(9, 30), Steps = [new() { Text = "列提纲" }] });
        Assert.Contains("写论文", File.ReadAllText(Path.Combine(_dir, "tasks.json"))); // 中文可读
        var t = Assert.Single(Open().All());
        Assert.Equal((new DateOnly(2026, 12, 23), new TimeOnly(9, 30), "列提纲"), (t.Due!.Value, t.Time!.Value, t.Steps[0].Text));
    }

    [Fact]
    public void ReturnedCopiesDoNotAffectStore()
    {
        var s = Open();
        var t = s.Add(new TaskItem { Title = "a" });
        t.Title = "b";
        Assert.Equal("a", s.Get(t.Id)!.Title);
    }

    [Fact]
    public void ViewsSplitByDate()
    {
        var s = Open();
        s.Add(new TaskItem { Title = "逾期", Due = new(2026, 12, 20) });
        s.Add(new TaskItem { Title = "今天", Due = new(2026, 12, 22) });
        s.Add(new TaskItem { Title = "以后", Due = new(2026, 12, 25) });
        s.Add(new TaskItem { Title = "没日期" });
        s.Add(new TaskItem { Title = "进行中", Status = "doing" });
        Assert.Equal(["逾期", "今天", "进行中"], s.Query("today").Select(t => t.Title));
        Assert.Equal(["以后"], s.Query("upcoming").Select(t => t.Title));
        Assert.Equal(5, s.Query("open").Count);
    }

    [Fact]
    public void CompletingRepeatingTaskCreatesNextOnce()
    {
        var s = Open();
        var t = s.Add(new TaskItem { Title = "周报", Due = new(2026, 12, 4), Repeat = "weekly", Steps = [new() { Text = "x", Done = true }] });
        s.Update(t.Id, x => x.Status = "done");
        var next = Assert.Single(s.Query("open"));
        Assert.Equal(new DateOnly(2026, 12, 25), next.Due); // 跳过已经过去的几期
        Assert.False(next.Steps[0].Done);
        s.Update(t.Id, x => x.Status = "todo");
        s.Update(t.Id, x => x.Status = "done");
        Assert.Single(s.Query("open"));
    }

    [Fact]
    public void RepeatRules()
    {
        Assert.Equal(new DateOnly(2026, 12, 28), TaskRepeats.Next("workdays", new(2026, 12, 25), new(2026, 12, 25)));
        Assert.Equal(new DateOnly(2027, 3, 31), TaskRepeats.Next("monthly", new(2027, 1, 31), new(2027, 2, 28)));
    }

    [Fact]
    public void DeleteRestoreAndPurge()
    {
        var s = Open();
        var t = s.Add(new TaskItem { Title = "a" });
        Assert.True(s.Delete(t.Id));
        Assert.Empty(s.All());
        Assert.True(s.Restore(t.Id));
        s.Delete(t.Id);
        _now = _now.AddDays(31);
        Assert.Empty(Open().Query("deleted"));
    }

    [Fact]
    public void RemindsOncePerTime()
    {
        var s = Open();
        var t = s.Add(new TaskItem { Title = "开会", Due = new(2026, 12, 22), Time = new(10, 30) });
        Assert.Empty(s.TakeReminders());
        _now = _now.AddMinutes(31);
        Assert.Single(s.TakeReminders());
        Assert.Empty(s.TakeReminders());
        s.Update(t.Id, x => x.Time = new(10, 31));
        Assert.Single(s.TakeReminders());
    }

    [Fact]
    public void NextReminderIsEarliestPendingTime()
    {
        var s = Open();
        Assert.Null(s.NextReminderAt());
        s.Add(new TaskItem { Title = "下午", Due = new(2026, 12, 22), Time = new(15, 0) });
        var early = s.Add(new TaskItem { Title = "上午", Due = new(2026, 12, 22), Time = new(10, 30) });
        s.Add(new TaskItem { Title = "没时间", Due = new(2026, 12, 22) });
        Assert.Equal(new DateTime(2026, 12, 22, 10, 30, 0), s.NextReminderAt());
        _now = _now.AddMinutes(45); // 10:45，上午那条到点了还没取
        Assert.Equal(_now, s.NextReminderAt());
        s.TakeReminders();
        Assert.Equal(new DateTime(2026, 12, 22, 15, 0, 0), s.NextReminderAt());
        s.Update(early.Id, x => x.Time = new(16, 0));
        Assert.Equal(new DateTime(2026, 12, 22, 15, 0, 0), s.NextReminderAt());
    }

    [Fact]
    public void TwoProcessesDoNotOverwriteEachOther()
    {
        // 两个 TaskStore 读同一个文件夹，相当于界面进程和托盘进程
        var ui = Open();
        var tray = Open();
        var a = ui.Add(new TaskItem { Title = "界面加的" });
        var b = tray.Add(new TaskItem { Title = "接口加的" });
        Assert.Equal(2, ui.All().Count);
        ui.Update(b.Id, x => x.Title = "界面改了接口加的");
        Assert.Equal("界面改了接口加的", tray.Get(b.Id)!.Title);
        Assert.NotNull(tray.Get(a.Id));
        var changed = 0;
        tray.Changed += () => changed++;
        ui.Delete(a.Id);
        Assert.True(tray.Refresh());
        Assert.Equal(1, changed);
        Assert.False(tray.Refresh());
    }

    [Fact]
    public void MigratesOldTodosOnce()
    {
        File.WriteAllText(Path.Combine(_dir, "widgets.json"), """{"todos":[{"id":"t1","text":"示例","done":true},{"id":"tx","text":"回复邮件","done":false}]}""");
        var s = Open();
        Assert.Equal("回复邮件", Assert.Single(s.All()).Title);
        s.Delete(s.All()[0].Id);
        Assert.Empty(Open().All());
    }

    [Fact]
    public void BrokenFileIsKept()
    {
        File.WriteAllText(Path.Combine(_dir, "tasks.json"), "{ 坏了");
        Open().Add(new TaskItem { Title = "a" });
        Assert.Single(Directory.GetFiles(_dir, "*.bad"));
    }
}

public class ScriptRunnerTests
{
    [Fact]
    public async Task CollectsOutputAndExitCode()
    {
        var run = new ScriptRunner().Start(new Item { Id = "a", Name = "a", Type = "script", Target = "echo hi && exit 3" });
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((3, "hi"), (run.ExitCode, run.Output().Trim()));
    }

    [Fact]
    public async Task KeepsOnlyTheTail()
    {
        if (OperatingSystem.IsWindows()) return;
        var run = new ScriptRunner().Start(new Item { Id = "a", Name = "a", Type = "script", Target = "seq 1 50000" });
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(run.Output().Length <= ScriptRun.MaxOutputBytes + 100);
        Assert.EndsWith("50000", run.Output().Trim());
    }

    [Fact]
    public async Task CanBeStopped()
    {
        if (OperatingSystem.IsWindows()) return;
        var r = new ScriptRunner();
        var item = new Item { Id = "a", Name = "a", Type = "script", Target = "sleep 30" };
        var run = r.Start(item);
        Assert.Same(run, r.Start(item)); // 正在跑时不重复开
        ScriptRunner.Stop(run);
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(run.Stopped);
    }
}

public sealed class ApiServerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly LauncherHub _hub;
    private readonly ApiServer _api;
    private readonly HttpClient _http;

    private sealed class NoStart : IProcessStarter
    {
        public int Count;
        public void Start(System.Diagnostics.ProcessStartInfo s) => Count++;
    }
    private readonly NoStart _starter = new();

    public ApiServerTests()
    {
        _hub = new LauncherHub(new ConfigService(_dir), new LaunchService(_starter));
        _hub.Reload();
        _api = new ApiServer(_hub);
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        _api.Apply(true, port);
        Assert.Null(_api.Error);
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        _http.DefaultRequestHeaders.Authorization = new("Bearer", _api.Token);
    }

    public void Dispose() { _http.Dispose(); _api.Dispose(); Directory.Delete(_dir, true); }

    private async Task<(int, JsonNode?)> Send(string method, string path, string? body = null)
    {
        using var req = new HttpRequestMessage(new HttpMethod(method), path);
        if (body is not null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        return ((int)resp.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    [Fact]
    public async Task RejectsMissingTokenAndWebPages()
    {
        using var bare = new HttpClient { BaseAddress = _http.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await bare.GetAsync("/api/tasks")).StatusCode);
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/tasks");
        req.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task HandlesChunkedAndOversizedBodies()
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/tasks") { Content = new StringContent("""{"title":"分块发送"}""", Encoding.UTF8, "application/json") };
        req.Headers.TransferEncodingChunked = true;
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(req)).StatusCode);
        Assert.Equal("分块发送", _hub.Tasks.All()[0].Title);
        var big = await Record.ExceptionAsync(async () => Assert.Equal(400, (await Send("POST", "/api/tasks", new string('x', 300_000))).Item1));
        Assert.True(big is null or HttpRequestException); // 可能还没发完就被断开
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Send("POST", "/api/tasks", $$"""{"title":"并发{{i}}"}""")));
        Assert.Equal(41, _hub.Tasks.All().Count);
    }

    [Fact]
    public async Task TaskLifecycleOverRest()
    {
        var (s, t) = await Send("POST", "/api/tasks", """{"quick":"明天 交周报 #工作 !高","notes":"带附件"}""");
        Assert.Equal((200, "交周报", "工作", 3), (s, (string)t!["title"]!, (string)t["project"]!, (int)t["priority"]!));
        var id = (string)t["id"]!;
        (_, t) = await Send("PATCH", $"/api/tasks/{id}", """{"due":null,"title":"交月报"}""");
        Assert.Equal(("交月报", null, "带附件"), ((string)t!["title"]!, t["due"], (string)t["notes"]!));
        await Send("POST", $"/api/tasks/{id}/complete");
        (_, t) = await Send("GET", "/api/tasks?view=done");
        Assert.Equal(1, (int)t!["total"]!);
        Assert.Equal(200, (await Send("DELETE", $"/api/tasks/{id}")).Item1);
        Assert.Equal(404, (await Send("PATCH", $"/api/tasks/{id}", "{}")).Item1);
        Assert.Equal(400, (await Send("POST", "/api/tasks", """{"title":"x","due":"某天"}""")).Item1);
        Assert.Equal(400, (await Send("POST", "/api/tasks", "{坏")).Item1);
    }

    [Fact]
    public async Task ScriptsNeedPermission()
    {
        _hub.AddItem("echo secret", "私密脚本", "tools", "script");
        var allowed = _hub.AddItem("echo hello", "公开脚本", "tools", "script", i => i.AllowApi = true);
        var secret = _hub.Config.Items.First(i => i.Name == "私密脚本");
        Assert.Equal(403, (await Send("POST", $"/api/items/{secret.Id}/run")).Item1);
        var (s, r) = await Send("POST", $"/api/items/{allowed.Id}/run");
        Assert.Equal((200, false, "hello"), (s, (bool)r!["running"]!, ((string)r["output"]!).Trim()));
    }

    [Fact]
    public async Task OnlyUrlsCanBeAddedAndOnlyKnownItemsLaunched()
    {
        Assert.Equal(400, (await Send("POST", "/api/items", """{"url":"C:\\Windows\\System32\\calc.exe"}""")).Item1);
        Assert.Equal(200, (await Send("POST", "/api/items", """{"url":"example.com","name":"示例"}""")).Item1);
        Assert.Equal(404, (await Send("POST", "/api/items/nope/launch")).Item1);
        Assert.Equal(200, (await Send("POST", "/api/items/github/launch")).Item1);
        Assert.Equal(1, _starter.Count);
    }

    [Fact]
    public async Task SpeaksMcp()
    {
        async Task<JsonNode?> Rpc(string m, string p) => (await Send("POST", "/mcp", $$"""{"jsonrpc":"2.0","id":1,"method":"{{m}}","params":{{p}}}""")).Item2;
        Assert.Equal("2025-06-18", (string)(await Rpc("initialize", """{"protocolVersion":"2025-06-18"}"""))!["result"]!["protocolVersion"]!);
        Assert.Equal((202, null), await Send("POST", "/mcp", """{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        Assert.Equal(405, (await Send("GET", "/mcp")).Item1);
        var tools = (await Rpc("tools/list", "{}"))!["result"]!["tools"]!.AsArray();
        Assert.Equal(ApiTools.All.Count, tools.Count);
        var call = await Rpc("tools/call", """{"name":"add_task","arguments":{"quick":"明天 写论文"}}""");
        Assert.Contains("写论文", (string)call!["result"]!["content"]![0]!["text"]!);
        Assert.Single(_hub.Tasks.Query("upcoming"));
        call = await Rpc("tools/call", """{"name":"complete_task","arguments":{"id":"zzz"}}""");
        Assert.True((bool)call!["result"]!["isError"]!);
        Assert.NotNull((await Rpc("nope", "{}"))!["error"]);
    }

    [Theory]
    [InlineData("github.com", "https://github.com/")]
    [InlineData("notepad.exe", "notepad.exe")]
    [InlineData("\"C:\\a b\\x.exe\"", "C:\\a b\\x.exe")]
    [InlineData("backup.ps1", "backup.ps1")]
    public void NormalizesTargets(string input, string expected) => Assert.Equal(expected, LauncherHub.NormalizeTarget(input));
}
