using System.Text.Json;
using System.Text.Json.Nodes;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>任务的增删改查，存在 tasks.json。界面线程和接口线程都会用，内部加锁，返回的都是副本。</summary>
public sealed class TaskStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly Func<DateTime> _now;
    private List<TaskItem> _tasks;
    private (DateTime, long) _stamp;

    public string FilePath => _path;

    /// <summary>有任何改动时触发，可能在后台线程。</summary>
    public event Action? Changed;

    public TaskStore(string dataDirectory, Func<DateTime>? now = null)
    {
        _path = Path.Combine(dataDirectory, "tasks.json");
        _now = now ?? (() => DateTime.Now);
        _tasks = Load(dataDirectory);
        _stamp = Stamp();
    }

    // ---------- 和别的进程同步 ----------
    // 界面和托盘是两个进程，各有一份任务在内存里。每次读写前看一眼 tasks.json 有没有被另一边改过，
    // 改过就先重新读进来，免得用旧的那份把对方的改动覆盖掉。

    private (DateTime, long) Stamp()
    {
        try
        {
            var f = new FileInfo(_path);
            return f.Exists ? (f.LastWriteTimeUtc, f.Length) : (default, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return _stamp; }
    }

    /// <summary>在锁里调用。文件被别人改过就重新读，返回是否读了。</summary>
    private bool SyncLocked()
    {
        var now = Stamp();
        if (now == _stamp) return false;
        _stamp = now;
        if (now.Item2 == 0) return false;
        try
        {
            var tasks = JsonSerializer.Deserialize(File.ReadAllText(_path), LauncherJson.Default.TaskFile)?.Tasks;
            if (tasks is null) return false;
            tasks.RemoveAll(t => t is null || string.IsNullOrEmpty(t.Id));
            foreach (var t in tasks) { t.Tags ??= []; t.Steps ??= []; }
            _tasks = tasks;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return false; } // 对方正写到一半，下次再读
    }

    /// <summary>另一个进程改过任务就重新读，并通知界面。</summary>
    public bool Refresh()
    {
        bool changed;
        lock (_gate) changed = SyncLocked();
        if (changed) Changed?.Invoke();
        return changed;
    }

    public DateTime Now => _now();

    private List<TaskItem> Load(string dir)
    {
        if (File.Exists(_path))
        {
            try
            {
                var tasks = JsonSerializer.Deserialize(File.ReadAllText(_path), LauncherJson.Default.TaskFile)?.Tasks ?? [];
                tasks.RemoveAll(t => t is null || string.IsNullOrEmpty(t.Id) || t.Deleted < _now().AddDays(-30));
                foreach (var t in tasks) { t.Tags ??= []; t.Steps ??= []; }
                return tasks;
            }
            catch (JsonException)
            {
                // 文件坏了：留一份原样备份，不覆盖掉用户的数据
                File.Copy(_path, _path + "." + _now().ToString("yyyyMMddHHmmss") + ".bad", overwrite: true);
                return [];
            }
        }

        // 第一次用：把旧版小组件里的待办搬过来
        var list = new List<TaskItem>();
        try
        {
            var old = Path.Combine(dir, "widgets.json");
            if (File.Exists(old) && JsonNode.Parse(File.ReadAllText(old))?["todos"] is JsonArray todos)
                foreach (var n in todos.OfType<JsonObject>())
                {
                    var text = n["text"]?.ToString();
                    if (string.IsNullOrWhiteSpace(text) || n["id"]?.ToString() is "t1" or "t2") continue; // t1、t2 是旧版自带的示例
                    var done = n["done"]?.ToString() == "true";
                    list.Add(new TaskItem
                    {
                        Id = NewId(list), Title = text, Created = _now(),
                        Status = done ? TaskStatuses.Done : TaskStatuses.Todo, Completed = done ? _now() : null,
                    });
                }
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { }
        return list;
    }

    // ---------- 查询 ----------

    public IReadOnlyList<TaskItem> All()
    {
        lock (_gate) { SyncLocked(); return _tasks.Where(t => t.Deleted is null).Select(Clone).ToList(); }
    }

    public TaskItem? Get(string? id)
    {
        lock (_gate) { SyncLocked(); return Find(id) is { } t ? Clone(t) : null; }
    }

    /// <summary>view：today（含逾期和进行中）/ waiting（等用户决定）/ upcoming / open / done / all / deleted</summary>
    public IReadOnlyList<TaskItem> Query(string? view = "open", string? project = null, string? text = null)
    {
        var now = _now();
        var today = DateOnly.FromDateTime(now);
        lock (_gate)
        {
            SyncLocked();
            IEnumerable<TaskItem> q = _tasks.Where(t => t.Deleted is not null == (view == "deleted"));
            q = view switch
            {
                "today" => q.Where(t => !t.IsDone && (t.Due <= today || t.Status == TaskStatuses.Doing)),
                "upcoming" => q.Where(t => !t.IsDone && t.Due > today),
                "done" => q.Where(t => t.IsDone),
                "waiting" => q.Where(Plans.NeedsUser),
                "all" or "deleted" => q,
                _ => q.Where(t => !t.IsDone),
            };
            if (!string.IsNullOrWhiteSpace(project))
                q = q.Where(t => string.Equals(t.Project, project.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(text))
                q = q.Where(t => (t.Title + "\n" + t.Notes + "\n" + t.Project + "\n" + string.Join(' ', t.Tags))
                    .Contains(text.Trim(), StringComparison.OrdinalIgnoreCase));
            q = view == "done"
                ? q.OrderByDescending(t => t.Completed)
                : q.OrderBy(t => t.IsDone).ThenBy(t => t.Due ?? DateOnly.MaxValue).ThenBy(t => t.Time ?? TimeOnly.MaxValue)
                   .ThenByDescending(t => t.Priority).ThenBy(t => t.Created);
            return q.Select(Clone).ToList();
        }
    }

    public IReadOnlyList<string> Projects()
    {
        lock (_gate)
            return _tasks.Where(t => t.Deleted is null && !t.IsDone && !string.IsNullOrEmpty(t.Project))
                .GroupBy(t => t.Project!, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
    }

    public int CompletedSince(DateTime since)
    {
        lock (_gate) { SyncLocked(); return _tasks.Count(t => t.Deleted is null && t.IsDone && t.Completed >= since); }
    }

    // ---------- 修改 ----------

    public TaskItem Add(TaskItem draft)
    {
        if (string.IsNullOrWhiteSpace(draft.Title)) throw new ArgumentException("任务标题不能为空");
        var t = Clone(draft);
        lock (_gate)
        {
            SyncLocked();
            t.Id = NewId(_tasks);
            t.Created = _now();
            t.Deleted = null;
            t.Completed = t.IsDone ? _now() : null;
            Clean(t);
            _tasks.Add(t);
            Save();
        }
        Changed?.Invoke();
        return Clone(t);
    }

    /// <summary>改一条任务。改成完成且有重复规则时，自动生成下一条。</summary>
    public TaskItem? Update(string? id, Action<TaskItem> change)
    {
        TaskItem copy;
        lock (_gate)
        {
            SyncLocked();
            var i = _tasks.FindIndex(t => t.Id == id && t.Deleted is null);
            if (i < 0) return null;
            var before = _tasks[i];
            copy = Clone(before);
            change(copy);
            if (string.IsNullOrWhiteSpace(copy.Title)) throw new ArgumentException("任务标题不能为空");
            copy.Id = before.Id;
            Clean(copy);
            if (copy.IsDone && !before.IsDone)
            {
                copy.Completed = _now();
                if (copy.Repeat is { } repeat)
                {
                    var next = Clone(copy);
                    var today = DateOnly.FromDateTime(_now());
                    next.Id = NewId(_tasks);
                    next.Status = TaskStatuses.Todo;
                    next.Completed = next.Reminded = null;
                    next.Created = _now();
                    next.Due = TaskRepeats.Next(repeat, copy.Due ?? today, today);
                    foreach (var s in next.Steps) { s.Done = false; s.Result = s.Feedback = null; }
                    _tasks.Add(next);
                    copy.Repeat = null; // 重复规则交给下一条，取消完成时不会重复生成
                }
            }
            else if (!copy.IsDone) copy.Completed = null;
            _tasks[i] = copy;
            Save();
        }
        Changed?.Invoke();
        return Clone(copy);
    }

    public bool Delete(string? id) => SetDeleted(id, true);
    public bool Restore(string? id) => SetDeleted(id, false);

    private bool SetDeleted(string? id, bool deleted)
    {
        lock (_gate)
        {
            SyncLocked();
            var t = _tasks.Find(x => x.Id == id && x.Deleted is null == deleted);
            if (t is null) return false;
            t.Deleted = deleted ? _now() : null;
            Save();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>取出到点该提醒的任务，并记下已经提醒过。电脑关着错过半天以上的不再补。</summary>
    public IReadOnlyList<TaskItem> TakeReminders()
    {
        var now = _now();
        lock (_gate)
        {
            SyncLocked();
            var due = _tasks.Where(t => t.Deleted is null && !t.IsDone && t.DueAt is { } at && at <= now &&
                                        at > now.AddHours(-12) && t.Reminded != at).ToList();
            if (due.Count == 0) return [];
            foreach (var t in due) t.Reminded = t.DueAt;
            Save();
            return due.Select(Clone).ToList();
        }
    }

    /// <summary>
    /// 下一次该检查提醒的时间：最早一条还没提醒过、没做完的任务的时间。
    /// 已经到点但还没取走的返回现在；没有要提醒的返回 null。
    /// </summary>
    public DateTime? NextReminderAt()
    {
        var now = _now();
        lock (_gate)
        {
            SyncLocked();
            DateTime? next = null;
            foreach (var t in _tasks)
            {
                if (t.Deleted is not null || t.IsDone || t.DueAt is not { } at || t.Reminded == at || at <= now.AddHours(-12)) continue;
                var when = at <= now ? now : at;
                if (next is null || when < next) next = when;
            }
            return next;
        }
    }

    // ---------- 内部 ----------

    private TaskItem? Find(string? id) => _tasks.Find(t => t.Id == id && t.Deleted is null);

    private static void Clean(TaskItem t)
    {
        static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        t.Title = t.Title.Trim();
        t.Notes = Trim(t.Notes);
        t.Project = Trim(t.Project)?.TrimStart('#');
        t.Priority = Math.Clamp(t.Priority, 0, 3);
        if (!TaskStatuses.IsKnown(t.Status)) t.Status = TaskStatuses.Todo;
        if (!TaskRepeats.IsKnown(t.Repeat)) t.Repeat = null;
        if (t.Due is null) t.Time = null;
        t.Tags = t.Tags.Select(x => x.Trim().TrimStart('@')).Where(x => x.Length > 0).Distinct().ToList();
        t.Steps = t.Steps.Where(s => !string.IsNullOrWhiteSpace(s.Text)).ToList();
        t.Rules = Trim(t.Rules);
        t.Folder = Trim(t.Folder)?.Trim('"');
        if (t.Plan is not (Plans.Draft or Plans.Active)) t.Plan = null;
        if (t.Plan != Plans.Draft || t.Questions is { Count: 0 }) t.Questions = null;
        foreach (var s in t.Steps)
        {
            s.Text = s.Text.Trim();
            s.Ask = Trim(s.Ask); s.By = Trim(s.By); s.Result = Trim(s.Result); s.Feedback = Trim(s.Feedback);
            if (string.IsNullOrEmpty(s.Id) || t.Steps.Any(o => !ReferenceEquals(o, s) && o.Id == s.Id)) s.Id = "s" + Guid.NewGuid().ToString("N")[..6];
        }
    }

    private void Save()
    {
        ConfigService.WriteAtomic(_path, JsonSerializer.Serialize(new TaskFile { Tasks = _tasks }, Relaxed.TaskFile));
        _stamp = Stamp();
    }

    /// <summary>中文不转成 \uXXXX，方便直接打开看。</summary>
    private static readonly LauncherJson Relaxed = new(new JsonSerializerOptions(LauncherJson.Default.Options)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    private static TaskItem Clone(TaskItem t) => new()
    {
        Id = t.Id, Title = t.Title, Notes = t.Notes, Status = t.Status, Priority = t.Priority, Project = t.Project,
        Tags = [.. t.Tags], Due = t.Due, Time = t.Time, Repeat = t.Repeat,
        Steps = t.Steps.Select(s => s.Copy()).ToList(),
        Plan = t.Plan, Rules = t.Rules, Folder = t.Folder, Questions = t.Questions?.ToList(),
        Created = t.Created, Completed = t.Completed, Deleted = t.Deleted, Reminded = t.Reminded, Source = t.Source,
    };

    private static string NewId(List<TaskItem> existing)
    {
        string id;
        do id = "k" + Guid.NewGuid().ToString("N")[..7]; while (existing.Exists(t => t.Id == id));
        return id;
    }
}
