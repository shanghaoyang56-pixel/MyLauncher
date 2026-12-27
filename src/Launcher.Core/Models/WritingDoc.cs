namespace Launcher.Core.Models;

/// <summary>写作的几个阶段。每一步都由用户点头才往下走。</summary>
public static class WritingStages
{
    /// <summary>对齐理解：用户写问题和验收标准，AI 复述、追问，用户确认理解对了。</summary>
    public const string Understand = "understand";
    /// <summary>起稿：AI 照风格卡起草，用户可以直接改。</summary>
    public const string Draft = "draft";
    /// <summary>审稿：几个 AI 当审稿人列意见，用户逐条采纳，AI 只按采纳的改。</summary>
    public const string Review = "review";
    /// <summary>写完了。</summary>
    public const string Done = "done";

    public static string Name(string stage) => stage switch
    {
        Understand => "对齐理解", Draft => "起稿", Review => "审稿", Done => "写完了", _ => stage,
    };
}

/// <summary>
/// 写作台里的一篇文稿（通常是论文的一节、一段）。流程数据存在 writing\docs\{id}.json，
/// 正文同时写成 Markdown 放在用户选的文件夹里（可以是 Obsidian 库），在外面改了，回来会用外面的版本。
/// </summary>
public sealed class WritingDoc
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Stage { get; set; } = WritingStages.Understand;

    /// <summary>这一段要解决什么问题、要说清什么。用户自己写，不能粘贴。</summary>
    public string? Purpose { get; set; }
    /// <summary>写成什么样算合格（验收标准）。用户自己写，不能粘贴。</summary>
    public string? Criteria { get; set; }
    /// <summary>素材：笔记、要引用的结论、参考段落。可以粘贴。</summary>
    public string? Material { get; set; }

    /// <summary>AI 用自己的话复述的理解。</summary>
    public string? Understanding { get; set; }
    /// <summary>AI 的追问和用户的回答。</summary>
    public List<WritingQuestion> Questions { get; set; } = [];
    /// <summary>复述、追问来回了几轮。</summary>
    public int UnderstandRounds { get; set; }
    /// <summary>用户确认“它理解对了”的时间。没确认不能起稿。</summary>
    public DateTime? UnderstandingConfirmedAt { get; set; }

    /// <summary>正文。</summary>
    public string Draft { get; set; } = "";

    /// <summary>审稿意见，按轮次排。</summary>
    public List<ReviewComment> Comments { get; set; } = [];
    public int ReviewRound { get; set; }

    /// <summary>AI 改正文之前的版本，最近的在最后，用来对比和撤回。</summary>
    public List<DraftVersion> Versions { get; set; } = [];

    /// <summary>“停一下”时用户写的一句话：现在写到哪、为什么这样写。</summary>
    public List<WritingBreak> Breaks { get; set; } = [];

    /// <summary>对应的任务（显示在今日计划里）。</summary>
    public string? TaskId { get; set; }
    /// <summary>Markdown 文件的完整路径。</summary>
    public string? File { get; set; }
    /// <summary>上次由写作台写出 Markdown 的时间（文件的修改时间）。文件比这个新，说明在外面改过。</summary>
    public DateTime? FileWrittenUtc { get; set; }

    public DateTime Created { get; set; }
    public DateTime Updated { get; set; }

    public bool UnderstandingConfirmed => UnderstandingConfirmedAt is not null;
    public int PendingComments => Comments.Count(c => c.Decision is null);
}

public sealed class WritingQuestion
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Answer { get; set; }
    public int Round { get; set; }
}

/// <summary>一条审稿意见。采纳不采纳只有用户能定。</summary>
public sealed class ReviewComment
{
    public string Id { get; set; } = "";
    public int Round { get; set; }
    /// <summary>谁提的：审稿人的名字，比如“DeepSeek”“Claude Code”。</summary>
    public string Reviewer { get; set; } = "";
    /// <summary>正文里有问题的那一句（原文引用，可以没有）。</summary>
    public string? Quote { get; set; }
    public string Problem { get; set; } = "";
    public string? Suggestion { get; set; }
    /// <summary>high / medium / low。</summary>
    public string Severity { get; set; } = "medium";
    /// <summary>accept / reject，null 是还没定。</summary>
    public string? Decision { get; set; }
    /// <summary>用户采纳时补的一句话（怎么改），或者不采纳的理由。</summary>
    public string? Note { get; set; }
    /// <summary>已经按这条改过正文了。</summary>
    public bool Applied { get; set; }

    public const string Accept = "accept", Reject = "reject";
}

public sealed class DraftVersion
{
    public DateTime At { get; set; }
    /// <summary>为什么有这个版本：AI 起稿、按意见修改等。</summary>
    public string Reason { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class WritingBreak
{
    public DateTime At { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>写作风格卡：你认可的写法。起稿、审稿、修改都会带上。</summary>
public sealed class StyleCard
{
    public List<StyleRule> Rules { get; set; } = [];
}

public sealed class StyleRule
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>从哪来的：mine（自己写的）、review（审稿意见）、reference（参考论文）。</summary>
    public string Source { get; set; } = "mine";
    public DateTime Created { get; set; }
    /// <summary>上次确认“还要”的时间。很久没确认的会列出来让用户决定删不删。</summary>
    public DateTime Confirmed { get; set; }
}
