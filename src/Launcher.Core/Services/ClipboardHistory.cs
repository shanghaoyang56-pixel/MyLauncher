using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Launcher.Core.Services;

/// <summary>
/// 剪贴板历史：只记文字，最近 50 条，重复的挪到最前面。
/// 默认只放在内存里，退出就没了；设置里打开“重启后保留”才写到 clipboard.json。
/// 密码管理器标了“别记录”的内容由界面那一层直接不交进来。
/// </summary>
public sealed class ClipboardHistory
{
    public sealed record Clip(string Text, DateTime At);

    public const int MaxItems = 50;
    public const int MaxChars = 20_000; // 一条最多 2 万字，50 条加起来也就 2 MB 左右

    private readonly object _gate = new();
    private readonly List<Clip> _clips = [];
    private bool _persist;

    public string FilePath { get; }
    public event Action? Changed;
    /// <summary>用户在界面里删了一条（参数是那条文字）或清空（参数是 null）。界面进程用它告诉托盘进程。</summary>
    public event Action<string?>? RemovedByUser;

    private static JsonTypeInfo<List<Clip>> Info => (JsonTypeInfo<List<Clip>>)LauncherJson.Default.GetTypeInfo(typeof(List<Clip>))!;

    public ClipboardHistory(string dataDirectory) => FilePath = Path.Combine(dataDirectory, "clipboard.json");

    /// <summary>打开时读回上次保存的；关掉时删掉文件，只留内存里的。</summary>
    public void SetPersist(bool persist)
    {
        lock (_gate)
        {
            if (persist == _persist) return;
            _persist = persist;
            if (persist)
            {
                try
                {
                    if (File.Exists(FilePath) && JsonSerializer.Deserialize(File.ReadAllText(FilePath), Info) is { } saved)
                        foreach (var c in saved.Where(c => c?.Text is { Length: > 0 }))
                            if (!_clips.Any(x => x.Text == c.Text)) _clips.Add(c);
                    _clips.Sort((a, b) => b.At.CompareTo(a.At));
                    if (_clips.Count > MaxItems) _clips.RemoveRange(MaxItems, _clips.Count - MaxItems);
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
                Save();
            }
            else
            {
                try { File.Delete(FilePath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public void Add(string? text, DateTime at)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxChars) return;
        lock (_gate)
        {
            if (_clips.Count > 0 && _clips[0].Text == text) return;
            _clips.RemoveAll(c => c.Text == text);
            _clips.Insert(0, new Clip(text, at));
            if (_clips.Count > MaxItems) _clips.RemoveRange(MaxItems, _clips.Count - MaxItems);
            Save();
        }
        Changed?.Invoke();
    }

    public IReadOnlyList<Clip> Items
    {
        get { lock (_gate) return _clips.ToList(); }
    }

    /// <summary>按文字找，空就返回最近的。</summary>
    public IReadOnlyList<Clip> Search(string? q, int limit)
    {
        lock (_gate)
            return (string.IsNullOrWhiteSpace(q) ? _clips : _clips.Where(c => c.Text.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase)))
                .Take(limit).ToList();
    }

    public void Remove(string text)
    {
        lock (_gate) { _clips.RemoveAll(c => c.Text == text); Save(); }
        Changed?.Invoke();
        RemovedByUser?.Invoke(text);
    }

    public void Clear()
    {
        lock (_gate) { _clips.Clear(); Save(); }
        Changed?.Invoke();
        RemovedByUser?.Invoke(null);
    }

    /// <summary>整份换成另一个进程记下的（界面进程从托盘进程拿）。不存盘，不触发 RemovedByUser。</summary>
    public void ReplaceAll(IEnumerable<Clip> clips)
    {
        lock (_gate)
        {
            _clips.Clear();
            _clips.AddRange(clips.Where(c => !string.IsNullOrEmpty(c.Text)).Take(MaxItems));
        }
        Changed?.Invoke();
    }

    /// <summary>一行预览：换行换成空格，太长截断。</summary>
    public static string Preview(string text, int max = 60)
    {
        var one = string.Join(' ', text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0));
        return one.Length <= max ? one : one[..max] + "…";
    }

    private void Save()
    {
        if (!_persist) return;
        try { ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(_clips, Info)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
