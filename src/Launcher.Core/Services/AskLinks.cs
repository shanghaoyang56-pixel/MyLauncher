using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>
/// Alt+W 快速提问：把选中的文字（或预设提示词套上文字）交给 AI 网页。
/// 支持在网址里带问题的网站（Claude、ChatGPT、Perplexity）直接打开就是问题；
/// 其他网站先把问题复制好，打开后按 Ctrl+V 发送。
/// </summary>
public static class AskLinks
{
    /// <summary>网址里能带的问题长度，太长时也改成复制。</summary>
    public const int MaxUrlChars = 4000;

    public sealed record Target(Item Item, string Url, bool NeedsPaste);

    /// <summary>把一个 AI 网站条目和问题拼成要打开的网址。</summary>
    public static Target For(Item ai, string question)
    {
        var baseUrl = ai.Target ?? "";
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var u)) return new(ai, baseUrl, true);
        var host = u.Host.ToLowerInvariant();
        var q = Uri.EscapeDataString(question);
        string? direct = host switch
        {
            "claude.ai" or "www.claude.ai" => "https://claude.ai/new?q=" + q,
            "chatgpt.com" or "www.chatgpt.com" or "chat.openai.com" => "https://chatgpt.com/?q=" + q,
            "perplexity.ai" or "www.perplexity.ai" => "https://www.perplexity.ai/search?q=" + q,
            _ => null,
        };
        if (question.Length == 0) return new(ai, baseUrl, false);
        return direct is not null && direct.Length <= MaxUrlChars ? new(ai, direct, false) : new(ai, baseUrl, true);
    }

    /// <summary>可以拿来提问的条目：ai-web，或者网址是 AI 网站的 url 条目。常用的在前。</summary>
    public static IReadOnlyList<Item> Sites(LauncherConfig config, Func<string, double>? usage = null) =>
        config.Items.Where(i => i.Type == ItemTypes.AiWeb ||
                                i.Type == ItemTypes.Url && Uri.TryCreate(i.Target, UriKind.Absolute, out var u) && ItemFactory.IsAiHost(u.Host))
            .Select((i, n) => (i, n)).OrderByDescending(x => usage?.Invoke(x.i.Id) ?? 0).ThenBy(x => x.n).Select(x => x.i).ToList();

    /// <summary>预设提示词（ai-prompt 条目）套上文字。提示词里写 {text} 或 {clipboard}，没写就把文字接在后面。</summary>
    public static string Fill(string? prompt, string text)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return text;
        if (prompt.Contains("{text}") || prompt.Contains("{clipboard}")) return prompt.Replace("{text}", text).Replace("{clipboard}", text);
        return text.Length == 0 ? prompt : prompt.TrimEnd() + "\n\n" + text;
    }

    /// <summary>预设提示词交给哪个网站：provider 写了 deepseek 就找 id、名字或网址里带 deepseek 的，找不到用第一个。</summary>
    public static Item? SiteFor(Item prompt, IReadOnlyList<Item> sites)
    {
        if (sites.Count == 0) return null;
        var p = prompt.Provider?.Trim();
        if (string.IsNullOrEmpty(p)) return sites[0];
        return sites.FirstOrDefault(s => s.Id.Contains(p, StringComparison.OrdinalIgnoreCase) || s.Name.Contains(p, StringComparison.OrdinalIgnoreCase) ||
                                         (s.Target ?? "").Contains(p, StringComparison.OrdinalIgnoreCase)) ?? sites[0];
    }
}
