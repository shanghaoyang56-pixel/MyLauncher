using System.Text.Json;
using System.Text.Json.Nodes;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

public sealed class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// 给 AI 用的工具。HTTP 接口和 MCP 都走 <see cref="CallAsync"/>，行为完全一致。
/// 计划里 AI 只能提草稿、领步骤、交结果，确认和采用都要用户在界面上做。
/// 限制：只能启动已经在配置里的条目；脚本要用户勾选“允许 AI 运行”；只能新增网址条目，不能新增程序或脚本。
/// </summary>
public sealed class ApiTools(LauncherHub hub)
{
    public sealed record Tool(string Name, string Description, string Schema, bool ReadOnly = false);

    private const string TaskFields = """
        "notes":{"type":"string","description":"备注"},
        "due":{"type":"string","description":"日期，YYYY-MM-DD，也认 今天/明天/下周一/12月25日；空字符串表示去掉"},
        "time":{"type":"string","description":"提醒时间 HH:mm，需要同时有日期；空字符串表示去掉"},
        "priority":{"type":"integer","minimum":0,"maximum":3,"description":"0 无，1 低，2 中，3 高"},
        "project":{"type":"string"},
        "tags":{"type":"array","items":{"type":"string"}},
        "repeat":{"type":"string","enum":["","daily","workdays","weekly","monthly"]},
        "steps":{"type":"array","items":{"type":"object","properties":{"text":{"type":"string"},"done":{"type":"boolean"}},"required":["text"]}}
        """;

