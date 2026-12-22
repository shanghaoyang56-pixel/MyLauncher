using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Launcher.App.Services;
using Launcher.Core.Models;
using Launcher.Core.Services;
using Microsoft.Win32;

namespace Launcher.App.Views;

/// <summary>
/// 网页和程序之间的消息处理。
///
/// 网页 → 程序（type 字段）：
///   ready、hide、launch{id,admin}、openLocation{id}、search{query}、saveWidgets{data}、
///   addItem{target,name,group}、deleteItem{id}、pickFile、pickWallpaper、clearWallpaper、
///   updateSettings{wallpaperDim,searchEngine}、openConfig
/// 程序 → 网页：
///   state（完整状态）、shown、hidden、icon{id,url}、filePicked{path}、toast{message,error}
///
/// 网页只能按 id 启动配置里已有的条目，不能传任意路径或命令。
/// </summary>
public sealed class WorkbenchBridge
{
    private readonly ConfigService _configService;
    private readonly LaunchService _launcher;
    private readonly IconService _icons;
    private readonly WidgetStore _widgets;
    private Workbench? _window;
    private LauncherConfig _config = new();
    private IReadOnlyList<string> _warnings = [];

    public WorkbenchBridge(ConfigService configService, LaunchService launcher, IconService icons, WidgetStore widgets)
    {
        _configService = configService;
        _launcher = launcher;
        _icons = icons;
        _widgets = widgets;
        _icons.IconReady += (id, url) =>
            Application.Current?.Dispatcher.BeginInvoke(() =>
                _window?.Post(new JsonObject { ["type"] = "icon", ["id"] = id, ["url"] = url }));
    }

    public bool HideOnBlur => _config.Settings.HideOnBlur;
    public int WindowWidth => _config.Settings.WindowWidth;
    public int WindowHeight => _config.Settings.WindowHeight;

    /// <summary>托盘菜单“打开配置文件”也用这个。</summary>
    public event Action? OpenConfigRequested;

    public void Attach(Workbench window) => _window = window;

    /// <summary>配置（重新）加载后调用，把新状态推给网页。</summary>
    public void ApplyConfig(LauncherConfig config, IReadOnlyList<string> warnings)
    {
        _config = config;
        _warnings = warnings;
        PushState();
    }

    public void Handle(JsonObject msg)
    {
        var type = (string?)msg["type"];
        try
        {
            switch (type)
            {
                case "ready": PushState(); break;
                case "hide": _window?.HidePanel(); break;
                case "launch": Launch((string?)msg["id"], (bool?)msg["admin"] ?? false); break;
                case "openLocation": OpenLocation((string?)msg["id"]); break;
                case "search": Search((string?)msg["query"]); break;
                case "saveWidgets": SaveWidgets(msg["data"]); break;
                case "addItem": AddItem((string?)msg["target"], (string?)msg["name"], (string?)msg["group"]); break;
                case "deleteItem": DeleteItem((string?)msg["id"]); break;
                case "pickFile": PickFile(); break;
                case "pickWallpaper": PickWallpaper(); break;
                case "clearWallpaper": UpdateConfig(c => c.Settings.Wallpaper = ""); break;
                case "updateSettings": UpdateSettings(msg); break;
                case "openConfig": OpenConfigRequested?.Invoke(); break;
            }
        }
        catch (Exception ex)
        {
            Toast("出错了：" + ex.Message, error: true);
        }
    }

    // ---------- 状态 ----------

    private void PushState()
    {
        if (_window is null) return;

        var items = new JsonArray();
        foreach (var item in _config.Items)
        {
            items.Add(new JsonObject
            {
                ["id"] = item.Id,
                ["name"] = item.Name,
                ["type"] = item.Type,
                ["group"] = item.Group,
                ["target"] = item.Target,
                ["local"] = item.Type is ItemTypes.App or ItemTypes.File or ItemTypes.Folder,
                ["api"] = item.Source == "api",
                ["icon"] = _icons.GetOrQueue(item),
            });
        }

        var groups = new JsonArray();
        foreach (var g in _config.Groups)
        {
            var ids = new JsonArray();
            foreach (var i in ConfigService.ItemsForGroup(_config, g.Id)) ids.Add(i.Id);
            groups.Add(new JsonObject { ["id"] = g.Id, ["name"] = g.Name, ["items"] = ids });
        }

        var s = _config.Settings;
        var state = new JsonObject
        {
            ["type"] = "state",
            ["settings"] = new JsonObject
            {
                ["columns"] = s.Columns,
                ["iconSize"] = s.IconSize,
                ["searchEngine"] = s.SearchEngine,
                ["wallpaper"] = ResolveWallpaperUrl(s.Wallpaper),
                ["wallpaperDim"] = s.WallpaperDim,
                ["hotkey"] = s.Hotkeys.TogglePanel,
                ["windowWidth"] = s.WindowWidth,
                ["windowHeight"] = s.WindowHeight,
            },
            ["groups"] = groups,
            ["items"] = items,
            ["widgets"] = _widgets.Load(),
            ["warnings"] = new JsonArray(_warnings.Select(w => (JsonNode?)JsonValue.Create(w)).ToArray()),
        };
        _window.Post(state);
    }

