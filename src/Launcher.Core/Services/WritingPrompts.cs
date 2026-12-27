using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>
/// 写作台发给 AI 的提示词，以及从回答里取出结果。网页 AI、接口、命令行 AI 用同一份。
/// 原则：AI 是同事不是代笔——先复述、先追问，确认理解对了才写；审稿只提意见，改稿只照用户采纳的改。
/// </summary>
public static class WritingPrompts
{
    private const int MaxMaterial = 12000, MaxDraft = 16000;

    /// <summary>审稿人可以扮演的角度。几个审稿人按顺序轮流分配，看问题的角度就不一样。</summary>
    public static readonly IReadOnlyList<(string Id, string Name, string Ask)> Roles =
    [
        ("strict", "严格的审稿人", "你是这个领域严格的审稿人。重点看：论点有没有依据、因果是不是成立、术语用得准不准、有没有夸大、和已有工作的关系说清楚没有。"),
        ("reader", "第一次读的读者", "你是第一次读这段的同行读者，不了解作者的背景。重点看：哪里看不懂、哪里跳了步、哪里啰嗦或者重复、术语有没有先解释、段落之间接得顺不顺。"),
        ("criteria", "验收检查", "你只做一件事：拿作者写的“验收标准”逐条对照正文，找出没做到、做得不够或者跑题的地方。"),
    ];

    public static (string Id, string Name, string Ask) RoleAt(int index) => Roles[((index % Roles.Count) + Roles.Count) % Roles.Count];

