using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>
/// 每日计划（桌面便利贴的内容）。人和 AI 都能改；AI 改的地方会标出来，用户可以“保留”或者“撤回”，拍板的是人。
/// 每天一个文件 plans\yyyy-MM-dd.json。界面进程和托盘进程都可能读写，读写前看一眼文件有没有被另一边改过。
/// </summary>
public sealed partial class DailyPlans
{
    public const int MaxUndo = 20;
    private readonly string _dir;
    private readonly Func<DateTime> _now;
    private readonly object _gate = new();
    private readonly Dictionary<string, (DayPlan Plan, (DateTime, long) Stamp)> _cache = [];

    /// <summary>某天的计划变了（参数是日期 yyyy-MM-dd）。可能在后台线程触发。</summary>
    public event Action<string>? Changed;

    public DailyPlans(string dataDirectory, Func<DateTime>? now = null)
    {
        _dir = Path.Combine(dataDirectory, "plans");
        _now = now ?? (() => DateTime.Now);
    }

    public DateOnly Today => DateOnly.FromDateTime(_now());
    public DateTime Now => _now();

    public static string Key(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string PathOf(string key) => Path.Combine(_dir, key + ".json");

    /// <summary>今天、明天、昨天、YYYY-MM-DD；空的是今天。认不出来返回 null。</summary>
    public DateOnly? ParseDate(string? text)
    {
        var t = text?.Trim() ?? "";
        if (t.Length == 0 || t is "今天" or "today") return Today;
        if (t is "明天" or "tomorrow") return Today.AddDays(1);
        if (t is "昨天" or "yesterday") return Today.AddDays(-1);
        if (t is "后天") return Today.AddDays(2);
        return DateOnly.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    // ---------- 读 ----------

    public DayPlan Get(DateOnly date)
    {
        lock (_gate) return Load(Key(date)).Copy();
    }

    private DayPlan Load(string key)
    {
        var stamp = Stamp(key);
        if (_cache.TryGetValue(key, out var hit) && hit.Stamp == stamp) return hit.Plan;
        DayPlan plan;
        try
        {
            plan = stamp.Item2 > 0 && JsonSerializer.Deserialize(File.ReadAllText(PathOf(key)), LauncherJson.Default.DayPlan) is { } p ? p : new DayPlan();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            plan = _cache.TryGetValue(key, out var old) ? old.Plan : new DayPlan(); // 另一边正写到一半，先用上一份
        }
        plan.Date = key;
        plan.Items ??= [];
        plan.Undo ??= [];
        foreach (var i in plan.Items) if (string.IsNullOrEmpty(i.Id)) i.Id = NewId();
        _cache[key] = (plan, stamp);
        // 只缓存最近几天
        foreach (var k in _cache.Keys.Where(k => k != key).OrderBy(k => k).Take(Math.Max(0, _cache.Count - 4)).ToList()) _cache.Remove(k);
        return plan;
    }

    private (DateTime, long) Stamp(string key)
    {
        try
        {
            var f = new FileInfo(PathOf(key));
            return f.Exists ? (f.LastWriteTimeUtc, f.Length) : (default, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (default, -1); }
    }

    /// <summary>另一个进程改过就重新读，并通知界面。</summary>
    public bool Refresh(DateOnly date)
    {
        var key = Key(date);
        bool changed;
        lock (_gate)
        {
            var had = _cache.TryGetValue(key, out var hit);
            changed = !had || hit.Stamp != Stamp(key);
            if (changed) Load(key);
        }
        if (changed) Changed?.Invoke(key);
        return changed;
    }

    // ---------- 改 ----------

    /// <summary>
    /// 改某天的计划。byAi 为 true 时：先存一份改之前的样子（可以撤回），改动过的、新加的条目标上 AI，删掉的记个数。
    /// 用户自己改了一条，那条的 AI 标记就去掉（他已经看过了）。
    /// </summary>
    public DayPlan Change(DateOnly date, bool byAi, Action<DayPlan> change)
    {
        var key = Key(date);
        DayPlan result;
        lock (_gate)
        {
            var plan = Load(key);
            var before = plan.Items.Select(i => i.Copy()).ToList();
            var (note, noteAi, removed) = (plan.Note, plan.NoteByAi, plan.RemovedByAi);
            change(plan);
            foreach (var i in plan.Items)
            {
                i.Text = i.Text.Trim();
                if (string.IsNullOrEmpty(i.Id)) i.Id = NewId();
                i.Start = NormalizeTime(i.Start);
                i.End = i.Start is null ? null : NormalizeTime(i.End);
            }
            plan.Items.RemoveAll(i => i.Text.Length == 0);
            plan.Note = string.IsNullOrWhiteSpace(plan.Note) ? null : plan.Note.Trim();
            Sort(plan.Items);

            var old = before.ToDictionary(i => i.Id);
            if (byAi)
            {
                var touched = false;
                foreach (var i in plan.Items)
                    if (!old.TryGetValue(i.Id, out var o) || !o.SameContent(i)) { i.Ai = true; touched = true; }
                var gone = before.Count(o => plan.Items.All(i => i.Id != o.Id));
                if (gone > 0) { plan.RemovedByAi += gone; touched = true; }
                if (plan.Note != note) { plan.NoteByAi = true; touched = true; }
                if (touched)
                {
                    plan.Undo.Add(new PlanSnapshot { At = _now(), Items = before, Note = note, NoteByAi = noteAi, RemovedByAi = removed });
                    if (plan.Undo.Count > MaxUndo) plan.Undo.RemoveRange(0, plan.Undo.Count - MaxUndo);
                }
            }
            else
            {
                foreach (var i in plan.Items)
                    if (old.TryGetValue(i.Id, out var o) && !o.SameContent(i)) i.Ai = false;
                if (plan.Note != note) plan.NoteByAi = false;
            }
            Save(key, plan);
            result = plan.Copy();
        }
        Changed?.Invoke(key);
        return result;
    }

    /// <summary>“保留”：AI 的改动都留下，去掉标记，撤回记录清空。</summary>
    public DayPlan AcceptAi(DateOnly date) => Change(date, false, p =>
    {
        foreach (var i in p.Items) i.Ai = false;
        p.NoteByAi = false;
        p.RemovedByAi = 0;
        p.Undo.Clear();
    });

    /// <summary>“撤回”：退回 AI 最近一次改之前的样子。没有可撤回的返回 false。</summary>
    public bool UndoAi(DateOnly date)
    {
        var key = Key(date);
        lock (_gate)
        {
            var plan = Load(key);
            if (plan.Undo.Count == 0) return false;
            var last = plan.Undo[^1];
            plan.Undo.RemoveAt(plan.Undo.Count - 1);
            plan.Items = last.Items.Select(i => i.Copy()).ToList();
            plan.Note = last.Note;
            plan.NoteByAi = last.NoteByAi;
            plan.RemovedByAi = last.RemovedByAi;
            Save(key, plan);
        }
        Changed?.Invoke(key);
        return true;
    }

    /// <summary>今天还空着时，把昨天没做完的搬过来。返回搬了几条。</summary>
    public int CarryOver(DateOnly from, DateOnly to)
    {
        var left = Get(from).Items.Where(i => !i.Done).ToList();
        if (left.Count == 0) return 0;
        Change(to, false, p =>
        {
            foreach (var i in left)
                if (!p.Items.Any(x => x.Text == i.Text))
                    p.Items.Add(new PlanItem { Text = i.Text, Start = i.Start, End = i.End, TaskId = i.TaskId });
        });
        return left.Count;
    }

    private void Save(string key, DayPlan plan)
    {
        Directory.CreateDirectory(_dir);
        ConfigService.WriteAtomic(PathOf(key), JsonSerializer.Serialize(plan, LauncherJson.Relaxed.DayPlan));
        _cache[key] = (plan, Stamp(key));
    }

    // ---------- 小工具 ----------

    public static string NewId() => "p" + Guid.NewGuid().ToString("N")[..6];

    /// <summary>有时间的按开始时间排，没时间的排在后面，保持原来的先后。</summary>
    public static void Sort(List<PlanItem> items)
    {
        var ordered = items.Select((item, index) => (item, index))
            .OrderBy(x => x.item.Start is null ? 1 : 0).ThenBy(x => x.item.Start ?? "").ThenBy(x => x.index)
            .Select(x => x.item).ToList();
        items.Clear();
        items.AddRange(ordered);
    }

    /// <summary>9:5、09:05、9点、9 点半、21:30 都整理成 HH:mm；认不出来返回 null。</summary>
    public static string? NormalizeTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = TimeRx().Match(text.Trim());
        if (!m.Success) return null;
        var h = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
        var min = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : m.Groups["half"].Success ? 30 : 0;
        if (m.Groups["pm"].Success && h < 12) h += 12;
        return h is >= 0 and < 24 && min is >= 0 and < 60 ? $"{h:00}:{min:00}" : null;
    }

    /// <summary>
    /// 一行字拆成时间和内容：“9:00 写论文”“9:00-10:30 写论文”“下午3点 开会”“写论文”。
    /// </summary>
    public static (string? Start, string? End, string Text) ParseLine(string line)
    {
        var t = line.Trim();
        var m = LineRx().Match(t);
        if (!m.Success) return (null, null, t);
        var start = NormalizeTime(m.Groups["a"].Value);
        if (start is null) return (null, null, t);
        var end = m.Groups["b"].Success ? NormalizeTime((m.Groups["a"].Value.StartsWith("下午") || m.Groups["a"].Value.StartsWith("晚上")) && !m.Groups["b"].Value.StartsWith("下午") ? "下午" + m.Groups["b"].Value : m.Groups["b"].Value) : null;
        var text = m.Groups["t"].Value.Trim();
        return text.Length == 0 ? (null, null, t) : (start, end, text);
    }

    /// <summary>显示用：09:00–10:30、09:00，没时间是空。</summary>
    public static string TimeLabel(PlanItem i) => i.Start is null ? "" : i.End is null ? i.Start : $"{i.Start}–{i.End}";

    [GeneratedRegex(@"^(?<pm>下午|晚上)?(?:上午|早上)?\s*(?<h>\d{1,2})\s*(?:[:：]\s*(?<m>\d{1,2})|点\s*(?:(?<m>\d{1,2})分?|(?<half>半))?)?$")]
    private static partial Regex TimeRx();

    [GeneratedRegex(@"^(?<a>(?:下午|晚上|上午|早上)?\s*\d{1,2}\s*(?:[:：]\s*\d{1,2}|点\s*(?:\d{1,2}分?|半)?))(?:\s*[-~～到至—–]\s*(?<b>(?:下午|晚上|上午|早上)?\s*\d{1,2}\s*(?:[:：]\s*\d{1,2}|点\s*(?:\d{1,2}分?|半)?)))?\s+(?<t>.+)$")]
    private static partial Regex LineRx();
}
