using System.Text;
using System.Text.Json;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>
/// 写作台：和 AI 一起写一段文字。流程照“先对齐理解 → 起稿 → 多轮审稿 → 逐条采纳 → 沉淀风格卡”走，
/// 每一步都由用户点头：确认理解、采纳意见、改风格卡都只有用户能做，AI（包括接口）只能提交。
/// 流程数据存在 writing\docs\{id}.json，正文同时写成 Markdown 放到用户选的文件夹。
/// </summary>
public sealed class WritingDesk
{
    public const int MaxVersions = 30;
    public const int StaleDays = 30;

    private readonly LauncherHub _hub;
    private readonly string _dir, _stylePath;
    private readonly Func<DateTime> _now;
    private readonly object _gate = new();
    private readonly Dictionary<string, (WritingDoc Doc, (DateTime, long) Stamp)> _cache = [];

    /// <summary>某篇文稿变了（参数是 id，风格卡变了是 "style"）。可能在后台线程触发。</summary>
    public event Action<string>? Changed;

    public WritingDesk(LauncherHub hub, string dataDirectory, Func<DateTime>? now = null)
    {
        _hub = hub;
        _dir = Path.Combine(dataDirectory, "writing", "docs");
        _stylePath = Path.Combine(dataDirectory, "writing", "style.json");
        _now = now ?? (() => DateTime.Now);
    }