    private void Toast(string message, bool error = false) =>
        _window?.Post(new JsonObject { ["type"] = "toast", ["message"] = message, ["error"] = error });

    // ---------- 启动和搜索 ----------

    private Item? Find(string? id) =>
        id is null ? null : _config.Items.FirstOrDefault(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    private void Launch(string? id, bool admin)
    {
        var item = Find(id);
        if (item is null) { Toast("没有找到这个条目，可能已被删除。", true); return; }
        if (admin && item.Type != ItemTypes.App) { Toast("只有程序能以管理员身份运行。", true); return; }

        var result = _launcher.Launch(item, admin);
        if (result.Ok) _window?.HidePanel();
        else Toast(result.Message ?? "启动失败", result.Error != "cancelled");
    }

    private void OpenLocation(string? id)
    {
        var item = Find(id);
        if (item is null) return;
        var result = _launcher.OpenLocation(item);
        if (result.Ok) _window?.HidePanel();
        else Toast(result.Message ?? "打不开所在位置", true);
    }

    private void Search(string? query)
    {
        var url = SearchUrlBuilder.Build(query, _config.Settings.SearchEngine);
        if (url is null) return;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        _window?.HidePanel();
    }

    // ---------- 小组件 ----------

    private void SaveWidgets(JsonNode? data)
    {
        if (!_widgets.TrySave(data?.DeepClone(), out var error))
            Toast(error ?? "小组件保存失败", true);
    }

    // ---------- 增删条目 ----------

    private void AddItem(string? target, string? name, string? group)
    {
        if (string.IsNullOrWhiteSpace(target)) { Toast("请填写网址或程序路径。", true); return; }
        target = target.Trim().Trim('"');

        // 只写了 github.com 这种，补上 https://
        if (!target.Contains("://") && !Path.IsPathRooted(target) && !target.StartsWith('%') && target.Contains('.') &&
            !target.Contains('\\') && Uri.TryCreate("https://" + target, UriKind.Absolute, out var guessed) &&
            !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            target = guessed.AbsoluteUri;

        var item = ItemFactory.Create(_config, target, name, group, null);
        if (item.Type is ItemTypes.Url or ItemTypes.AiWeb &&
            (!Uri.TryCreate(item.Target, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https")))
        {
            Toast("网址需要以 http:// 或 https:// 开头。", true);
            return;
        }

        UpdateConfig(c => c.Items.Add(item));
        Toast($"已添加 {item.Name}");
    }

    /// <summary>拖进窗口的 exe、快捷方式、文件夹、文件，一次可以拖多个。</summary>
    public void AddDropped(IReadOnlyList<string> paths, string? group)
    {
        try
        {
            var valid = paths.Where(p => File.Exists(p) || Directory.Exists(p)).Take(20).ToList();
            if (valid.Count == 0) { Toast("没有拿到拖进来的文件路径。", true); return; }

            var added = new List<string>();
            UpdateConfig(c =>
            {
                foreach (var path in valid)
                {
                    var item = ItemFactory.Create(c, path, null, group, null);
                    c.Items.Add(item);
                    added.Add(item.Name);
                }
            });
            Toast("已添加 " + string.Join("、", added));
        }
        catch (Exception ex)
        {
            Toast("添加失败：" + ex.Message, true);
        }
    }

    private void DeleteItem(string? id)
    {
        var item = Find(id);
        if (item is null) return;
        UpdateConfig(c =>
        {
            c.Items.RemoveAll(i => i.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase));
            foreach (var g in c.Groups)
                g.PinnedItems?.RemoveAll(p => p.Equals(item.Id, StringComparison.OrdinalIgnoreCase));
        });
        _icons.Forget(item);
        Toast($"已删除 {item.Name}（config.json 旁边有修改前的备份 config.bak.json）");
    }

    /// <summary>改配置并写回 config.json。写之前留一份 config.bak.json。</summary>
    private void UpdateConfig(Action<LauncherConfig> change)
    {
        var fresh = _configService.Load().Config; // 以磁盘上的为准，避免覆盖刚手改的内容
        change(fresh);
        try { File.Copy(_configService.ConfigPath, Path.Combine(_configService.DataDirectory, "config.bak.json"), overwrite: true); }
        catch (IOException) { }
        _configService.Save(fresh);
        var reloaded = _configService.Load();
        ApplyConfig(reloaded.Config, reloaded.Warnings);
    }

    private void UpdateSettings(JsonObject msg)
    {
        UpdateConfig(c =>
        {
            if (msg["wallpaperDim"] is JsonValue dim && dim.TryGetValue<double>(out var d))
                c.Settings.WallpaperDim = Math.Clamp(d, 0, 0.8);
            if ((string?)msg["searchEngine"] is { } engine && SearchUrlBuilder.IsKnownEngine(engine))
                c.Settings.SearchEngine = engine.ToLowerInvariant();
            if (msg["windowWidth"] is JsonValue w && w.TryGetValue<int>(out var width))
                c.Settings.WindowWidth = Math.Clamp(width, ConfigService.MinWindowWidth, ConfigService.MaxWindowWidth);
            if (msg["windowHeight"] is JsonValue h && h.TryGetValue<int>(out var height))
                c.Settings.WindowHeight = Math.Clamp(height, ConfigService.MinWindowHeight, ConfigService.MaxWindowHeight);
        });
        if (msg.ContainsKey("windowWidth") || msg.ContainsKey("windowHeight"))
            _window?.ApplyGeometry(); // 立刻按新大小重新摆放
    }

    // ---------- 系统对话框 ----------

    private void PickFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要添加的程序或文件",
            Filter = "程序和快捷方式|*.exe;*.lnk;*.bat;*.cmd|所有文件|*.*",
            DereferenceLinks = false, // 选 .lnk 时保留快捷方式本身
        };
        var ok = _window?.RunModal(() => dialog.ShowDialog(_window) == true) ?? false;
        if (ok)
            _window?.Post(new JsonObject { ["type"] = "filePicked", ["path"] = dialog.FileName });
    }

    private void PickWallpaper()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择壁纸",
            Filter = "图片|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif|所有文件|*.*",
        };
        var ok = _window?.RunModal(() => dialog.ShowDialog(_window) == true) ?? false;
        if (!ok) return;

        var dir = Path.Combine(_configService.DataDirectory, "wallpapers");
        Directory.CreateDirectory(dir);
        var name = Path.GetFileName(dialog.FileName);
        var dest = Path.Combine(dir, name);
        if (!string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            File.Copy(dialog.FileName, dest, overwrite: true);
        UpdateConfig(c => c.Settings.Wallpaper = "wallpapers/" + name);
    }

    /// <summary>
    /// 本机壁纸复制到 web\wallpaper\ 下给网页读（网页只能读 web 目录）；网址壁纸直接用。
    /// </summary>
    private string? ResolveWallpaperUrl(string? wallpaper)
    {
        if (string.IsNullOrWhiteSpace(wallpaper)) return null;
        var w = wallpaper.Trim();
        if (w.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return w;

        var path = LaunchService.Expand(w)!;
        if (!Path.IsPathRooted(path)) path = Path.Combine(_configService.DataDirectory, path);
        if (!File.Exists(path)) return null;

        var outDir = Path.Combine(_configService.DataDirectory, "web", "wallpaper");
        Directory.CreateDirectory(outDir);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var dest = Path.Combine(outDir, "current" + ext);

        var src = new FileInfo(path);
        var dst = new FileInfo(dest);
        if (!dst.Exists || dst.Length != src.Length || dst.LastWriteTimeUtc < src.LastWriteTimeUtc)
        {
            foreach (var old in Directory.EnumerateFiles(outDir, "current.*"))
                try { File.Delete(old); } catch (IOException) { }
            File.Copy(path, dest, overwrite: true);
            File.SetLastWriteTimeUtc(dest, DateTime.UtcNow);
        }
        var version = File.GetLastWriteTimeUtc(dest).Ticks;
        return $"https://{IconService.WebHost}/wallpaper/current{ext}?v={version}";
    }
}