    public static readonly IReadOnlyList<Tool> All =
    [
        new("get_summary", "今天的概况：当前时间、逾期和今天的任务、进行中的任务、本周完成数、正在运行的脚本、今天的计划（便利贴）。先调这个了解全局。",
            """{"type":"object","properties":{}}""", true),
        new("list_tasks", "列出任务。view：today（含逾期和进行中）、waiting（等用户决定）、upcoming（以后）、open（所有未完成，默认）、done、all、deleted（30 天内删除的）。",
            """{"type":"object","properties":{"view":{"type":"string","enum":["today","waiting","upcoming","open","done","all","deleted"]},"project":{"type":"string"},"q":{"type":"string","description":"按文字筛选"},"limit":{"type":"integer","minimum":1,"maximum":500}}}""", true),
        new("add_task", "新增任务。可以只传 quick 一句话，例如“明天15:00 交周报 #工作 !高 每周”；也可以分字段传，分字段的值优先。",
            """{"type":"object","properties":{"quick":{"type":"string"},"title":{"type":"string"},""" + TaskFields + "}}"),
        new("update_task", "修改任务，只传要改的字段。status：todo / doing / done。",
            """{"type":"object","properties":{"id":{"type":"string"},"title":{"type":"string"},"status":{"type":"string","enum":["todo","doing","done"]},""" + TaskFields + """},"required":["id"]}"""),
        new("complete_task", "把任务标记为完成。重复任务会自动生成下一条。",
            """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}"""),
        new("delete_task", "删除任务，30 天内可以用 restore_task 恢复。",
            """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}"""),
        new("restore_task", "恢复删除的任务。", """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}"""),
        new("propose_plan", "给任务起草人机协作计划。草稿要用户在启动器里确认后才能执行；用户确认过的计划不能再用这个改。by 填 me（用户本人）或 AI 的 id；定方向、划边界、验收要分给 me。",
            """{"type":"object","properties":{"id":{"type":"string","description":"任务 id"},"steps":{"type":"array","items":{"type":"object","properties":{"text":{"type":"string"},"ask":{"type":"string","description":"给执行者的具体要求"},"by":{"type":"string"}},"required":["text"]}},"questions":{"type":"array","items":{"type":"string"},"description":"需要用户先决定的问题"}},"required":["id","steps"]}"""),
        new("get_step", "领取任务计划里当前要做的一步：返回目标、边界、前面的结论和具体要求。必须遵守其中的边界。",
            """{"type":"object","properties":{"id":{"type":"string","description":"任务 id"}},"required":["id"]}""", true),
        new("submit_step", "交上当前这一步的结果。交上后由用户决定采用还是退回，不要自己接着做下一步。",
            """{"type":"object","properties":{"id":{"type":"string","description":"任务 id"},"step":{"type":"string","description":"get_step 返回的步骤 id"},"result":{"type":"string"}},"required":["id","step","result"]}"""),
        new("list_items", "列出启动器里的快捷方式和脚本，拿到 id 才能启动。",
            """{"type":"object","properties":{"q":{"type":"string"},"group":{"type":"string"}}}""", true),
        new("launch_item", "打开一个快捷方式（程序、文件夹、文件或网址），或者一个工作区（一次打开一组）。脚本请用 run_script。",
            """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}"""),
        new("add_url", "新增一个网址快捷方式。",
            """{"type":"object","properties":{"url":{"type":"string"},"name":{"type":"string"},"group":{"type":"string","description":"分区 id"}},"required":["url"]}"""),
        new("run_script", "运行一个脚本条目并返回输出。只能运行用户勾选了“允许 AI 运行”的脚本。超过 wait 秒没跑完会先返回 running=true，再用 get_run 查。",
            """{"type":"object","properties":{"id":{"type":"string"},"wait":{"type":"integer","minimum":0,"maximum":60,"description":"最多等几秒，默认 20"}},"required":["id"]}"""),
        new("get_run", "查看一次脚本运行的状态和输出。", """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}""", true),
        new("get_day_plan", "看某天的计划（桌面便利贴上的那张）：每一条的 id、时间、内容、是否做完、连着的任务，还有备注。ai=true 的是你（AI）改过、用户还没确认的。date 不填是今天。",
            """{"type":"object","properties":{"date":{"type":"string","description":"今天 / 明天 / 昨天 / YYYY-MM-DD，默认今天"}}}""", true),
        new("set_day_plan", "整份重排某天的计划（覆盖原来的条目）。用户自己写的条目除非他要求，否则请保留。改动会在便利贴上标出来，用户可以保留或一键撤回。条目的 text 可以写“9:00 写论文”“9:00-10:30 开会”，也可以分开传 start/end。要保留原来的条目就带上它的 id。",
            """{"type":"object","properties":{"date":{"type":"string"},"items":{"type":"array","items":{"type":"object","properties":{"id":{"type":"string","description":"原来条目的 id，不填就是新加的"},"text":{"type":"string"},"start":{"type":"string","description":"HH:mm"},"end":{"type":"string","description":"HH:mm"},"done":{"type":"boolean"},"taskId":{"type":"string","description":"对应的任务 id，勾掉这条时任务也会完成"}},"required":["text"]}},"note":{"type":"string","description":"备注，不传就不改"}},"required":["items"]}"""),
        new("add_day_plan_item", "往某天的计划里加一条。text 可以带时间开头，比如“14:00-15:30 改论文第三章”。",
            """{"type":"object","properties":{"date":{"type":"string"},"text":{"type":"string"},"start":{"type":"string"},"end":{"type":"string"},"taskId":{"type":"string"}},"required":["text"]}"""),
        new("update_day_plan_item", "改计划里的一条，只传要改的字段。start / end 传空字符串表示去掉时间。",
            """{"type":"object","properties":{"date":{"type":"string"},"id":{"type":"string"},"text":{"type":"string"},"start":{"type":"string"},"end":{"type":"string"},"done":{"type":"boolean"}},"required":["id"]}"""),
        new("remove_day_plan_item", "删掉计划里的一条。用户可以在便利贴上撤回。",
            """{"type":"object","properties":{"date":{"type":"string"},"id":{"type":"string"}},"required":["id"]}"""),
        new("set_day_plan_note", "写便利贴下面的备注（覆盖原来的）。适合写今天的重点、给用户的提醒。",
            """{"type":"object","properties":{"date":{"type":"string"},"note":{"type":"string"}},"required":["note"]}"""),
        new("list_writing", "列出写作台里的文稿：id、标题、阶段（understand 对齐理解 / draft 起稿 / review 审稿 / done 写完了）、还有几条意见等用户决定。",
            """{"type":"object","properties":{}}""", true),
        new("get_writing", "看写作台里的一篇文稿：作者写的问题和验收标准、AI 的复述和追问、正文、审稿意见和作者的决定、作者认可的写法（风格卡）。",
            """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}""", true),
        new("submit_understanding", "以写作搭档的身份交一份复述和追问：用你自己的话复述这一段要写什么，再从不同角度追问作者（最多 5 个）。作者确认理解对了才能起稿，确认只能由作者在界面上做。",
            """{"type":"object","properties":{"id":{"type":"string"},"understanding":{"type":"string"},"questions":{"type":"array","items":{"type":"string"}}},"required":["id","understanding"]}"""),
        new("add_review_comments", "以审稿人的身份给一篇文稿提意见。意见会排在作者面前，由作者逐条决定采纳不采纳；你不能直接改正文。quote 请逐字引用正文里有问题的句子。",
            """{"type":"object","properties":{"id":{"type":"string"},"reviewer":{"type":"string","description":"你的名字，比如 Claude Code"},"comments":{"type":"array","items":{"type":"object","properties":{"quote":{"type":"string"},"problem":{"type":"string"},"suggestion":{"type":"string"},"severity":{"type":"string","enum":["high","medium","low"]}},"required":["problem"]}}},"required":["id","comments"]}"""),
        new("notify", "在用户的 Windows 桌面弹一条通知。",
            """{"type":"object","properties":{"title":{"type":"string"},"text":{"type":"string"}},"required":["text"]}"""),
    ];

