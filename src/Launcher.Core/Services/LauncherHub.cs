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

    public LaunchResult Launch(Item item, bool admin = false) => Launcher.Launch(item, admin);

    public void Notify(string title, string text) => NotifyRequested?.Invoke(title, text);
}
