using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Launcher.Core.Services;

/// <summary>
/// 记每个条目打开过几次、最后一次是什么时候，存在 usage.json。
/// 搜索时常用的往前排，首页把常用但没摆上去的补在后面。
/// 键：配置里的条目用 id，开始菜单里的程序用 sm: 加快捷方式路径。
/// </summary>
public sealed class UsageStore
{
    public sealed record Entry(int Count, DateTime Last);

    private readonly object _gate = new();
    private readonly Func<DateTime> _now;
    private Dictionary<string, Entry> _entries;
    private (DateTime, long) _stamp;

    private static JsonTypeInfo<Dictionary<string, Entry>> Info =>
        (JsonTypeInfo<Dictionary<string, Entry>>)LauncherJson.Default.GetTypeInfo(typeof(Dictionary<string, Entry>))!;

    public string FilePath { get; }

    public UsageStore(string dataDirectory, Func<DateTime>? now = null)
    {
        FilePath = Path.Combine(dataDirectory, "usage.json");
        _now = now ?? (() => DateTime.Now);
        _entries = Read(FilePath);
        _stamp = Stamp();
    }

    // 界面和托盘两个进程都会记次数：记之前看一眼文件有没有被另一边改过，改过就先读进来
    private (DateTime, long) Stamp()
    {
        try
        {
            var f = new FileInfo(FilePath);
            return f.Exists ? (f.LastWriteTimeUtc, f.Length) : (default, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return _stamp; }
    }

    private void SyncLocked()
    {
        var now = Stamp();
        if (now == _stamp) return;
        _stamp = now;
        _entries = Read(FilePath);
    }

    /// <summary>另一个进程记过次数就重新读。</summary>
    public void Refresh()
    {
        lock (_gate) SyncLocked();
    }

    public void Record(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_gate)
        {
            SyncLocked();
            _entries.TryGetValue(key, out var old);
            _entries[key] = new Entry((old?.Count ?? 0) + 1, _now());
            if (_entries.Count > 2000) // 删掉最久没用的，文件别无限变大
                _entries = _entries.OrderByDescending(e => e.Value.Last).Take(1500).ToDictionary(StringComparer.OrdinalIgnoreCase);
            try { ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(_entries, Info)); _stamp = Stamp(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // 记不下来也不影响打开
        }
    }

    public int Count(string key)
    {
        lock (_gate) return _entries.TryGetValue(key, out var e) ? e.Count : 0;
    }

    /// <summary>
    /// 搜索加分，0 到 14：次数按对数算（用 100 次不会比 10 次多太多），最近 3 天用过再加一点。
    /// 封顶 14，名字完全一样（100 分）的总排在只是开头一样（85 分）的前面。
    /// </summary>
    public double Boost(string key)
    {
        Entry? e;
        lock (_gate) if (!_entries.TryGetValue(key, out e)) return 0;
        var score = Math.Min(11, 3.5 * Math.Log2(1 + e.Count));
        if (_now() - e.Last < TimeSpan.FromDays(3)) score += 3;
        return Math.Min(14, score);
    }

    /// <summary>打开过至少 minCount 次的键，按次数从多到少。</summary>
    public IReadOnlyList<string> Frequent(int minCount = 3)
    {
        lock (_gate)
            return _entries.Where(e => e.Value.Count >= minCount)
                .OrderByDescending(e => e.Value.Count).ThenByDescending(e => e.Value.Last)
                .Select(e => e.Key).ToList();
    }

    private static Dictionary<string, Entry> Read(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllText(path), Info) is { } d)
                return new Dictionary<string, Entry>(d.Where(kv => kv.Value is not null), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        return new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
    }
}