    public async Task<JsonNode> CallAsync(string name, JsonObject args)
    {
        switch (name)
        {
            case "get_summary": return Summary();

            case "list_tasks":
            {
                var limit = Math.Clamp(Int(args, "limit") ?? 100, 1, 500);
                var found = hub.Tasks.Query(Str(args, "view") ?? "open", Str(args, "project"), Str(args, "q"));
                return new JsonObject { ["total"] = found.Count, ["tasks"] = TaskArray(found.Take(limit)) };
            }

            case "add_task":
            {
                var quick = Str(args, "quick");
                if (string.IsNullOrWhiteSpace(quick) && string.IsNullOrWhiteSpace(Str(args, "title")))
                    throw new ApiException(400, "要有 quick 或 title");
                var draft = string.IsNullOrWhiteSpace(quick) ? new TaskItem() : QuickAddParser.Parse(quick, hub.Tasks.Now);
                Apply(draft, args);
                draft.Source = "api";
                return TaskJson(hub.Tasks.Add(draft));
            }

            case "propose_plan":
            {
                var t = NeedTask(args);
                if (t.Plan == Models.Plans.Active) throw new ApiException(403, "用户已经确认了计划，要改请让用户在启动器里点“改计划”");
                if (args["steps"] is not JsonArray a || hub.Plans.ReadSteps(a) is not { Count: > 0 } steps) throw new ApiException(400, "steps 是空的");
                var questions = (args["questions"] as JsonArray ?? []).Select(q => q?.ToString() ?? "").Where(q => q.Length > 0).Take(5).ToList();
                hub.Plans.SetDraft(t.Id, steps, questions);
                return Ok("草稿已放进启动器，等用户确认");
            }

            case "get_step":
            {
                var t = NeedTask(args);
                if (t.Plan != Models.Plans.Active) throw new ApiException(409, t.Plan is null ? "这个任务没有计划" : "计划还没有经过用户确认");
                var s = Models.Plans.Current(t) ?? throw new ApiException(409, "所有步骤都做完了，等用户确认完成");
                if (s.WaitingForUser) throw new ApiException(409, "这一步的结果正在等用户决定");
                return new JsonObject
                {
                    ["task"] = t.Id, ["step"] = s.Id, ["by"] = s.By ?? "me", ["canEditFiles"] = s.CanEdit, ["folder"] = t.Folder,
                    ["prompt"] = PlanService.BuildPrompt(t, s),
                };
            }

            case "submit_step":
            {
                var t = NeedTask(args);
                var id = Need(args, "step");
                if (t.Steps.Find(s => s.Id == id) is { By: null }) throw new ApiException(403, "这一步要用户本人来做");
                try { hub.Plans.Submit(t.Id, id, Need(args, "result")); }
                catch (InvalidOperationException ex) { throw new ApiException(409, ex.Message); }
                hub.Notify("有一步等你决定", t.Title);
                return Ok("已交上，等用户决定");
            }

            case "update_task":
                GuardPlan(args, args.Select(p => p.Key).Except(["id", "due", "time", "priority", "tags", "project", "repeat"]).ToList());
                return TaskJson(hub.Tasks.Update(Need(args, "id"), t => Apply(t, args)) ?? throw NoTask(args));

            case "complete_task":
                GuardPlan(args, ["status"]);
                return TaskJson(hub.Tasks.Update(Need(args, "id"), t => t.Status = TaskStatuses.Done) ?? throw NoTask(args));

            case "delete_task":
                GuardPlan(args, ["删除"]);
                return hub.Tasks.Delete(Need(args, "id")) ? Ok("已删除，30 天内可以恢复") : throw NoTask(args);

            case "restore_task":
                return hub.Tasks.Restore(Need(args, "id")) ? Ok("已恢复") : throw NoTask(args);

            case "list_items":
            {
                var q = Str(args, "q");
                var group = Str(args, "group");
                var items = new JsonArray();
                var found = string.IsNullOrWhiteSpace(q) ? hub.Config.Items : hub.Search(q, 500); // q 也认拼音和首字母
                foreach (var i in found)
                    if (string.IsNullOrEmpty(group) || i.Group.Equals(group, StringComparison.OrdinalIgnoreCase))
                        items.Add((JsonNode)ItemJson(i));
                var groups = new JsonArray();
                foreach (var g in hub.Config.Groups) groups.Add((JsonNode)new JsonObject { ["id"] = g.Id, ["name"] = g.Name });
                return new JsonObject { ["groups"] = groups, ["items"] = items };
            }

            case "launch_item":
            {
                var item = NeedItem(args);
                if (item.Type == ItemTypes.Script) throw new ApiException(400, "这是脚本，请用 run_script");
                if (item.Type == ItemTypes.Workspace)
                {
                    var w = hub.LaunchWorkspace(item, fromApi: true);
                    return Ok(w.Failed.Count == 0 ? $"已打开工作区 {item.Name}（{w.Opened} 个）" : $"已打开 {w.Opened} 个，没打开：{string.Join("、", w.Failed)}");
                }
                var r = hub.Launch(item);
                return r.Ok ? Ok($"已打开 {item.Name}") : throw new ApiException(409, r.Message ?? "启动失败");
            }

            case "add_url":
            {
                var url = LauncherHub.NormalizeTarget(Need(args, "url"));
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
                    throw new ApiException(400, "只能新增 http 或 https 网址");
                return ItemJson(hub.AddItem(url, Str(args, "name"), Str(args, "group"), null, i => i.Source = "api"));
            }

            case "run_script":
            {
                var item = NeedItem(args);
                if (item.Type != ItemTypes.Script) throw new ApiException(400, "这不是脚本，请用 launch_item");
                if (!item.AllowApi)
                    throw new ApiException(403, $"用户没有允许 AI 运行“{item.Name}”。请让用户在启动器里右键这个脚本，点“编辑”，勾选“允许 AI 运行”。");
                var run = hub.Scripts.Start(item);
                var wait = Math.Clamp(Int(args, "wait") ?? 20, 0, 60);
                await Task.WhenAny(run.Completion, Task.Delay(TimeSpan.FromSeconds(wait))).ConfigureAwait(false);
                return RunJson(run);
            }

            case "get_day_plan":
                return PlanJson(hub.Daily.Get(Day(args)));

            case "set_day_plan":
            {
                var date = Day(args);
                if (args["items"] is not JsonArray list) throw new ApiException(400, "items 要是数组");
                var wanted = list.OfType<JsonObject>().Select(o => (Id: Str(o, "id"), Item: PlanItemFrom(o))).ToList();
                var plan = hub.Daily.Change(date, true, p =>
                {
                    var old = p.Items.ToDictionary(i => i.Id);
                    p.Items = wanted.Select(w =>
                    {
                        if (w.Id is { Length: > 0 } id && old.TryGetValue(id, out var keep))
                        {
                            var copy = keep.Copy();
                            copy.Text = w.Item.Text; copy.Start = w.Item.Start; copy.End = w.Item.End;
                            copy.Done = w.Item.Done; copy.TaskId = w.Item.TaskId ?? keep.TaskId;
                            return copy;
                        }
                        return w.Item;
                    }).ToList();
                    if (Str(args, "note") is { } note) p.Note = note;
                });
                return PlanJson(plan);
            }

            case "add_day_plan_item":
            {
                var item = PlanItemFrom(args);
                return PlanJson(hub.Daily.Change(Day(args), true, p => p.Items.Add(item)), item.Id);
            }

            case "update_day_plan_item":
            {
                var date = Day(args);
                var id = Need(args, "id");
                if (Bool(args, "done") is { } done && args.Count(kv => kv.Key is "text" or "start" or "end") == 0)
                    return PlanJson(hub.SetPlanDone(date, id, done, byAi: true), id);
                var plan = hub.Daily.Change(date, true, p =>
                {
                    var i = p.Items.FirstOrDefault(x => x.Id == id) ?? throw new ApiException(404, $"计划里没有这一条：{id}");
                    if (Str(args, "text") is { } text)
                    {
                        var (s, e, t) = DailyPlans.ParseLine(text);
                        i.Text = t;
                        if (s is not null) { i.Start = s; i.End = e; }
                    }
                    if (Str(args, "start") is { } start) i.Start = start.Length == 0 ? null : DailyPlans.NormalizeTime(start) ?? throw new ApiException(400, $"时间看不懂：{start}");
                    if (Str(args, "end") is { } end) i.End = end.Length == 0 ? null : DailyPlans.NormalizeTime(end) ?? throw new ApiException(400, $"时间看不懂：{end}");
                    if (Bool(args, "done") is { } d) i.Done = d;
                });
                return PlanJson(plan, id);
            }

            case "remove_day_plan_item":
            {
                var id = Need(args, "id");
                return PlanJson(hub.Daily.Change(Day(args), true, p =>
                {
                    if (p.Items.RemoveAll(x => x.Id == id) == 0) throw new ApiException(404, $"计划里没有这一条：{id}");
                }));
            }

            case "set_day_plan_note":
            {
                var note = Need(args, "note");
                return PlanJson(hub.Daily.Change(Day(args), true, p => p.Note = note));
            }

            case "list_writing":
                return new JsonObject
                {
                    ["docs"] = new JsonArray(hub.Writing.List().Select(d => (JsonNode?)new JsonObject
                    {
                        ["id"] = d.Id, ["title"] = d.Title, ["stage"] = d.Stage, ["pendingComments"] = d.PendingComments,
                        ["understandingConfirmed"] = d.UnderstandingConfirmed, ["updated"] = d.Updated.ToString("yyyy-MM-dd HH:mm"),
                    }).ToArray()),
                };

            case "get_writing":
                return WritingJson(NeedDoc(args));

            case "submit_understanding":
            {
                var d = NeedDoc(args);
                var qs = (args["questions"] as JsonArray ?? []).Select(q => q?.ToString() ?? "");
                var after = Guard(() => hub.Writing.SubmitUnderstanding(d.Id, Need(args, "understanding"), qs));
                return Ok("已交给作者，等他确认理解或者回答追问");
            }

            case "add_review_comments":
            {
                var d = NeedDoc(args);
                if (args["comments"] is not JsonArray array) throw new ApiException(400, "comments 要是数组");
                var reviewer = Str(args, "reviewer") is { Length: > 0 } r ? r : "AI 审稿人";
                var after = Guard(() => hub.Writing.AddComments(d.Id, reviewer, WritingPrompts.ReadComments(array)));
                return Ok($"已交给作者，现在有 {after.PendingComments} 条意见等他决定");
            }

            case "get_run":
                return RunJson(hub.Scripts.Get(Need(args, "id")) ?? throw new ApiException(404, "没有这次运行，可能已经被清理"));

            case "notify":
                hub.Notify(Str(args, "title") is { Length: > 0 } heading ? heading : "MyLauncher", Need(args, "text"));
                return Ok("已发出通知");

            default: throw new ApiException(404, $"没有这个工具：{name}");
        }
    }

