using System.Text;
using Launcher.Core.Models;

namespace Launcher.Core.Services;

/// <summary>界面上“添加快捷方式”用：根据填写的目标猜类型、生成不重复的 id。</summary>
public static class ItemFactory
{
    private static readonly string[] AiHosts =
    [
        "chatgpt.com", "chat.openai.com", "claude.ai", "chat.deepseek.com", "kimi.com", "kimi.moonshot.cn",
        "doubao.com", "gemini.google.com", "qianwen.com", "tongyi.aliyun.com", "yiyan.baidu.com",
        "chatglm.cn", "yuanbao.tencent.com", "perplexity.ai", "grok.com",
    ];

    public static bool IsAiHost(string host)
    {
        host = host.ToLowerInvariant();
        return AiHosts.Any(h => host == h || host.EndsWith("." + h));
    }

    /// <summary>根据目标猜类型：网址→url（AI 网站→ai-web），文件夹→folder，exe/lnk/bat→app，其他→file。</summary>
    public static string InferType(string target)
    {
        var t = target.Trim();
        if (Uri.TryCreate(t, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return IsAiHost(uri.Host) ? ItemTypes.AiWeb : ItemTypes.Url;
        }

        var expanded = LaunchService.Expand(t) ?? t;
        if (Directory.Exists(expanded)) return ItemTypes.Folder;

        var ext = Path.GetExtension(expanded).ToLowerInvariant();
        if (ext is ".ps1" or ".py") return ItemTypes.Script;
        return ext is ".exe" or ".lnk" or ".bat" or ".cmd" or ".appref-ms" ? ItemTypes.App : ItemTypes.File;
    }

    /// <summary>没填名字时取一个：网址取域名主体，路径取文件名（去掉扩展名）。</summary>
    public static string SuggestName(string target)
    {
        var t = target.Trim();
        if (Uri.TryCreate(t, UriKind.Absolute, out var uri) && uri.Host.Length > 0)
        {
            var parts = uri.Host.Split('.');
            var main = parts.Length >= 2 ? parts[^2] : parts[0];
            if (main is "com" or "co" or "www" && parts.Length >= 3) main = parts[^3];
            return main.Length > 0 ? char.ToUpperInvariant(main[0]) + main[1..] : uri.Host;
        }
        // 按 \ 和 / 都切一下，这样在非 Windows 上测试时也能取到文件名
        var trimmed = t.TrimEnd('\\', '/');
        var file = trimmed[(trimmed.LastIndexOfAny(['\\', '/']) + 1)..];
        var dot = file.LastIndexOf('.');
        var name = dot > 0 ? file[..dot] : file;
        return string.IsNullOrEmpty(name) ? t : name;
    }

    /// <summary>由名字生成 id，和已有 id 重复时加数字后缀。</summary>
    public static string NewId(string name, IEnumerable<string> existingIds)
    {
        var existing = new HashSet<string>(existingIds, StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var baseId = sb.ToString().Trim('-');
        if (baseId.Length == 0) baseId = "item"; // 纯中文名字

        var id = baseId;
        for (var n = 2; existing.Contains(id); n++) id = $"{baseId}-{n}";
        return id;
    }

    /// <summary>新建一个条目；name 为空时自动取名，type 为空时自动判断。</summary>
    public static Item Create(LauncherConfig config, string target, string? name, string? group, string? type)
    {
        var finalName = string.IsNullOrWhiteSpace(name) ? SuggestName(target) : name.Trim();
        var finalGroup = config.Groups.Any(g => g.Id == group) ? group! : (config.Groups.FirstOrDefault()?.Id ?? "custom");
        return new Item
        {
            Id = NewId(finalName, config.Items.Select(i => i.Id)),
            Name = finalName,
            Group = finalGroup,
            Type = string.IsNullOrWhiteSpace(type) ? InferType(target) : type.Trim().ToLowerInvariant(),
            Target = target.Trim(),
        };
    }
}
