using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>
/// 人机协作计划：拼提示词、运行命令行 AI、收结果。
/// 原则是 AI 只能提交，不能决定——确认计划、放开改文件、采用结果都只有用户能做。
/// </summary>
public sealed class PlanService(LauncherHub hub)
{
    public const string RunPrefix = "plan:";
    private const int MaxPastResult = 6000, MaxPastTotal = 24000;
    public static readonly TimeSpan RunLimit = TimeSpan.FromMinutes(30);

    private readonly object _gate = new();

    public IReadOnlyList<Assistant> Assistants => Assistant.For(hub.Config);
    public Assistant? Find(string? id) => Assistants.FirstOrDefault(a => a.Id == id);

    // ---------- 提示词 ----------

    /// <summary>发给 AI 的完整内容：目标、背景、边界、前面采用过的结论、这一步的要求。</summary>
    public static string BuildPrompt(TaskItem task, TaskStep step)
    {
        var sb = new StringBuilder();
        void Part(string title, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text)) sb.Append("## ").AppendLine(title).AppendLine(text.Trim()).AppendLine();
        }
        Part("总目标", task.Title);
        Part("背景", task.Notes);
        Part("边界（必须遵守）", task.Rules);

        var past = new StringBuilder();
        // 离得近的步骤更有用，超长时先舍弃早的
        foreach (var s in task.Steps.TakeWhile(s => s.Id != step.Id).Where(s => s.Done && s.Result is not null).Reverse())
        {
            var r = s.Result!.Length > MaxPastResult ? s.Result[..MaxPastResult] + "\n……（后面省略）" : s.Result;
            if (past.Length + r.Length > MaxPastTotal) break;
            past.Insert(0, $"### {s.Text}\n{r}\n\n");
        }
        Part("前面步骤的结论（用户已经确认）", past.ToString());
        Part("你这一步要做的", step.Ask is null ? step.Text : step.Text + "\n" + step.Ask);
        if (step.Feedback is not null)
        {
            Part("你上一次的结果", step.Result);
            Part("用户退回的意见，请按这个重做", step.Feedback);
        }
        sb.AppendLine("## 要求");
        sb.AppendLine("- 只做这一步，不要提前做后面的事。");
        sb.AppendLine("- 需要越过边界，或者有几种做法要取舍时，停下来写明选项和你的建议，由用户决定。");
        sb.AppendLine(step.CanEdit ? "- 可以修改当前文件夹里的文件。结束时列出改了哪些文件、为什么改。" : "- 不要修改任何文件，只给出结果。");
        sb.Append("- 最后直接给出这一步的完整结果，后面的步骤会用到它。");
        return sb.ToString();
    }

    /// <summary>起草计划的提示词。接口和网页 AI 用同一份。</summary>
    public string BuildPlannerPrompt(TaskItem task)
    {
        var sb = new StringBuilder("你帮用户把一个任务拆成人和 AI 协作的计划草稿。计划由用户修改和确认，你只负责起草。\n\n");
        sb.AppendLine($"任务：{task.Title}");
        if (task.Notes is not null) sb.AppendLine($"背景：{task.Notes}");
        sb.AppendLine($"边界：{task.Rules ?? "用户还没写"}");
        if (task.Steps.Count > 0) sb.AppendLine("用户已经写的步骤：" + string.Join("；", task.Steps.Select(s => s.Text)));
        sb.AppendLine("\n可以分派的对象：");
        sb.AppendLine("- me：用户本人。定方向、划边界、做取舍、验收，必须由 me 来做");
        foreach (var a in Assistants)
            sb.AppendLine(a.IsCli ? $"- {a.Id}：{a.Name}，命令行 AI，能读写电脑上的项目文件" : $"- {a.Id}：{a.Name}，网页 AI，适合讨论、调研、写作");
        sb.Append("""

            要求：
            - 3 到 7 步，每一步只交给一个对象，产出要具体，能让用户判断行不行
            - 关键决定单独作为一步交给 me，不要藏在 AI 的步骤里
            - 有信息不够、必须用户先定的事，写进 questions，最多 3 个，没有就给空数组
            - 只输出 JSON，不要别的文字，格式：
            {"questions":["…"],"steps":[{"text":"一句话说明这一步","ask":"给执行者的具体要求","by":"me"}]}
            """);
        return sb.ToString();
    }

    /// <summary>从 AI 的回答里取出计划。前后有说明文字或代码块标记也能认。</summary>
    public (List<TaskStep> Steps, List<string> Questions) ParsePlan(string text)
    {
        int start = text.IndexOf('{'), end = text.LastIndexOf('}');
        if (start < 0 || end <= start) throw new FormatException("回答里没有找到计划，要包含 JSON 内容");
        JsonNode? root;
        try { root = JsonNode.Parse(text[start..(end + 1)], documentOptions: new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException ex) { throw new FormatException("计划的 JSON 格式不对", ex); }
        if (root is not JsonObject o || o["steps"] is not JsonArray array) throw new FormatException("回答里没有 steps");
        var steps = ReadSteps(array);
        if (steps.Count == 0) throw new FormatException("计划里没有步骤");
        var questions = (o["questions"] as JsonArray ?? []).Select(q => q?.ToString() ?? "").Where(q => q.Trim().Length > 0).Take(5).ToList();
        return (steps, questions);
    }

    /// <summary>AI 给的步骤一律不带改文件的权限，不认识的执行人改成用户自己。</summary>
    public List<TaskStep> ReadSteps(JsonArray array) => array.OfType<JsonObject>().Take(20).Select(s => new TaskStep
    {
        Text = s["text"]?.ToString() ?? "", Ask = s["ask"]?.ToString(), By = Find(s["by"]?.ToString())?.Id,
    }).Where(s => !string.IsNullOrWhiteSpace(s.Text)).ToList();

    /// <summary>把草稿放进任务。已经做完的步骤保留，其余换成新的。</summary>
    public TaskItem? SetDraft(string taskId, List<TaskStep> steps, List<string>? questions) => hub.Tasks.Update(taskId, t =>
    {
        t.Steps = [.. t.Steps.Where(s => s.Done), .. steps];
        t.Questions = questions;
        t.Plan = Plans.Draft;
    });

    // ---------- 执行 ----------

    /// <summary>正在运行的命令行 AI。同一时间只跑一个，避免互相覆盖文件，也省内存。</summary>
    public ScriptRun? Running => hub.Scripts.Runs.FirstOrDefault(r => r.Running && r.ItemId.StartsWith(RunPrefix));

    public static string RunId(string taskId, string? stepId) => $"{RunPrefix}{taskId}:{stepId}";

    public ScriptRun? LastRun(string taskId, string? stepId) => hub.Scripts.Runs.LastOrDefault(r => r.ItemId == RunId(taskId, stepId));

    /// <summary>让命令行 AI 做当前这一步，跑完把回答放进结果，等用户决定。</summary>
    public ScriptRun Run(string taskId, string stepId)
    {
        lock (_gate)
        {
            var (task, step) = NeedCurrent(taskId, stepId);
            var ai = Find(step.By);
            if (ai is not { IsCli: true }) throw new InvalidOperationException("这一步没有分给命令行 AI");
            if (Running is { } busy) throw new InvalidOperationException($"{busy.Name} 还在运行，一次只跑一个");
            var folder = LaunchService.Expand(task.Folder);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) throw new InvalidOperationException("先在“目标和边界”里选好项目文件夹");
            var command = step.CanEdit ? ai.EditCommand : ai.Command;
            if (string.IsNullOrWhiteSpace(command)) throw new InvalidOperationException($"{ai.Name} 没有设置能改文件的命令");

            var item = new Item { Id = RunId(taskId, stepId), Name = $"{ai.Name}：{step.Text}", Type = ItemTypes.Script, Target = command, WorkDir = folder };
            var run = hub.Scripts.Start(item, BuildPrompt(task, step), RunLimit);
            _ = CollectAsync(run, taskId, stepId);
            return run;
        }
    }

    private async Task CollectAsync(ScriptRun run, string taskId, string stepId)
    {
        await run.Completion.ConfigureAwait(false);
        if (run.ExitCode != 0 || run.Stopped) return; // 失败时不当成结果，用户可以看输出
        var answer = run.Answer().Trim();
        if (answer.Length == 0) return;
        try { Submit(taskId, stepId, answer); }
        catch (InvalidOperationException) { } // 运行期间用户改了计划
    }

    /// <summary>交上结果，等用户决定。</summary>
    public TaskItem Submit(string taskId, string stepId, string result)
    {
        if (string.IsNullOrWhiteSpace(result)) throw new InvalidOperationException("结果是空的");
        NeedCurrent(taskId, stepId);
        return Change(taskId, stepId, s => { s.Result = result; s.Feedback = null; });
    }

    // ---------- 只有用户能做的决定 ----------

    public TaskItem Approve(string taskId)
    {
        var t = hub.Tasks.Get(taskId) ?? throw new InvalidOperationException("任务已经不在了");
        if (t.Steps.Count == 0) throw new InvalidOperationException("计划里还没有步骤");
        return hub.Tasks.Update(taskId, x => { x.Plan = Plans.Active; if (x.Status == TaskStatuses.Todo) x.Status = TaskStatuses.Doing; })!;
    }

    public TaskItem Accept(string taskId, string stepId, string? result)
    {
        NeedCurrent(taskId, stepId);
        return Change(taskId, stepId, s => { s.Result = result; s.Feedback = null; s.Done = true; });
    }

    public TaskItem Reject(string taskId, string stepId, string feedback)
    {
        NeedCurrent(taskId, stepId);
        return Change(taskId, stepId, s => s.Feedback = string.IsNullOrWhiteSpace(feedback) ? "结果不符合要求，请重新做。" : feedback);
    }

    /// <summary>重新打开一个做完的步骤；它后面的步骤依赖它的结论，也一起重新打开。</summary>
    public TaskItem Reopen(string taskId, string stepId) => hub.Tasks.Update(taskId, t =>
    {
        var i = t.Steps.FindIndex(s => s.Id == stepId);
        if (i >= 0) foreach (var s in t.Steps.Skip(i)) s.Done = false;
    }) ?? throw new InvalidOperationException("任务已经不在了");

    private TaskItem Change(string taskId, string stepId, Action<TaskStep> change) =>
        hub.Tasks.Update(taskId, t => change(t.Steps.First(s => s.Id == stepId))) ?? throw new InvalidOperationException("任务已经不在了");

    private (TaskItem, TaskStep) NeedCurrent(string taskId, string stepId)
    {
        var t = hub.Tasks.Get(taskId) ?? throw new InvalidOperationException("任务已经不在了");
        if (t.Plan != Plans.Active) throw new InvalidOperationException("计划还没有经过用户确认");
        var current = Plans.Current(t);
        return current is not null && current.Id == stepId ? (t, current) : throw new InvalidOperationException("这不是当前要做的步骤");
    }
}