    private WritingDoc NeedDoc(JsonObject args) =>
        hub.Writing.Get(Need(args, "id")) ?? throw new ApiException(404, "写作台里没有这篇文稿，用 list_writing 看看有哪些");

    private static WritingDoc Guard(Func<WritingDoc> f)
    {
        try { return f(); }
        catch (InvalidOperationException ex) { throw new ApiException(409, ex.Message); }
    }

    private JsonObject WritingJson(WritingDoc d) => new()
    {
        ["id"] = d.Id, ["title"] = d.Title, ["stage"] = d.Stage,
        ["purpose"] = d.Purpose, ["criteria"] = d.Criteria, ["material"] = d.Material,
        ["understanding"] = d.Understanding, ["understandingConfirmed"] = d.UnderstandingConfirmed,
        ["questions"] = new JsonArray(d.Questions.Select(q => (JsonNode?)new JsonObject { ["text"] = q.Text, ["answer"] = q.Answer }).ToArray()),
        ["draft"] = d.Draft,
        ["comments"] = new JsonArray(d.Comments.Select(c => (JsonNode?)new JsonObject
        {
            ["round"] = c.Round, ["reviewer"] = c.Reviewer, ["quote"] = c.Quote, ["problem"] = c.Problem, ["suggestion"] = c.Suggestion,
            ["severity"] = c.Severity, ["decision"] = c.Decision ?? "pending", ["note"] = c.Note, ["applied"] = c.Applied,
        }).ToArray()),
        ["style"] = new JsonArray(hub.Writing.Style().Rules.Select(r => (JsonNode?)JsonValue.Create(r.Text)).ToArray()),
        ["note"] = "确认理解、采纳意见、改正文、改风格卡都只有作者能在界面上做；你可以交复述和追问（submit_understanding），或者当审稿人提意见（add_review_comments）。",
    };

