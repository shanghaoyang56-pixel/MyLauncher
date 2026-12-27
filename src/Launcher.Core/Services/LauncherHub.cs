using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>
/// 启动器的全部能力都在这里，界面和本机接口共用一份：配置、任务、启动、脚本。
/// 不依赖 WPF。事件可能在后台线程触发，界面要自己切回界面线程。
/// </summary>
public sealed class LauncherHub
{
    private readonly object _configGate = new();
    private volatile LauncherConfig _config = new();

    public ConfigService ConfigFile { get; }
    public TaskStore Tasks { get; }
    public ScriptRunner Scripts { get; }
    public WidgetStore Widgets { get; }
    public LaunchService Launcher { get; }
    public PlanService Plans { get; }
    public UsageStore Usage { get; }
    /// <summary>每日计划，桌面便利贴上显示的内容。</summary>
    public DailyPlans Daily { get; }
    /// <summary>写作台：和 AI 一起写，每一步由用户点头。</summary>
    public WritingDesk Writing { get; }

    public LauncherConfig Config => _config;

    public event Action? ConfigChanged;

    /// <summary>接口请求弹一条系统通知（标题，内容）。</summary>
    public event Action<string, string>? NotifyRequested;

    public LauncherHub(ConfigService configFile, LaunchService? launcher = null, Func<DateTime>? now = null)
    {
        ConfigFile = configFile;
        Directory.CreateDirectory(configFile.DataDirectory);
        Tasks = new TaskStore(configFile.DataDirectory, now);
        Widgets = new WidgetStore(configFile.DataDirectory);
        Scripts = new ScriptRunner();
        Launcher = launcher ?? new LaunchService();
        Plans = new PlanService(this);
        Usage = new UsageStore(configFile.DataDirectory, now);
        Daily = new DailyPlans(configFile.DataDirectory, now);
        Writing = new WritingDesk(this, configFile.DataDirectory, now);
    }

    // ---------- 每日计划 ----------

    /// <summary>勾掉或取消每日计划里的一条；连着任务的，任务也一起完成或改回待办。</summary>
    public DayPlan SetPlanDone(DateOnly date, string id, bool done, bool byAi)
    {
        string? taskId = null;
        var plan = Daily.Change(date, byAi, p =>
        {
            var item = p.Items.FirstOrDefault(i => i.Id == id) ?? throw new ArgumentException($"计划里没有这一条：{id}");
            item.Done = done;
            taskId = item.TaskId;
        });
        if (taskId is not null && Tasks.Get(taskId) is { } t && t.IsDone != done)
            Tasks.Update(taskId, x => x.Status = done ? TaskStatuses.Done : TaskStatuses.Todo);
        return plan;
    }

    // ---------- 配置 ----------

    /// <summary>重新读 config.json。写错时抛 ConfigException，当前配置保持不变。</summary>
    public ConfigLoadResult Reload()
    {
        ConfigLoadResult result;
        lock (_configGate) { result = ConfigFile.Load(); _config = result.Config; }
        ConfigChanged?.Invoke();
        return result;
    }

    public void UseFallback(LauncherConfig config)
    {
        _config = config;
        ConfigChanged?.Invoke();
    }

    /// <summary>以磁盘上的配置为准做修改再写回，写之前留一份 config.bak.json。</summary>
    public void UpdateConfig(Action<LauncherConfig> change)
    {
        lock (_configGate)
        {
            var fresh = ConfigFile.Load().Config;
            change(fresh);
            try { File.Copy(ConfigFile.ConfigPath, Path.Combine(ConfigFile.DataDirectory, "config.bak.json"), overwrite: true); }
            catch (IOException) { }
            ConfigFile.Save(fresh);
            _config = ConfigFile.Load().Config;
        }
        ConfigChanged?.Invoke();
    }

    // ---------- 条目 ----------

    /// <summary>开始菜单里的程序不在配置里，id 用这个前缀加快捷方式路径。</summary>
    public const string StartMenuPrefix = "sm:";

    public static Item StartMenuItem(StartMenuEntry e) => new() { Id = StartMenuPrefix + e.Path, Name = e.Name, Type = ItemTypes.App, Target = e.Path };