    private static void Part(StringBuilder sb, string title, string? text, int max = int.MaxValue)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var t = text.Trim();
        if (t.Length > max) t = t[..max] + "\n……（后面省略）";
        sb.Append("## ").AppendLine(title).AppendLine(t).AppendLine();
    }

    private static void Style(StringBuilder sb, StyleCard style)
    {
        if (style.Rules.Count == 0) return;
        sb.AppendLine("## 作者认可的写法（必须遵守）");
        foreach (var r in style.Rules) sb.Append("- ").AppendLine(r.Text);
        sb.AppendLine();
    }

    private static void Brief(StringBuilder sb, WritingDoc d, bool withUnderstanding)
    {
        Part(sb, "标题", d.Title);
        Part(sb, "这一段要解决的问题（作者自己写的）", d.Purpose);
        Part(sb, "验收标准：写成什么样算合格（作者自己写的）", d.Criteria);
        if (withUnderstanding && d.Understanding is not null)
            Part(sb, d.UnderstandingConfirmed ? "你对这一段的理解（作者已经确认是对的）" : "你上一次的复述（作者还没确认）", d.Understanding);
        var qa = d.Questions.Where(q => q.Answer is not null).Select(q => $"问：{q.Text}\n答：{q.Answer}").ToList();
        if (qa.Count > 0) Part(sb, "之前的追问和作者的回答", string.Join("\n\n", qa));
        Part(sb, "素材", d.Material, MaxMaterial);
    }

    /// <summary>第 1 步：复述理解，从不同角度追问。</summary>
    public static string Understand(WritingDoc d, StyleCard style)
    {
        var sb = new StringBuilder("你是作者的写作搭档，像同事一样一起写，不是代笔。动笔之前，先确认你真的理解了作者要写什么：一旦理解错了，后面越写越偏。\n\n");
        Brief(sb, d, withUnderstanding: true);
        var open = d.Questions.Where(q => q.Answer is null).Select(q => q.Text).ToList();
        if (open.Count > 0) Part(sb, "之前问过、作者还没回答的问题（不要重复问）", string.Join("\n", open));
        Part(sb, "作者已经写的正文（可能只是开头）", d.Draft, MaxDraft);
        Style(sb, style);
        sb.Append("""
            ## 你要做的
            1. 用你自己的话复述：这一段要说清什么、写给谁看、核心论点是什么、按什么顺序论证、哪些东西不写。不要照抄作者的原话。
            2. 像苏格拉底那样，从不同角度追问作者，把模糊的地方问清楚：概念的边界、因果是不是成立、读者会在哪里卡住、和验收标准有没有矛盾、有没有漏掉的前提。
               只问作者才知道的事。看素材、看正文就能知道的，不要问。最多 5 个问题；如果理解已经足够、没有要问的，就给空数组。
            3. 只输出 JSON，不要别的文字：
            {"understanding":"你的复述","questions":["问题1","问题2"]}
            """);
        return sb.ToString();
    }

    /// <summary>第 2 步：照确认过的理解和风格卡起稿。已经有正文就接着写、补全。</summary>
    public static string Draft(WritingDoc d, StyleCard style)
    {
        var sb = new StringBuilder("你是作者的写作搭档。作者已经确认你对这一段的理解是对的，现在照这个理解起稿。\n\n");
        Brief(sb, d, withUnderstanding: true);
        Part(sb, "作者已经写的部分（保留作者的话，在这个基础上补全）", d.Draft, MaxDraft);
        Style(sb, style);
        sb.Append("""
            ## 要求
            - 严格按上面确认过的理解写，不要加作者没提到的新论点；需要数据、引用的地方，用【待补：…】标出来，不要编造数字和文献。
            - 满足验收标准。
            - 只输出正文本身（可以用 Markdown），不要解释、不要前言、不要“以下是”。
            """);
        return sb.ToString();
    }

    /// <summary>第 3 步：审稿，只提意见、不改稿。</summary>
    public static string Review(WritingDoc d, StyleCard style, int roleIndex)
    {
        var role = RoleAt(roleIndex);
        var sb = new StringBuilder(role.Ask).Append("\n你只提意见，不要改写全文。\n\n");
        Part(sb, "标题", d.Title);
        Part(sb, "这一段要解决的问题（作者写的）", d.Purpose);
        Part(sb, "验收标准（作者写的）", d.Criteria);
        if (d.UnderstandingConfirmed) Part(sb, "作者确认过的写作思路", d.Understanding);
        Style(sb, style);
        var earlier = d.Comments.Where(c => c.Decision == ReviewComment.Reject).Select(c => $"- {c.Problem}（作者的理由：{c.Note ?? "没写"}）").Take(15).ToList();
        if (earlier.Count > 0) Part(sb, "作者之前没有采纳的意见（不要再提同样的）", string.Join("\n", earlier));
        Part(sb, "正文", d.Draft, MaxDraft);
        sb.Append("""
            ## 要求
            - 最多 8 条，按重要程度排。每条要具体：引用出问题的原句（逐字照抄正文里的一句或半句），说清哪里有问题，再给一个改法。
            - 不要泛泛地说“可以更好”。没有大问题就少提，宁缺毋滥。
            - severity：high 是不改就站不住或者跑题，medium 是明显影响阅读，low 是小毛病。
            - 只输出 JSON，不要别的文字：
            {"comments":[{"quote":"原句","problem":"问题","suggestion":"改法","severity":"high"}]}
            """);
        return sb.ToString();
    }

    /// <summary>第 4 步：只按作者采纳的意见改。</summary>
    public static string Revise(WritingDoc d, StyleCard style, IReadOnlyList<ReviewComment> accepted)
    {
        var sb = new StringBuilder("你是作者的写作搭档。下面是作者逐条看过、决定采纳的审稿意见。请只按这几条修改正文。\n\n");
        Part(sb, "这一段要解决的问题", d.Purpose);
        if (d.UnderstandingConfirmed) Part(sb, "作者确认过的写作思路", d.Understanding);
        Style(sb, style);
        var list = new StringBuilder();
        for (var i = 0; i < accepted.Count; i++)
        {
            var c = accepted[i];
            list.Append(i + 1).Append(". ");
            if (c.Quote is not null) list.Append("原句“").Append(c.Quote).Append("”：");
            list.Append(c.Problem);
            if (c.Suggestion is not null) list.Append(" 建议：").Append(c.Suggestion);
            if (c.Note is not null) list.Append(" 作者补充：").Append(c.Note);
            list.AppendLine();
        }
        Part(sb, "要改的地方（作者已采纳）", list.ToString());
        Part(sb, "正文", d.Draft, MaxDraft);
        sb.Append("""
            ## 要求
            - 只改和上面这几条有关的句子，其他地方一个字都不要动，包括标点和换行。
            - 不要加新的论点，不要编造数据和文献。
            - 输出改好的完整正文，不要解释、不要前言。
            """);
        return sb.ToString();
    }

    /// <summary>沉淀：从作者觉得写得好的参考段落里总结写法。</summary>
    public static string LearnStyle(string reference, StyleCard style)
    {
        var sb = new StringBuilder("作者觉得下面这段写得很好，想学它的写法。请总结出可以照着用的写作规则。\n\n");
        Part(sb, "参考段落", reference, MaxMaterial);
        if (style.Rules.Count > 0) Part(sb, "作者已经有的规则（不要重复）", string.Join("\n", style.Rules.Select(r => "- " + r.Text)));
        sb.Append("""
            ## 要求
            - 3 到 8 条，每条一句话，具体到能照着做，比如“先讲问题和代价，再讲方案”“每段第一句就是这段的结论”。
            - 只总结写法（结构、节奏、用词、怎么讲实验和贡献），不要总结内容。
            - 只输出 JSON：{"rules":["规则1","规则2"]}
            """);
        return sb.ToString();
    }

    // ---------- 读回答 ----------

    private static JsonObject ParseObject(string text, string what)
    {
        int start = text.IndexOf('{'), end = text.LastIndexOf('}');
        if (start < 0 || end <= start) throw new FormatException($"回答里没有找到{what}，要包含 JSON 内容");
        try
        {
            return JsonNode.Parse(text[start..(end + 1)], documentOptions: new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
                ?? throw new FormatException($"{what}的格式不对");
        }
        catch (JsonException ex) { throw new FormatException($"{what}的 JSON 格式不对", ex); }
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    public static (string Understanding, List<string> Questions) ParseUnderstanding(string text)
    {
        var o = ParseObject(text, "复述");
        var u = Str(o["understanding"]) ?? throw new FormatException("回答里没有 understanding（复述）");
        var qs = (o["questions"] as JsonArray ?? []).Select(Str).OfType<string>().Take(8).ToList();
        return (u, qs);
    }

    public static List<ReviewComment> ParseComments(string text)
    {
        var o = ParseObject(text, "审稿意见");
        if (o["comments"] is not JsonArray array) throw new FormatException("回答里没有 comments（审稿意见）");
        return ReadComments(array);
    }

    public static List<ReviewComment> ReadComments(JsonArray array) => array.OfType<JsonObject>().Take(20).Select(c => new ReviewComment
    {
        Quote = Str(c["quote"]), Problem = Str(c["problem"]) ?? "", Suggestion = Str(c["suggestion"]),
        Severity = Str(c["severity"])?.ToLowerInvariant() ?? "medium",
    }).Where(c => c.Problem.Length > 0).ToList();

    public static List<string> ParseRules(string text)
    {
        var o = ParseObject(text, "写作规则");
        return (o["rules"] as JsonArray ?? []).Select(Str).OfType<string>().Take(12).ToList();
    }

    /// <summary>正文：去掉 AI 偶尔加的代码块标记和“以下是……”开场白。</summary>
    public static string CleanDraft(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("```"))
        {
            var nl = t.IndexOf('\n');
            var end = t.LastIndexOf("```", StringComparison.Ordinal);
            if (nl > 0 && end > nl) t = t[(nl + 1)..end].Trim();
        }
        var lines = t.ReplaceLineEndings("\n").Split('\n').ToList();
        if (lines.Count > 1 && lines[0].TrimStart().StartsWith("以下是") && lines[0].TrimEnd().EndsWith('：') || lines.Count > 1 && lines[0].TrimEnd().EndsWith(':') && lines[0].StartsWith("Here", StringComparison.OrdinalIgnoreCase))
            lines.RemoveAt(0);
        return string.Join(Environment.NewLine, lines).Trim();
    }

    // ---------- 对比 ----------

    public enum DiffKind { Same, Added, Removed }

    /// <summary>
    /// 按句子对比两版正文（中文按“。！？；”和换行断句），让用户看清 AI 改了哪里。
    /// 句子太多时退化成整段对比。
    /// </summary>
    public static List<(DiffKind Kind, string Text)> Diff(string before, string after)
    {
        var a = Sentences(before);
        var b = Sentences(after);
        if ((long)a.Count * b.Count > 4_000_000) return [(DiffKind.Removed, before), (DiffKind.Added, after)];
        var lcs = new int[a.Count + 1, b.Count + 1];
        for (var i = a.Count - 1; i >= 0; i--)
            for (var j = b.Count - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        var result = new List<(DiffKind, string)>();
        int x = 0, y = 0;
        void Add(DiffKind k, string s)
        {
            if (result.Count > 0 && result[^1].Item1 == k) result[^1] = (k, result[^1].Item2 + s);
            else result.Add((k, s));
        }
        while (x < a.Count && y < b.Count)
        {
            if (a[x] == b[y]) { Add(DiffKind.Same, a[x]); x++; y++; }
            else if (lcs[x + 1, y] >= lcs[x, y + 1]) Add(DiffKind.Removed, a[x++]);
            else Add(DiffKind.Added, b[y++]);
        }
        while (x < a.Count) Add(DiffKind.Removed, a[x++]);
        while (y < b.Count) Add(DiffKind.Added, b[y++]);
        return result;
    }

    public static List<string> Sentences(string text)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        foreach (var ch in text.ReplaceLineEndings("\n"))
        {
            sb.Append(ch);
            if (ch is '。' or '！' or '？' or '；' or '\n' or '!' or '?' or ';')
            {
                list.Add(sb.ToString());
                sb.Clear();
            }
        }
        if (sb.Length > 0) list.Add(sb.ToString());
        return list;
    }
}