    private JsonObject Summary()
    {
        var now = hub.Tasks.Now;
        var monday = now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7));
        var today = hub.Tasks.Query("today");
        var running = new JsonArray();
        foreach (var r in hub.Scripts.Runs.Where(r => r.Running)) running.Add((JsonNode)new JsonObject { ["run"] = r.Id, ["name"] = r.Name });
        return new JsonObject
        {
            ["now"] = now.ToString("yyyy-MM-dd HH:mm dddd", System.Globalization.CultureInfo.GetCultureInfo("zh-CN")),
            ["today"] = TaskArray(today),
            ["waitingForUser"] = new JsonArray(hub.Tasks.Query("waiting").Select(t => (JsonNode?)new JsonObject { ["id"] = t.Id, ["title"] = t.Title }).ToArray()),
            ["overdueCount"] = today.Count(t => t.IsOverdue(now)),
            ["openCount"] = hub.Tasks.Query("open").Count,
            ["upcoming"] = TaskArray(hub.Tasks.Query("upcoming").Take(5)),
            ["completedThisWeek"] = hub.Tasks.CompletedSince(monday),
            ["runningScripts"] = running,
            ["dayPlan"] = PlanJson(hub.Daily.Get(hub.Daily.Today)),
        };
    }

    // ---------- 读参数 ----------

    private void Apply(TaskItem t, JsonObject a)
    {
        if (Str(a, "title") is { } title) t.Title = title;
        if (Str(a, "notes") is { } notes) t.Notes = notes;
        if (Str(a, "project") is { } project) t.Project = project;
        if (Str(a, "status") is { } status)
            t.Status = TaskStatuses.IsKnown(status) ? status : throw new ApiException(400, "status 只能是 todo、doing、done");
        if (Str(a, "repeat") is { } repeat)
            t.Repeat = repeat.Length == 0 ? null : TaskRepeats.IsKnown(repeat) ? repeat : throw new ApiException(400, "repeat 只能是 daily、workdays、weekly、monthly");
        if (Int(a, "priority") is { } p) t.Priority = p;
        if (Str(a, "due") is { } due)
            t.Due = due.Trim().Length == 0 ? null : QuickAddParser.ParseDate(due, hub.Tasks.Now) ?? throw new ApiException(400, $"看不懂日期：{due}");
        if (Str(a, "time") is { } time)
            t.Time = time.Trim().Length == 0 ? null : QuickAddParser.ParseTime(time) ?? throw new ApiException(400, $"看不懂时间：{time}");
        if (t.Time is not null && t.Due is null) t.Due = DateOnly.FromDateTime(hub.Tasks.Now);
        if (a["tags"] is JsonArray tags) t.Tags = tags.Select(x => x?.ToString() ?? "").ToList();
        if (a["steps"] is JsonArray steps)
            t.Steps = steps.Select(x => x is JsonObject o
                ? new TaskStep { Text = Str(o, "text") ?? "", Done = o["done"]?.ToString() == "true" }
                : new TaskStep { Text = x?.ToString() ?? "" }).ToList();
    }

    /// <summary>字段不存在返回 null；写了 null 按空字符串处理，表示清空。</summary>
    private DateOnly Day(JsonObject a) =>
        hub.Daily.ParseDate(Str(a, "date")) ?? throw new ApiException(400, $"日期看不懂：{Str(a, "date")}，用 今天 / 明天 / YYYY-MM-DD");

    private static bool? Bool(JsonObject a, string key) =>
        a.TryGetPropertyValue(key, out var v) && v is JsonValue j && j.TryGetValue<bool>(out var b) ? b
        : bool.TryParse(Str(a, key), out var parsed) ? parsed : null;

    /// <summary>接口传来的一条计划：text 里可以带时间，start / end 单独传的优先。</summary>
    private static PlanItem PlanItemFrom(JsonObject o)
    {
        var (s, e, text) = DailyPlans.ParseLine(Need(o, "text"));
        if (Str(o, "start") is { Length: > 0 } start) s = DailyPlans.NormalizeTime(start) ?? throw new ApiException(400, $"时间看不懂：{start}");
        if (Str(o, "end") is { Length: > 0 } end) e = DailyPlans.NormalizeTime(end) ?? throw new ApiException(400, $"时间看不懂：{end}");
        if (text.Length == 0) throw new ApiException(400, "text 不能是空的");
        return new PlanItem { Id = DailyPlans.NewId(), Text = text, Start = s, End = e, Done = Bool(o, "done") ?? false, TaskId = Str(o, "taskId") is { Length: > 0 } t ? t : null };
    }

    private static JsonObject PlanJson(DayPlan p, string? changed = null)
    {
        var items = new JsonArray();
        foreach (var i in p.Items)
            items.Add((JsonNode)new JsonObject
            {
                ["id"] = i.Id, ["start"] = i.Start, ["end"] = i.End, ["text"] = i.Text, ["done"] = i.Done,
                ["taskId"] = i.TaskId, ["ai"] = i.Ai,
            });
        var o = new JsonObject { ["date"] = p.Date, ["items"] = items, ["note"] = p.Note, ["waitingForUser"] = p.PendingAi };
        if (changed is not null) o["changed"] = changed;
        return o;
    }

    private static string? Str(JsonObject a, string key) => a.TryGetPropertyValue(key, out var v) ? v?.ToString() ?? "" : null;
    private static int? Int(JsonObject a, string key) => int.TryParse(Str(a, key), out var n) ? n : null;

    private static string Need(JsonObject a, string key) =>
        Str(a, key) is { Length: > 0 } s ? s : throw new ApiException(400, $"缺少 {key}");

    private Item NeedItem(JsonObject a) =>
        hub.FindItem(Need(a, "id")) ?? throw new ApiException(404, $"没有这个条目：{Str(a, "id")}，先用 list_items 查 id");

    private TaskItem NeedTask(JsonObject a) => hub.Tasks.Get(Need(a, "id")) ?? throw NoTask(a);

    /// <summary>有计划的任务，内容和完成状态由用户掌握，接口只能改日期这类安排。</summary>
    private void GuardPlan(JsonObject a, List<string> fields)
    {
        if (fields.Count > 0 && hub.Tasks.Get(Str(a, "id")) is { Plan: not null })
            throw new ApiException(403, $"这个任务有协作计划，{string.Join("、", fields)} 要由用户在启动器里操作。你可以用 get_step 领步骤、submit_step 交结果。");
    }

    private static ApiException NoTask(JsonObject a) => new(404, $"没有这条任务：{Str(a, "id")}");

    // ---------- 输出 ----------

    private static JsonObject Ok(string message) => new() { ["ok"] = true, ["message"] = message };

    private JsonNode TaskJson(TaskItem t)
    {
        var o = JsonSerializer.SerializeToNode(t, LauncherJson.Default.TaskItem)!.AsObject();
        o.Remove("reminded");
        if (t.IsOverdue(hub.Tasks.Now)) o["overdue"] = true;
        return o;
    }

    private JsonArray TaskArray(IEnumerable<TaskItem> tasks) => new(tasks.Select(t => (JsonNode?)TaskJson(t)).ToArray());

    private static JsonObject ItemJson(Item i)
    {
        var o = new JsonObject { ["id"] = i.Id, ["name"] = i.Name, ["type"] = i.Type, ["group"] = i.Group, ["target"] = i.Target };
        if (i.Type == ItemTypes.Script) o["allowed"] = i.AllowApi;
        return o;
    }

    private static JsonObject RunJson(ScriptRun r) => new()
    {
        ["run"] = r.Id, ["name"] = r.Name, ["running"] = r.Running, ["exitCode"] = r.ExitCode, ["output"] = r.Output(),
    };
}