    public Item? FindItem(string? id) =>
        id is null ? null : _config.Items.FirstOrDefault(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>补全用户随手填的目标：去引号，github.com 补上 https://。</summary>
    public static string NormalizeTarget(string target)
    {
        var t = target.Trim().Trim('"');
        if (!t.Contains("://") && !Path.IsPathRooted(t) && !t.StartsWith('%') && !t.Contains('\\') && !t.Contains(' ') &&
            Path.GetExtension(t).ToLowerInvariant() is not (".exe" or ".lnk" or ".bat" or ".cmd" or ".ps1" or ".py") &&
            SearchUrlBuilder.Build(t, null) is { } url && !url.StartsWith("https://www.bing.com/search"))
            return url;
        return t;
    }

    public Item AddItem(string target, string? name, string? group, string? type = null, Action<Item>? extra = null)
    {
        if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException("请填写网址、路径或命令");
        target = type == ItemTypes.Script ? target.Trim() : NormalizeTarget(target);
        Item? item = null;
        UpdateConfig(c =>
        {
            item = ItemFactory.Create(c, target, name, group, type);
            extra?.Invoke(item);
            c.Items.Add(item);
        });
        return item!;
    }

    public void DeleteItem(string id) => UpdateConfig(c =>
    {
        c.Items.RemoveAll(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        foreach (var g in c.Groups) g.PinnedItems?.RemoveAll(p => p.Equals(id, StringComparison.OrdinalIgnoreCase));
    });

    /// <summary>打开条目，成功就记一次使用。只记配置里的条目和开始菜单里的程序，临时拼出来的（网页搜索这种）不记。</summary>
    public LaunchResult Launch(Item item, bool admin = false)
    {
        var r = Launcher.Launch(item, admin);
        if (r.Ok && (item.Id.StartsWith(StartMenuPrefix, StringComparison.Ordinal) || FindItem(item.Id) is not null)) Usage.Record(item.Id);
        return r;
    }

    public sealed record WorkspaceResult(int Opened, IReadOnlyList<string> Failed, IReadOnlyList<ScriptRun> Runs);

    /// <summary>工作区里实际会打开的条目：按顺序，去掉找不到的、重复的和嵌套的工作区。</summary>
    public IReadOnlyList<Item> MembersOf(Item workspace)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return (workspace.Members ?? []).Select(FindItem).OfType<Item>()
            .Where(i => i.Type != ItemTypes.Workspace && seen.Add(i.Id)).ToList();
    }

    /// <summary>
    /// 打开工作区里的每一个条目。脚本照常在后台运行；从本机接口打开时，只运行勾了“允许 AI 运行”的脚本。
    /// 一个打不开不影响其他的，最后告诉你哪些没打开。
    /// </summary>
    public WorkspaceResult LaunchWorkspace(Item workspace, bool fromApi = false)
    {
        var failed = new List<string>();
        var runs = new List<ScriptRun>();
        var opened = 0;
        foreach (var m in MembersOf(workspace))
        {
            if (m.Type == ItemTypes.Script)
            {
                if (fromApi && !m.AllowApi) { failed.Add(m.Name + "（脚本没允许 AI 运行）"); continue; }
                runs.Add(Scripts.Start(m));
                opened++;
                continue;
            }
            if (m.Type == ItemTypes.AiPrompt) continue;
            var r = Launcher.Launch(m);
            if (r.Ok) opened++; else failed.Add(m.Name);
        }
        if (opened > 0) Usage.Record(workspace.Id);
        return new WorkspaceResult(opened, failed, runs);
    }

    /// <summary>
    /// 搜索条目：名字（含拼音、首字母）、id、网址的域名，再按用过的次数加分。
    /// 界面和本机接口用同一套排序。extra 是配置以外的条目（开始菜单里的程序）。
    /// </summary>
    public IReadOnlyList<Item> Search(string query, int limit, IEnumerable<Item>? extra = null)
    {
        var q = query.Trim();
        if (q.Length == 0) return [];
        var items = extra is null ? _config.Items : _config.Items.Concat(extra);
        return items.Select(i => (i, s: ScoreItem(i, q)))
            .Where(x => x.s > 0)
            .Select(x => (x.i, s: x.s + Usage.Boost(x.i.Id)))
            .OrderByDescending(x => x.s).ThenBy(x => x.i.Name.Length)
            .Take(limit).Select(x => x.i).ToList();
    }

    public static int ScoreItem(Item item, string q)
    {
        const StringComparison ic = StringComparison.OrdinalIgnoreCase;
        var score = SearchMatcher.Score(item.Name, q);
        if (item.Id.StartsWith(q, ic)) score = Math.Max(score, 70);
        else if (item.Id.Contains(q, ic)) score = Math.Max(score, 40);
        if (Uri.TryCreate(item.Target, UriKind.Absolute, out var u) && u.Scheme.StartsWith("http") && u.Host.Contains(q, ic))
            score = Math.Max(score, 40);
        return score;
    }

    public void Notify(string title, string text) => NotifyRequested?.Invoke(title, text);
}
