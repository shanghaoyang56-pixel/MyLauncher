namespace Launcher.Core.Models;

/// <summary>一个能分派步骤的 AI。config.json 的 assistants 可以新增，或用相同 id 覆盖内置的。</summary>
public sealed class Assistant
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>网页 AI：填网址，由用户粘贴提示词和回答。</summary>
    public string? Url { get; set; }

    /// <summary>命令行 AI：只读方式运行的命令，提示词从标准输入传入，回答从标准输出读。</summary>
    public string? Command { get; set; }

    /// <summary>允许改文件时用的命令。不填就表示这个 AI 不能改文件。</summary>
    public string? EditCommand { get; set; }

    /// <summary>在终端里打开时运行的命令。</summary>
    public string? Terminal { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsCli => !string.IsNullOrWhiteSpace(Command);

    public static readonly IReadOnlyList<Assistant> BuiltIn =
    [
        new()
        {
            Id = "claude-code", Name = "Claude Code", Terminal = "claude",
            // 只读：禁用写文件的工具，其他需要授权的操作一律拒绝
            Command = "claude -p --permission-mode dontAsk --disallowedTools \"Edit,Write,NotebookEdit\"",
            EditCommand = "claude -p --permission-mode acceptEdits",
        },
        new()
        {
            Id = "codex", Name = "Codex", Terminal = "codex",
            Command = "codex exec --skip-git-repo-check --sandbox read-only -",
            EditCommand = "codex exec --skip-git-repo-check --sandbox workspace-write -",
        },
        new() { Id = "deepseek", Name = "DeepSeek", Url = "https://chat.deepseek.com" },
        new() { Id = "chatgpt", Name = "ChatGPT", Url = "https://chatgpt.com" },
        new() { Id = "claude", Name = "Claude 网页版", Url = "https://claude.ai/new" },
        new() { Id = "gemini", Name = "Gemini", Url = "https://gemini.google.com/app" },
        new() { Id = "kimi", Name = "Kimi", Url = "https://www.kimi.com" },
        new() { Id = "doubao", Name = "豆包", Url = "https://www.doubao.com/chat" },
    ];

    public static IReadOnlyList<Assistant> For(LauncherConfig config)
    {
        var mine = (config.Assistants ?? []).Where(a => !string.IsNullOrWhiteSpace(a.Id) && (a.IsCli || !string.IsNullOrWhiteSpace(a.Url))).ToList();
        foreach (var a in mine) if (string.IsNullOrWhiteSpace(a.Name)) a.Name = a.Id;
        return BuiltIn.Select(b => mine.Find(m => m.Id == b.Id) ?? b).Concat(mine.Where(m => BuiltIn.All(b => b.Id != m.Id))).ToList();
    }
}

/// <summary>起草计划用的轻量模型，任何兼容 OpenAI 的接口都行。对应 config.json 的 aiProviders 第一项。</summary>
public sealed class AiProvider
{
    public string Id { get; set; } = "deepseek";
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string Model { get; set; } = "deepseek-flash";

    /// <summary>密钥不写在配置里，加密后存在 secrets 文件夹，这里是文件名。</summary>
    public string SecretRef { get; set; } = "deepseek";
}
