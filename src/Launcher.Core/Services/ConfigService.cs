using System.Text.Encodings.Web;
using System.Text.Json;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

public sealed class ConfigException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>一次读取的结果：配置本身，加上不致命的问题（重复 id、分区不存在等）。</summary>
public sealed record ConfigLoadResult(LauncherConfig Config, IReadOnlyList<string> Warnings, bool CreatedDefault);

/// <summary>
/// 读写 %APPDATA%\MyLauncher\config.json。
/// 第一版只读；写入只发生在第一次运行时生成默认配置（先写临时文件再替换）。
/// </summary>
public sealed class ConfigService
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        TypeInfoResolver = LauncherJson.Default,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 中文不转成 \uXXXX
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public string DataDirectory { get; }
    public string ConfigPath => Path.Combine(DataDirectory, "config.json");

    public ConfigService(string? dataDirectory = null)
    {
        DataDirectory = dataDirectory ?? DefaultDataDirectory;
    }

    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyLauncher");

    /// <summary>读取配置；文件不存在时先写出默认配置。JSON 写错时抛 <see cref="ConfigException"/>。</summary>
    public ConfigLoadResult Load()
    {
        var created = false;
        if (!File.Exists(ConfigPath))
        {
            Directory.CreateDirectory(DataDirectory);
            WriteAtomic(ConfigPath, DefaultConfig.Json);
            created = true;
        }

        string json;
        try
        {
            json = ReadAllTextShared(ConfigPath);
        }
        catch (IOException ex)
        {
            throw new ConfigException($"读不了配置文件：{ex.Message}", ex);
        }

        var result = Parse(json);

        // 旧版本的配置升级一次（图标大小、默认背景），见 Migrate
        if (Migrate(result.Config))
        {
            try { Save(result.Config); } catch (IOException) { /* 写不进去就下次再升级 */ }
        }
        return result with { CreatedDefault = created };
    }

    public const int CurrentVersion = 5;

    public const int MinWindowWidth = 720, MaxWindowWidth = 2400, MinWindowHeight = 460, MaxWindowHeight = 1600;

    /// <summary>旧版本配置升级到当前版本，返回是否有改动。</summary>
    public static bool Migrate(LauncherConfig config)
    {
        if (config.Version >= CurrentVersion) return false;
        // 第一版默认 48px、全屏版默认 64px，小窗版按 56px 设计；用户自己改过的大小不动
        if (config.Version < 3 && config.Settings.IconSize is 48 or 64)
            config.Settings.IconSize = 56;
        // 第四版界面改成仿 Claude 的纸色风格：原来用默认远山、没选自己图片的，换成纸色；选了图片或固定了时段的不动
        if (config.Version < 4 && config.Settings.Scene == "auto" && string.IsNullOrWhiteSpace(config.Settings.Wallpaper))
            config.Settings.Scene = "paper";
        // 第五版精简成核心：搜索框去掉网页搜索和剪贴板历史，“和 AI 一起做”默认打开，工作区排到最前
        if (config.Version < 5)
        {
            config.Settings.AiPlans = true;
            foreach (var old in new[] { "clipboardHistory", "keepClipboardHistory", "searchEngine" }) config.Settings.Extra?.Remove(old);
            WorkspacesFirst(config);
        }
        config.Version = CurrentVersion;
        return true;
    }

    /// <summary>工作区是快捷工作入口：在条目列表和每个分区钉住的顺序里都挪到最前，原来的先后不变。</summary>
    public static void WorkspacesFirst(LauncherConfig config)
    {
        var workspaces = config.Items.Where(i => i.Type == ItemTypes.Workspace).ToList();
        if (workspaces.Count == 0) return;
        var rest = config.Items.Where(i => i.Type != ItemTypes.Workspace).ToList();
        config.Items.Clear();
        config.Items.AddRange(workspaces);
        config.Items.AddRange(rest);
        var ids = new HashSet<string>(workspaces.Select(w => w.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var g in config.Groups)
            if (g.PinnedItems is { Count: > 0 } pinned)
            {
                var first = pinned.Where(ids.Contains).ToList();
                g.PinnedItems = [.. first, .. pinned.Where(p => !ids.Contains(p))];
            }
    }

    /// <summary>解析并校验一段 config.json 文本。</summary>
    public static ConfigLoadResult Parse(string json)
    {
        LauncherConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<LauncherConfig>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            var where = ex.LineNumber is long line ? $"第 {line + 1} 行附近" : "某处";
            throw new ConfigException($"config.json {where}格式有误：{ex.Message}", ex);
        }

        if (config is null)
            throw new ConfigException("config.json 是空的。");

        var warnings = Normalize(config);
        return new ConfigLoadResult(config, warnings, false);
    }

    private static List<string> Normalize(LauncherConfig config)
    {
        var warnings = new List<string>();

        config.Settings ??= new LauncherSettings();
        config.Settings.Hotkeys ??= new HotkeySettings();
        config.Settings.Api ??= new ApiSettings();
        config.Settings.Sticky ??= new StickySettings();
        config.Settings.Writing ??= new WritingSettings();
        config.Settings.Ball ??= new BallSettings();
        config.Settings.Writing.BreakMinutes = Math.Clamp(config.Settings.Writing.BreakMinutes, 0, 240);
        config.Settings.Writing.Reviewers ??= ["api"];
        if (string.IsNullOrWhiteSpace(config.Settings.Writing.Writer)) config.Settings.Writing.Writer = "api";
        config.Settings.Sticky.Width = Math.Clamp(config.Settings.Sticky.Width, 220, 900);
        config.Settings.Sticky.Height = Math.Clamp(config.Settings.Sticky.Height, 120, 1400);
        config.Groups ??= [];
        config.Items ??= [];
        config.AiProviders ??= [];
        // 旧版默认配置里的 DeepSeek 模型名已经换了
        foreach (var p in config.AiProviders.Where(p => p is { Id: "deepseek", Model: "deepseek-chat" })) p.Model = new AiProvider().Model;

        if (config.Settings.Columns is < 1 or > 20)
        {
            warnings.Add($"columns = {config.Settings.Columns} 不合理，按 8 处理。");
            config.Settings.Columns = 8;
        }
        config.Settings.WallpaperDim = Math.Clamp(config.Settings.WallpaperDim, 0, 0.8);
        config.Settings.WindowWidth = Math.Clamp(config.Settings.WindowWidth, MinWindowWidth, MaxWindowWidth);
        config.Settings.WindowHeight = Math.Clamp(config.Settings.WindowHeight, MinWindowHeight, MaxWindowHeight);
        if (config.Settings.Scene is not ("paper" or "auto" or "dawn" or "day" or "dusk" or "night")) config.Settings.Scene = "paper";
        if (config.Settings.Api.Port is < 1024 or > 65535)
        {
            warnings.Add($"api.port = {config.Settings.Api.Port} 不合理，按 51888 处理。");
            config.Settings.Api.Port = 51888;
        }
        if (config.Settings.IconSize is < 16 or > 256)
        {
            warnings.Add($"iconSize = {config.Settings.IconSize} 不合理，按 48 处理。");
            config.Settings.IconSize = 48;
        }

        // 分区：去掉没 id 的和重复的
        var groupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        config.Groups = config.Groups.Where(g =>
        {
            if (string.IsNullOrWhiteSpace(g.Id)) { warnings.Add($"有个分区没写 id（名字：{g.Name}），已忽略。"); return false; }
            if (!groupIds.Add(g.Id)) { warnings.Add($"分区 id 重复：{g.Id}，只保留第一个。"); return false; }
            if (string.IsNullOrWhiteSpace(g.Name)) g.Name = g.Id;
            return true;
        }).ToList();

        if (config.Groups.Count == 0)
        {
            warnings.Add("配置里没有分区，已临时加上一个“全部”。");
            config.Groups.Add(new Group { Id = "all", Name = "全部" });
            groupIds.Add("all");
        }

        // 条目：去掉没 id 的和重复的；分区不存在的放进最后一个分区
        var itemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fallbackGroup = config.Groups.FirstOrDefault(g => g.Id.Equals("custom", StringComparison.OrdinalIgnoreCase))
                            ?? config.Groups[^1];
        config.Items = config.Items.Where(i =>
        {
            if (string.IsNullOrWhiteSpace(i.Id)) { warnings.Add($"有个条目没写 id（名字：{i.Name}），已忽略。"); return false; }
            if (!itemIds.Add(i.Id)) { warnings.Add($"条目 id 重复：{i.Id}，只保留第一个。"); return false; }
            if (string.IsNullOrWhiteSpace(i.Name)) i.Name = i.Id;
            i.Type = (i.Type ?? "").Trim().ToLowerInvariant();
            if (!groupIds.Contains(i.Group ?? ""))
            {
                warnings.Add($"条目 {i.Id} 的分区 “{i.Group}” 不存在，先放进 {fallbackGroup.Name}。");
                i.Group = fallbackGroup.Id;
            }
            return true;
        }).ToList();

        foreach (var g in config.Groups)
        {
            if (g.PinnedItems is null) continue;
            foreach (var missing in g.PinnedItems.Where(id => !itemIds.Contains(id)))
                warnings.Add($"分区 {g.Name} 钉住的条目 {missing} 不存在。");
        }

        return warnings;
    }

    /// <summary>
    /// 把配置写回 config.json（先写临时文件再替换）。
    /// 不认识的字段在读取时放进了 Extra，这里会原样写回去。
    /// </summary>
    public void Save(LauncherConfig config)
    {
        WriteAtomic(ConfigPath, ToJson(config));
    }

    public static string ToJson(LauncherConfig config) => JsonSerializer.Serialize(config, JsonOptions);

    /// <summary>某个分区要显示的条目：先是钉住的（按钉住顺序），再是 group 等于它的条目（按配置顺序）。</summary>
    public static IReadOnlyList<Item> ItemsForGroup(LauncherConfig config, string groupId)
    {
        var byId = config.Items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<Item>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var group = config.Groups.FirstOrDefault(g => g.Id.Equals(groupId, StringComparison.OrdinalIgnoreCase));
        if (group?.PinnedItems is not null)
        {
            foreach (var id in group.PinnedItems)
                if (byId.TryGetValue(id, out var item) && seen.Add(item.Id))
                    result.Add(item);
        }

        foreach (var item in config.Items)
            if (item.Group.Equals(groupId, StringComparison.OrdinalIgnoreCase) && seen.Add(item.Id))
                result.Add(item);

        return result;
    }

    /// <summary>先写临时文件再替换，避免写到一半崩溃把配置弄坏。</summary>
    public static void WriteAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, content, new System.Text.UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    public static void WriteAtomicBytes(string path, byte[] content)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(temp, content);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>编辑器正在保存时也能读（共享读写）。</summary>
    private static string ReadAllTextShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
