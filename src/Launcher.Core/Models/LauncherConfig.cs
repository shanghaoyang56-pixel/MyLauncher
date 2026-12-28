using System.Text.Json;
using System.Text.Json.Serialization;

namespace Launcher.Core.Models;

/// <summary>config.json 的根对象。字段名和设计文档里的格式一致。</summary>
public sealed class LauncherConfig
{
    public int Version { get; set; } = 1;
    public LauncherSettings Settings { get; set; } = new();

    /// <summary>起草计划用的 AI，只用第一项。</summary>
    public List<AiProvider> AiProviders { get; set; } = [];

    /// <summary>自己加的 AI；内置的见 <see cref="Assistant.BuiltIn"/>。</summary>
    public List<Assistant>? Assistants { get; set; }

    public List<Group> Groups { get; set; } = [];
    public List<Item> Items { get; set; } = [];

    /// <summary>不认识的字段原样保留，以后写回配置时不会丢。</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class LauncherSettings
{
    public string Theme { get; set; } = "system";
    /// <summary>旧版全屏界面用的列数，小窗版按窗口宽度自动排，已不再使用。</summary>
    public int Columns { get; set; } = 8;
    public int IconSize { get; set; } = 48;
    public bool HideOnBlur { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;

    /// <summary>壁纸：%APPDATA%\MyLauncher 下的相对路径（如 wallpapers/a.jpg）、本机绝对路径或 https 网址；空则用内置渐变。</summary>
    public string? Wallpaper { get; set; }

    /// <summary>壁纸上盖一层暗色，0 到 0.8，越大越暗，图标文字越清楚。</summary>
    public double WallpaperDim { get; set; } = 0.25;

    /// <summary>没选图片时的内置背景：paper（纸色，仿 Claude）/ auto（远山，跟随时间）/ dawn / day / dusk / night。</summary>
    public string Scene { get; set; } = "paper";

    /// <summary>分区栏：auto（鼠标移到左边才显示）/ always</summary>
    public string Sidebar { get; set; } = "auto";

    /// <summary>
    /// 窗口拖到的位置，0 到 1，表示在屏幕空余空间里的比例（0.5 是正中）。空表示默认位置。
    /// 用比例而不是像素，换显示器或改分辨率后也不会跑到屏幕外面。
    /// </summary>
    public double? WindowX { get; set; }
    public double? WindowY { get; set; }

    /// <summary>首页网格里的小组件。</summary>
    public bool ShowAnniversary { get; set; } = true;
    public bool ShowTodo { get; set; } = true;
    public bool ShowCountdown { get; set; } = true;

    /// <summary>界面单独一个进程：托盘里只留热键、剪贴板、提醒和接口，窗口收起后界面进程退出。退出重开后生效。</summary>
    public bool SeparateUiProcess { get; set; } = true;

    /// <summary>窗口收起后界面保留多少秒再退出（一个进程时是再释放内存）。越长再呼出越快，越短越省内存。1 到 3600。</summary>
    public int UiKeepAliveSeconds { get; set; } = 20;

    /// <summary>“和 AI 一起做”（把任务拆成计划，每一步交给你、网页 AI 或命令行 AI）。默认打开，设置里可以收起。</summary>
    public bool AiPlans { get; set; } = true;

    /// <summary>顶部问候里的称呼，空就只写“晚上好”。</summary>
    public string? Nickname { get; set; }

    /// <summary>首页在摆好的图标后面，补上打开过好几次但没摆上来的条目。</summary>
    public bool ShowFrequent { get; set; } = true;

    /// <summary>搜索时也找开始菜单里的程序（不用手动添加）。</summary>
    public bool IndexStartMenu { get; set; } = true;

    /// <summary>工作台小窗的宽和高（与 DPI 无关的像素，150% 缩放下实际占 1.5 倍屏幕像素）。</summary>
    public int WindowWidth { get; set; } = 960;
    public int WindowHeight { get; set; } = 600;

    public HotkeySettings Hotkeys { get; set; } = new();
    public ApiSettings Api { get; set; } = new();
    /// <summary>桌面上的每日计划便利贴。</summary>
    public StickySettings Sticky { get; set; } = new();
    public BallSettings Ball { get; set; } = new();
    public WritingSettings Writing { get; set; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class HotkeySettings
{
    public string TogglePanel { get; set; } = "Alt+Q";
    public string QuickAsk { get; set; } = "Alt+W";

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>桌面便利贴：显示不显示、在不在最前、折没折起来、放在哪、多大。位置大小是拖完自动存的。</summary>
public sealed class StickySettings
{
    public bool Show { get; set; } = true;
    public bool Topmost { get; set; }
    public bool Collapsed { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }
    public double Width { get; set; } = 300;
    public double Height { get; set; } = 400;
    /// <summary>缩成了悬浮球：便利贴不显示，悬浮球显示，点球再展开。</summary>
    public bool InBall { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>桌面悬浮球：便利贴、写作台、工作台一键缩成屏幕边上的小球，点一下再展开。</summary>
public sealed class BallSettings
{
    /// <summary>什么都没缩起来时也一直显示，当成一个随手点的入口。</summary>
    public bool AlwaysShow { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>写作台：文稿放哪、多久提醒停一下、谁来执笔。</summary>
public sealed class WritingSettings
{
    /// <summary>Markdown 文稿放在哪个文件夹，可以是 Obsidian 库里的一个文件夹。空的是“文档\写作台”。</summary>
    public string? Folder { get; set; }
    /// <summary>连续写多少分钟提醒停一下，0 是不提醒。</summary>
    public int BreakMinutes { get; set; } = 45;
    /// <summary>复述、起稿、修改用哪个 AI：api（设置里填的接口）或者某个 AI 的 id。</summary>
    public string Writer { get; set; } = "api";
    /// <summary>上次请了哪些审稿人。</summary>
    public List<string> Reviewers { get; set; } = ["api"];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class ApiSettings
{
    public bool Enabled { get; set; } = true;
    public int Port { get; set; } = 51888;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class Group
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Fluent 图标名（如 Home24），第二步接 WPF-UI 后才显示。</summary>
    public string? Icon { get; set; }

    /// <summary>钉在这个分区最前面的条目 id（首页常用用它）。</summary>
    public List<string>? PinnedItems { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class Item
{
    public string Id { get; set; } = "";
    public string Group { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>app / folder / file / url / script / ai-web / ai-prompt / workspace，见 <see cref="ItemTypes"/>。</summary>
    public string Type { get; set; } = "";

    public string? Target { get; set; }
    public string? Args { get; set; }
    public bool RunAsAdmin { get; set; }

    /// <summary>script 条目的工作目录，空则用脚本所在文件夹。</summary>
    public string? WorkDir { get; set; }

    /// <summary>script 条目是否允许 AI 通过接口运行，默认不允许。</summary>
    public bool AllowApi { get; set; }
    public string? Hotkey { get; set; }
    public string? Icon { get; set; }

    /// <summary>workspace 条目一次打开的条目 id，按顺序打开。</summary>
    public List<string>? Members { get; set; }

    // ai-prompt 用的字段：交给哪个 AI 网站、提示词
    public string? Provider { get; set; }
    public string? Prompt { get; set; }

    /// <summary>ai-web 小窗尺寸等，第四步实现。</summary>
    public JsonElement? Window { get; set; }

    /// <summary>"api" 表示经本机接口新增，第三步实现。</summary>
    public string? Source { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public static class ItemTypes
{
    public const string App = "app";
    public const string Folder = "folder";
    public const string File = "file";
    public const string Url = "url";
    /// <summary>在后台运行并收集输出的脚本或命令。</summary>
    public const string Script = "script";
    public const string AiWeb = "ai-web";
    public const string AiPrompt = "ai-prompt";
    /// <summary>工作区：一次打开一组条目。</summary>
    public const string Workspace = "workspace";
}