    /// <summary>Markdown 放哪：设置里填的文件夹，没填就是“文档\写作台”。</summary>
    public string Folder
    {
        get
        {
            var f = LaunchService.Expand(_hub.Config.Settings.Writing.Folder);
            return string.IsNullOrWhiteSpace(f)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "写作台")
                : f;
        }
    }

    // ---------- 读 ----------

    public IReadOnlyList<WritingDoc> List()
    {
        lock (_gate)
        {
            if (!Directory.Exists(_dir)) return [];
            var ids = Directory.EnumerateFiles(_dir, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>().ToList();
            foreach (var gone in _cache.Keys.Except(ids).ToList()) _cache.Remove(gone);
            return ids.Select(Load).OfType<WritingDoc>().OrderByDescending(d => d.Updated).Select(Copy).ToList();
        }
    }

    public WritingDoc? Get(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        lock (_gate) return Load(id) is { } d ? Copy(d) : null;
    }

    private string PathOf(string id) => Path.Combine(_dir, id + ".json");

    private WritingDoc? Load(string id)
    {
        var stamp = Stamp(PathOf(id));
        if (_cache.TryGetValue(id, out var hit) && hit.Stamp == stamp) return hit.Doc;
        if (stamp.Item2 <= 0) { _cache.Remove(id); return null; }
        try
        {
            if (JsonSerializer.Deserialize(File.ReadAllText(PathOf(id)), LauncherJson.Default.WritingDoc) is not { } d) return null;
            d.Id = id;
            d.Questions ??= [];
            d.Comments ??= [];
            d.Versions ??= [];
            d.Breaks ??= [];
            d.Draft ??= "";
            _cache[id] = (d, stamp);
            return d;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return _cache.TryGetValue(id, out var old) ? old.Doc : null; // 另一边正写到一半
        }
    }

    private static (DateTime, long) Stamp(string path)
    {
        try
        {
            var f = new FileInfo(path);
            return f.Exists ? (f.LastWriteTimeUtc, f.Length) : (default, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (default, -1); }
    }

    private static WritingDoc Copy(WritingDoc d) =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(d, LauncherJson.Default.WritingDoc), LauncherJson.Default.WritingDoc)!;

    // ---------- 新建、删除 ----------

    /// <summary>
    /// 新建一篇。已经有正文（比如选中一段送来审稿）就直接进审稿，理解可以稍后补；没有就从对齐理解开始。
    /// addToPlan：建一条任务放进今天的计划，便利贴上能看到。
    /// </summary>
    public WritingDoc Create(string title, string? draft = null, bool addToPlan = false)
    {
        title = string.IsNullOrWhiteSpace(title) ? "未命名文稿" : title.Trim();
        var now = _now();
        var doc = new WritingDoc
        {
            Id = "w" + Guid.NewGuid().ToString("N")[..8], Title = title, Created = now, Updated = now,
            Draft = draft?.Trim() ?? "",
            Stage = string.IsNullOrWhiteSpace(draft) ? WritingStages.Understand : WritingStages.Review,
        };
        if (addToPlan)
        {
            var task = _hub.Tasks.Add(new TaskItem { Title = "写作：" + title, Project = "写作", Status = TaskStatuses.Doing, Notes = "在写作台里写，写完会自动完成。" });
            doc.TaskId = task.Id;
            _hub.Daily.Change(_hub.Daily.Today, false, p => p.Items.Add(new PlanItem { Text = "写作：" + title, TaskId = task.Id }));
        }
        lock (_gate) Save(doc);
        Changed?.Invoke(doc.Id);
        return Copy(doc);
    }

    /// <summary>删掉写作台里的记录。Markdown 文件留着，那是你的文字。</summary>
    public bool Delete(string id)
    {
        lock (_gate)
        {
            if (Load(id) is null) return false;
            try { File.Delete(PathOf(id)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
            _cache.Remove(id);
        }
        Changed?.Invoke(id);
        return true;
    }

    // ---------- 改 ----------

    private WritingDoc Change(string id, Action<WritingDoc> change)
    {
        WritingDoc copy;
        lock (_gate)
        {
            var doc = Load(id) ?? throw new InvalidOperationException("这篇文稿已经不在了");
            change(doc);
            doc.Updated = _now();
            Save(doc);
            copy = Copy(doc);
        }
        Changed?.Invoke(id);
        return copy;
    }

    private void Save(WritingDoc doc)
    {
        Directory.CreateDirectory(_dir);
        ExportMarkdown(doc);
        ConfigService.WriteAtomic(PathOf(doc.Id), JsonSerializer.Serialize(doc, LauncherJson.Relaxed.WritingDoc));
        _cache[doc.Id] = (doc, Stamp(PathOf(doc.Id)));
    }

    public WritingDoc Rename(string id, string title) => Change(id, d =>
    {
        if (string.IsNullOrWhiteSpace(title)) throw new InvalidOperationException("标题不能为空");
        d.Title = title.Trim();
    });

    // ----- 第 1 步：对齐理解 -----

    /// <summary>用户写的问题、验收标准和素材。问题或验收标准改了，之前确认的理解就不算数了，要重新对齐。</summary>
    public WritingDoc SetBrief(string id, string? purpose, string? criteria, string? material) => Change(id, d =>
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        purpose = Clean(purpose);
        criteria = Clean(criteria);
        if (d.UnderstandingConfirmed && (purpose != d.Purpose || criteria != d.Criteria))
        {
            d.UnderstandingConfirmedAt = null;
            if (d.Stage == WritingStages.Draft && d.Draft.Length == 0) d.Stage = WritingStages.Understand;
        }
        d.Purpose = purpose;
        d.Criteria = criteria;
        d.Material = Clean(material);
    });

    /// <summary>AI 交来的复述和追问。新的一轮：之前没回答的问题留着，新问题加在后面。</summary>
    public WritingDoc SubmitUnderstanding(string id, string understanding, IEnumerable<string> questions) => Change(id, d =>
    {
        if (string.IsNullOrWhiteSpace(understanding)) throw new InvalidOperationException("复述是空的");
        d.Understanding = understanding.Trim();
        d.UnderstandRounds++;
        d.UnderstandingConfirmedAt = null; // 新的复述要重新确认
        foreach (var q in questions.Select(q => q.Trim()).Where(q => q.Length > 0).Take(8))
            if (d.Questions.All(x => x.Text != q))
                d.Questions.Add(new WritingQuestion { Id = "q" + Guid.NewGuid().ToString("N")[..6], Text = q, Round = d.UnderstandRounds });
    });

    public WritingDoc Answer(string id, string questionId, string? answer) => Change(id, d =>
    {
        var q = d.Questions.FirstOrDefault(x => x.Id == questionId) ?? throw new InvalidOperationException("没有这个问题");
        q.Answer = string.IsNullOrWhiteSpace(answer) ? null : answer.Trim();
    });

    public WritingDoc DropQuestion(string id, string questionId) => Change(id, d => d.Questions.RemoveAll(x => x.Id == questionId));

    /// <summary>用户确认“它理解对了”。只有界面能调用，接口不能。</summary>
    public WritingDoc ConfirmUnderstanding(string id) => Change(id, d =>
    {
        if (string.IsNullOrWhiteSpace(d.Purpose)) throw new InvalidOperationException("先写清楚这一段要解决的问题");
        if (d.Understanding is null) throw new InvalidOperationException("还没有 AI 的复述，先让它复述一遍");
        d.UnderstandingConfirmedAt = _now();
        if (d.Stage == WritingStages.Understand) d.Stage = WritingStages.Draft;
    });

    // ----- 第 2 步：起稿 -----

    /// <summary>
    /// 换正文。byAi：AI 起稿或按意见修改，先把原来的存一份，可以对比、撤回。
    /// AI 起稿要先确认理解（用户自己写不受这个限制）。
    /// </summary>
    public WritingDoc SetDraft(string id, string text, bool byAi, string? reason = null) => Change(id, d =>
    {
        text = (text ?? "").Trim();
        if (byAi && d.Stage == WritingStages.Understand && !d.UnderstandingConfirmed)
            throw new InvalidOperationException("理解还没有确认，不能起稿");
        if (text == d.Draft) return;
        if (byAi || d.Versions.Count == 0 && d.Draft.Length > 0)
            PushVersion(d, reason ?? (byAi ? "AI 改之前" : "你改之前"));
        d.Draft = text;
        if (d.Stage == WritingStages.Understand && text.Length > 0 && !byAi) d.Stage = WritingStages.Draft;
    });

    private void PushVersion(WritingDoc d, string reason)
    {
        if (d.Draft.Length == 0) return;
        if (d.Versions.Count > 0 && d.Versions[^1].Text == d.Draft) return;
        d.Versions.Add(new DraftVersion { At = _now(), Reason = reason, Text = d.Draft });
        if (d.Versions.Count > MaxVersions) d.Versions.RemoveRange(0, d.Versions.Count - MaxVersions);
    }

    /// <summary>退回上一个版本。没有可退的返回 null。</summary>
    public WritingDoc? UndoDraft(string id)
    {
        if (Get(id) is not { Versions.Count: > 0 }) return null;
        return Change(id, d =>
        {
            var last = d.Versions[^1];
            d.Versions.RemoveAt(d.Versions.Count - 1);
            d.Draft = last.Text;
            // 退回去以后，按意见改过的标记也要去掉（正文已经不是改过的那份了）
            foreach (var c in d.Comments.Where(c => c.Applied && c.Round == d.ReviewRound)) c.Applied = false;
        });
    }

    // ----- 第 3、4 步：审稿、逐条采纳 -----

    /// <summary>开始新一轮审稿。上一轮没定的意见留着。</summary>
    public WritingDoc StartReviewRound(string id) => Change(id, d =>
    {
        if (d.Draft.Length == 0) throw new InvalidOperationException("还没有正文，先起稿");
        d.Stage = WritingStages.Review;
        d.ReviewRound++;
    });

    /// <summary>审稿人交来的意见，等用户逐条决定。接口也能调用（Claude Code 之类当审稿人）。</summary>
    public WritingDoc AddComments(string id, string reviewer, IEnumerable<ReviewComment> comments)
    {
        var list = comments.Where(c => !string.IsNullOrWhiteSpace(c.Problem)).Take(20).ToList();
        if (list.Count == 0) throw new InvalidOperationException($"{reviewer} 没有提出意见");
        return Change(id, d =>
        {
            if (d.Draft.Length == 0) throw new InvalidOperationException("还没有正文，没东西可审");
            if (d.Stage != WritingStages.Review) d.Stage = WritingStages.Review;
            if (d.ReviewRound == 0) d.ReviewRound = 1;
            foreach (var c in list)
            {
                d.Comments.Add(new ReviewComment
                {
                    Id = "c" + Guid.NewGuid().ToString("N")[..6], Round = d.ReviewRound, Reviewer = reviewer.Trim(),
                    Quote = string.IsNullOrWhiteSpace(c.Quote) ? null : c.Quote.Trim(),
                    Problem = c.Problem.Trim(), Suggestion = string.IsNullOrWhiteSpace(c.Suggestion) ? null : c.Suggestion.Trim(),
                    Severity = c.Severity is "high" or "low" ? c.Severity : "medium",
                });
            }
        });
    }

    /// <summary>用户逐条决定采纳不采纳。只有界面能调用。decision 为 null 是改回“还没定”。</summary>
    public WritingDoc Decide(string id, string commentId, string? decision, string? note = null) => Change(id, d =>
    {
        var c = d.Comments.FirstOrDefault(x => x.Id == commentId) ?? throw new InvalidOperationException("没有这条意见");
        if (decision is not (null or ReviewComment.Accept or ReviewComment.Reject)) throw new ArgumentException("decision 只能是 accept 或 reject");
        c.Decision = decision;
        c.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
    });

    /// <summary>采纳了、还没按它改的意见。修改只照这些来。</summary>
    public static IReadOnlyList<ReviewComment> ToApply(WritingDoc d) =>
        d.Comments.Where(c => c.Decision == ReviewComment.Accept && !c.Applied).ToList();

    /// <summary>AI 按采纳的意见改好了：原文存一份，标记这些意见已改。</summary>
    public WritingDoc ApplyRevision(string id, string text, IEnumerable<string> commentIds)
    {
        var ids = commentIds.ToHashSet();
        return Change(id, d =>
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) throw new InvalidOperationException("改好的正文是空的");
            PushVersion(d, $"按 {ids.Count} 条意见改之前");
            d.Draft = text;
            foreach (var c in d.Comments.Where(c => ids.Contains(c.Id))) c.Applied = true;
        });
    }

    /// <summary>写完了。连着的任务一起完成，今天计划里的那条也勾上。</summary>
    public WritingDoc Finish(string id, bool done = true)
    {
        var doc = Change(id, d =>
        {
            if (done && d.Draft.Length == 0) throw new InvalidOperationException("还没有正文");
            d.Stage = done ? WritingStages.Done : (d.Comments.Count > 0 ? WritingStages.Review : WritingStages.Draft);
        });
        if (doc.TaskId is { } taskId && _hub.Tasks.Get(taskId) is { } t && t.IsDone != done)
        {
            _hub.Tasks.Update(taskId, x => x.Status = done ? TaskStatuses.Done : TaskStatuses.Doing);
            var today = _hub.Daily.Today;
            if (_hub.Daily.Get(today).Items.Any(i => i.TaskId == taskId && i.Done != done))
                _hub.Daily.Change(today, false, p => { foreach (var i in p.Items.Where(i => i.TaskId == taskId)) i.Done = done; });
        }
        return doc;
    }

    /// <summary>把这篇放进今天的计划（已经有对应任务就用它）。</summary>
    public WritingDoc AddToToday(string id)
    {
        var doc = Get(id) ?? throw new InvalidOperationException("这篇文稿已经不在了");
        var taskId = doc.TaskId is { } t && _hub.Tasks.Get(t) is { } task && !task.IsDone ? t : null;
        if (taskId is null)
        {
            taskId = _hub.Tasks.Add(new TaskItem { Title = "写作：" + doc.Title, Project = "写作", Status = TaskStatuses.Doing, Notes = "在写作台里写，写完会自动完成。" }).Id;
            doc = Change(id, d => d.TaskId = taskId);
        }
        var today = _hub.Daily.Today;
        if (_hub.Daily.Get(today).Items.All(i => i.TaskId != taskId))
            _hub.Daily.Change(today, false, p => p.Items.Add(new PlanItem { Text = "写作：" + doc.Title, TaskId = taskId }));
        return doc;
    }

    // ----- 停一下 -----

    public WritingDoc AddBreak(string id, string note) => Change(id, d =>
    {
        if (string.IsNullOrWhiteSpace(note)) throw new InvalidOperationException("写一句话再继续");
        d.Breaks.Add(new WritingBreak { At = _now(), Note = note.Trim() });
        if (d.Breaks.Count > 50) d.Breaks.RemoveRange(0, d.Breaks.Count - 50);
    });

    // ---------- Markdown ----------

    /// <summary>文件名里不能有的字符换成空格。</summary>
    public static string SafeName(string title)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(['\\', '/', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var s = new string(title.Select(c => bad.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.');
        if (s.Length > 60) s = s[..60].Trim();
        return s.Length == 0 ? "未命名文稿" : s;
    }

    public static string ToMarkdown(WritingDoc d)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine($"写作台: {d.Id}");
        sb.AppendLine($"阶段: {WritingStages.Name(d.Stage)}");
        sb.AppendLine("---");
        sb.AppendLine();
        sb.Append(d.Draft);
        if (d.Draft.Length > 0) sb.AppendLine();
        return sb.ToString();
    }

    /// <summary>从 Markdown 里取出正文（去掉开头的属性块）。</summary>
    public static string BodyOf(string markdown)
    {
        var t = markdown.ReplaceLineEndings("\n");
        if (t.StartsWith("---\n"))
        {
            var end = t.IndexOf("\n---", 4, StringComparison.Ordinal);
            if (end > 0)
            {
                var after = t.IndexOf('\n', end + 4);
                t = after < 0 ? "" : t[(after + 1)..];
            }
        }
        return t.Trim().ReplaceLineEndings(Environment.NewLine);
    }

    private void ExportMarkdown(WritingDoc d)
    {
        try
        {
            var folder = Folder;
            Directory.CreateDirectory(folder);
            var wanted = d.File;
            if (wanted is null || !string.Equals(Path.GetFileNameWithoutExtension(wanted), SafeName(d.Title), StringComparison.Ordinal) || Path.GetDirectoryName(wanted) != folder)
            {
                // 新文件，或者改了标题、换了文件夹：找一个不和别人重名的文件名
                var name = SafeName(d.Title);
                var path = Path.Combine(folder, name + ".md");
                for (var i = 2; File.Exists(path) && !OwnedBy(path, d.Id); i++) path = Path.Combine(folder, $"{name} ({i}).md");
                // 改标题时把旧文件挪过去，免得留下两份
                if (wanted is not null && File.Exists(wanted) && OwnedBy(wanted, d.Id) && !File.Exists(path))
                    try { File.Move(wanted, path); } catch (IOException) { }
                wanted = path;
            }
            var text = ToMarkdown(d);
            if (File.Exists(wanted) && File.ReadAllText(wanted) == text) { d.File = wanted; return; }
            File.WriteAllText(wanted, text, new UTF8Encoding(false));
            d.File = wanted;
            d.FileWrittenUtc = File.GetLastWriteTimeUtc(wanted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { } // 文件夹写不了不影响写作台本身
    }

    private static bool OwnedBy(string path, string id)
    {
        try
        {
            using var r = new StreamReader(path);
            for (var i = 0; i < 4 && r.ReadLine() is { } line; i++)
                if (line.Trim() == $"写作台: {id}") return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>
    /// 你在 Obsidian 之类的地方改过 Markdown：文件比上次写出时新、正文也不一样，就用文件里的。
    /// 返回 true 表示用了文件里的版本（原来的存成一个版本，可以退回）。
    /// </summary>
    public bool PullFromFile(string id)
    {
        var d = Get(id);
        if (d?.File is not { } path || !File.Exists(path)) return false;
        string body;
        DateTime modified;
        try
        {
            modified = File.GetLastWriteTimeUtc(path);
            if (d.FileWrittenUtc is { } w && modified <= w) return false;
            body = BodyOf(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        if (body == d.Draft.Trim()) return false;
        Change(id, x =>
        {
            PushVersion(x, "用外面改过的文件之前");
            x.Draft = body;
            x.FileWrittenUtc = modified;
        });
        return true;
    }

    // ---------- 谁来写、谁来审 ----------

    /// <summary>写作台能请的 AI：设置里填的接口（自动运行）、命令行 AI（后台只读运行）、网页 AI（复制提示词、粘贴回答）。</summary>
    public sealed record Agent(string Id, string Name, string Kind, Assistant? Assistant, AiProvider? Provider)
    {
        public const string Api = "api", Cli = "cli", Web = "web";
        public bool Automatic => Kind != Web;
    }

    public IReadOnlyList<Agent> Agents()
    {
        var list = new List<Agent>();
        var providers = _hub.Config.AiProviders ?? [];
        if (providers.Count == 0) providers = [new AiProvider()];
        for (var i = 0; i < providers.Count; i++)
        {
            var p = providers[i];
            var name = p.Id switch { "deepseek" => "DeepSeek 接口", "kimi" or "moonshot" => "Kimi 接口", "qwen" => "通义接口", _ => $"{p.Id} 接口" };
            list.Add(new Agent(i == 0 ? "api" : "api:" + p.Id, name, Agent.Api, null, p));
        }
        foreach (var a in _hub.Plans.Assistants)
            list.Add(new Agent(a.Id, a.Name, a.IsCli ? Agent.Cli : Agent.Web, a, null));
        return list;
    }

    public Agent? FindAgent(string? id) => Agents().FirstOrDefault(a => a.Id == id);

    /// <summary>
    /// 请接口或命令行 AI 回答（网页 AI 由界面复制粘贴，不走这里）。
    /// 命令行 AI 用只读方式在文稿文件夹里运行，不会改文件；几个审稿人可以同时跑。
    /// </summary>
    public async Task<string> AskAsync(Agent agent, string prompt, Func<string, string?> loadKey, CancellationToken ct = default)
    {
        switch (agent.Kind)
        {
            case Agent.Api:
                return await ChatClient.AskAsync(agent.Provider!, loadKey(agent.Provider!.SecretRef), prompt, ct).ConfigureAwait(false);
            case Agent.Cli:
            {
                var command = agent.Assistant!.Command ?? throw new InvalidOperationException($"{agent.Name} 没有设置运行命令");
                var folder = Folder;
                try { Directory.CreateDirectory(folder); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { folder = null!; }
                var item = new Item { Id = "write:" + Guid.NewGuid().ToString("N")[..8], Name = $"{agent.Name}：写作台", Type = ItemTypes.Script, Target = command, WorkDir = folder };
                var run = _hub.Scripts.Start(item, prompt, TimeSpan.FromMinutes(15));
                using (ct.Register(() => ScriptRunner.Stop(run))) await run.Completion.ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (run.TimedOut) throw new InvalidOperationException($"{agent.Name} 15 分钟没有做完，已停止");
                if (run.Stopped) throw new OperationCanceledException();
                var answer = run.Answer().Trim();
                if (run.ExitCode != 0 || answer.Length == 0)
                    throw new InvalidOperationException($"{agent.Name} 运行失败（退出码 {run.ExitCode}）{(run.Output().Trim() is { Length: > 0 } o ? "：" + (o.Length > 200 ? o[^200..] : o) : "")}");
                return answer;
            }
            default:
                throw new InvalidOperationException($"{agent.Name} 是网页 AI，要复制提示词过去、再把回答粘贴回来");
        }
    }

    // ---------- 风格卡 ----------

    private (StyleCard Card, (DateTime, long) Stamp)? _style;

    public StyleCard Style()
    {
        lock (_gate) return CopyStyle(LoadStyle());
    }

    private StyleCard LoadStyle()
    {
        var stamp = Stamp(_stylePath);
        if (_style is { } hit && hit.Stamp == stamp) return hit.Card;
        StyleCard card;
        try
        {
            card = stamp.Item2 > 0 && JsonSerializer.Deserialize(File.ReadAllText(_stylePath), LauncherJson.Default.StyleCard) is { } c ? c : new StyleCard();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { card = _style?.Card ?? new StyleCard(); }
        card.Rules ??= [];
        _style = (card, stamp);
        return card;
    }

    private static StyleCard CopyStyle(StyleCard c) => new() { Rules = c.Rules.Select(r => new StyleRule { Id = r.Id, Text = r.Text, Source = r.Source, Created = r.Created, Confirmed = r.Confirmed }).ToList() };

    private StyleCard ChangeStyle(Action<StyleCard> change)
    {
        StyleCard copy;
        lock (_gate)
        {
            var card = LoadStyle();
            change(card);
            card.Rules.RemoveAll(r => string.IsNullOrWhiteSpace(r.Text));
            Directory.CreateDirectory(Path.GetDirectoryName(_stylePath)!);
            ConfigService.WriteAtomic(_stylePath, JsonSerializer.Serialize(card, LauncherJson.Relaxed.StyleCard));
            _style = (card, Stamp(_stylePath));
            copy = CopyStyle(card);
        }
        Changed?.Invoke("style");
        return copy;
    }

    /// <summary>加几条写法。和已有的一字不差的不重复加。只有界面能调用。</summary>
    public StyleCard AddRules(IEnumerable<string> texts, string source = "mine") => ChangeStyle(c =>
    {
        foreach (var t in texts.Select(t => t.Trim()).Where(t => t.Length > 0))
            if (c.Rules.All(r => r.Text != t))
                c.Rules.Add(new StyleRule { Id = "s" + Guid.NewGuid().ToString("N")[..6], Text = t, Source = source, Created = _now(), Confirmed = _now() });
    });

    public StyleCard EditRule(string ruleId, string text) => ChangeStyle(c =>
    {
        var r = c.Rules.FirstOrDefault(x => x.Id == ruleId) ?? throw new InvalidOperationException("没有这条写法");
        r.Text = text.Trim();
        r.Confirmed = _now();
    });

    public StyleCard RemoveRule(string ruleId) => ChangeStyle(c => c.Rules.RemoveAll(r => r.Id == ruleId));

    /// <summary>复盘时说“还要”：重新记一次确认时间。</summary>
    public StyleCard KeepRule(string ruleId) => ChangeStyle(c =>
    {
        if (c.Rules.FirstOrDefault(x => x.Id == ruleId) is { } r) r.Confirmed = _now();
    });

    /// <summary>很久（30 天）没确认过的写法，复盘时列出来让用户决定删不删。</summary>
    public IReadOnlyList<StyleRule> StaleRules() => Style().Rules.Where(r => _now() - r.Confirmed > TimeSpan.FromDays(StaleDays)).ToList();
}
