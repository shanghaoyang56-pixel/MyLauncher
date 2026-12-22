namespace Launcher.Core.Services;

/// <summary>搜索框回车时拼出搜索引擎的网址。</summary>
public static class SearchUrlBuilder
{
    private static readonly Dictionary<string, string> Engines = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bing"] = "https://www.bing.com/search?q=",
        ["baidu"] = "https://www.baidu.com/s?wd=",
        ["google"] = "https://www.google.com/search?q=",
    };

    public static IReadOnlyCollection<string> KnownEngines => Engines.Keys;

    public static bool IsKnownEngine(string? engine) => engine is not null && Engines.ContainsKey(engine);

    /// <summary>
    /// 输入本身像网址（带 http(s):// 或形如 github.com/xxx）就直接打开，否则交给搜索引擎。
    /// 返回 null 表示输入是空的。
    /// </summary>
    public static string? Build(string? query, string? engine)
    {
        var q = query?.Trim();
        if (string.IsNullOrEmpty(q)) return null;

        if (LooksLikeUrl(q, out var url)) return url;

        var prefix = Engines.TryGetValue(engine ?? "", out var p) ? p : Engines["bing"];
        return prefix + Uri.EscapeDataString(q);
    }

    private static bool LooksLikeUrl(string q, out string url)
    {
        url = "";
        if (q.Contains(' ')) return false;

        if (Uri.TryCreate(q, UriKind.Absolute, out var abs) &&
            (abs.Scheme == Uri.UriSchemeHttp || abs.Scheme == Uri.UriSchemeHttps))
        {
            url = abs.AbsoluteUri;
            return true;
        }

        // github.com、juejin.cn/post/1 这种：有点号、点号后是字母、没有中文
        var host = q.Split('/', 2)[0];
        var lastDot = host.LastIndexOf('.');
        if (lastDot <= 0 || lastDot == host.Length - 1) return false;
        var tld = host[(lastDot + 1)..];
        if (!tld.All(char.IsAsciiLetter) || tld.Length < 2) return false;
        if (!host.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or ':')) return false;

        if (Uri.TryCreate("https://" + q, UriKind.Absolute, out var guessed))
        {
            url = guessed.AbsoluteUri;
            return true;
        }
        return false;
    }
}
