using System.Threading;
using Launcher.Core.Models;

namespace Launcher.App.Services;

/// <summary>
/// 开始菜单里的程序，在后台扫一遍记在内存里，搜索时一起找。
/// 每次呼出面板时看一眼，超过 10 分钟就重新扫，新装的软件过一会儿就能搜到。
/// 快捷方式指向的程序在后台直接读文件解析一次（不经过系统脚本组件），用来和配置里已有的条目去重。
/// </summary>
public sealed class StartMenuIndex
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    private volatile IReadOnlyList<(Item Item, string? Target)> _entries = [];
    private DateTime _scannedAt = DateTime.MinValue;
    private int _scanning;

    public event Action? Changed;

    public int Count => _entries.Count;

    public void RefreshIfStale(bool force = false)
    {
        if (!force && DateTime.UtcNow - _scannedAt < MaxAge) return;
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                var found = StartMenuScanner.Scan(StartMenuScanner.DefaultRoots());
                var list = new List<(Item, string?)>(found.Count);
                foreach (var e in found)
                {
                    string? target = null;
                    if (e.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && LnkReader.Read(e.Path)?.Target is { Length: > 0 } t)
                        target = t;
                    list.Add((LauncherHub.StartMenuItem(e), target));
                }
                _entries = list;
                _scannedAt = DateTime.UtcNow;
                Changed?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally { Interlocked.Exchange(ref _scanning, 0); }
        });
    }

    public Item? Find(string id) => _entries.FirstOrDefault(e => e.Item.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Item;

    /// <summary>去掉配置里已经有的（同名，或指向同一个程序、同一个快捷方式）。</summary>
    public IReadOnlyList<Item> NotIn(LauncherConfig config)
    {
        var names = new HashSet<string>(config.Items.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(config.Items.Select(i => LaunchService.Expand(i.Target) ?? "").Where(t => t.Length > 0), StringComparer.OrdinalIgnoreCase);
        return _entries.Where(e => !names.Contains(e.Item.Name) && !targets.Contains(e.Item.Target ?? "") && (e.Target is null || !targets.Contains(e.Target)))
            .Select(e => e.Item).ToList();
    }
}
