using System.Collections.Concurrent;

namespace Launcher.Core.Services;

/// <summary>
/// 搜索打分：原文包含、拼音全拼、首字母，以及两者混着打（wangyiy、wyyyy、vsc）都能找到。
/// 多音字每种读法都算（长 = chang / zhang），宁可多找到一个，也不要找不到。
/// 分数 0 表示不匹配，100 是名字完全一样。
/// </summary>
public static class SearchMatcher
{
    private static readonly ConcurrentDictionary<string, string[][]> Cache = new();

    public static int Score(string name, string query)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(query)) return 0;
        const StringComparison ic = StringComparison.OrdinalIgnoreCase;
        var q = query.Trim();
        var best = name.Equals(q, ic) ? 100 : name.StartsWith(q, ic) ? 85 : name.Contains(q, ic) ? 65 : 0;
        if (best == 100) return best;

        // 拼音只看字母和数字，打了汉字就只按原文找
        var letters = new string(q.Where(c => c is not (' ' or '\'' or '’')).Select(char.ToLowerInvariant).ToArray());
        if (letters.Length == 0 || !letters.All(char.IsAsciiLetterOrDigit)) return best;

        var tokens = Tokens(name);
        if (tokens.Length == 0) return best;
        if (MatchesWhole(tokens, letters)) return Math.Max(best, 90);
        if (MatchesFrom(tokens, 0, letters)) return Math.Max(best, 78);
        for (var i = 1; i < tokens.Length; i++)
            if (MatchesFrom(tokens, i, letters)) return Math.Max(best, 52);
        return best;
    }

    /// <summary>名字拆成“词”：每个汉字一个（带所有读法，常用的在前），连续的字母数字算一个。</summary>
    internal static string[][] Tokens(string name)
    {
        if (Cache.TryGetValue(name, out var cached)) return cached;
        var list = new List<string[]>();
        var run = new System.Text.StringBuilder();
        void Flush() { if (run.Length > 0) { list.Add([run.ToString().ToLowerInvariant()]); run.Clear(); } }
        foreach (var c in name)
        {
            if (PinyinTable.IsHan(c))
            {
                Flush();
                var reads = PinyinTable.Readings(c);
                if (reads.Count > 0) list.Add([.. reads]);
            }
            else if (char.IsLetterOrDigit(c) && c < 128) run.Append(c);
            else Flush();
        }
        Flush();
        var tokens = list.ToArray();
        if (Cache.Count > 5000) Cache.Clear();
        Cache[name] = tokens;
        return tokens;
    }

    /// <summary>每个词要么打全拼、要么打首字母，正好把整个名字打完：weixin、wx、weix 都算。</summary>
    private static bool MatchesWhole(string[][] tokens, string q)
    {
        var memo = new Dictionary<(int, int), bool>();
        bool Rec(int t, int p)
        {
            if (t == tokens.Length) return p == q.Length;
            if (memo.TryGetValue((t, p), out var known)) return known;
            var ok = false;
            foreach (var read in tokens[t])
            {
                if (p + read.Length <= q.Length && string.CompareOrdinal(read, 0, q, p, read.Length) == 0 && Rec(t + 1, p + read.Length)) { ok = true; break; }
                if (p < q.Length && read[0] == q[p] && Rec(t + 1, p + 1)) { ok = true; break; }
            }
            memo[(t, p)] = ok;
            return ok;
        }
        return Rec(0, 0);
    }

    /// <summary>缓存的拆词结果，工作台窗口关掉时清掉。</summary>
    public static void ClearCache() => Cache.Clear();

    /// <summary>从第 start 个词开始，每个词取开头若干个字母，依次拼出整个 query。</summary>
    private static bool MatchesFrom(string[][] tokens, int start, string q)
    {
        var memo = new Dictionary<(int, int), bool>();
        bool Rec(int t, int p)
        {
            if (p == q.Length) return true;
            if (t == tokens.Length) return false;
            if (memo.TryGetValue((t, p), out var known)) return known;
            var ok = false;
            foreach (var read in tokens[t])
            {
                for (var k = Math.Min(read.Length, q.Length - p); k >= 1 && !ok; k--)
                    if (string.CompareOrdinal(read, 0, q, p, k) == 0 && Rec(t + 1, p + k)) ok = true;
                if (ok) break;
            }
            memo[(t, p)] = ok;
            return ok;
        }
        return Rec(start, 0);
    }
}
