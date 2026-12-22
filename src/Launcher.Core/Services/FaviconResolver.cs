using System.Text.RegularExpressions;

namespace Launcher.Core.Services;

/// <summary>
/// 从网页 HTML 里找图标地址，按清晰度排序：apple-touch-icon（通常 180px）、
/// 带 sizes 的 icon（大的优先）、普通 icon，最后兜底 /favicon.ico。
/// 只负责解析，不联网，方便测试。
/// </summary>
public static partial class FaviconResolver
{
    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex LinkTag();

    [GeneratedRegex(@"\b(?<name>rel|href|sizes)\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))", RegexOptions.IgnoreCase)]
    private static partial Regex Attribute();

    public static IReadOnlyList<Uri> FindCandidates(string? html, Uri pageUri)
    {
        var found = new List<(Uri Uri, int Score)>();

        foreach (Match tag in LinkTag().Matches(html ?? ""))
        {
            string? rel = null, href = null, sizes = null;
            foreach (Match a in Attribute().Matches(tag.Value))
            {
                var v = System.Net.WebUtility.HtmlDecode(a.Groups["v"].Value.Trim());
                switch (a.Groups["name"].Value.ToLowerInvariant())
                {
                    case "rel": rel = v.ToLowerInvariant(); break;
                    case "href": href = v; break;
                    case "sizes": sizes = v.ToLowerInvariant(); break;
                }
            }
            if (rel is null || string.IsNullOrWhiteSpace(href)) continue;

            var rels = rel.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int score;
            if (rels.Contains("apple-touch-icon") || rels.Contains("apple-touch-icon-precomposed")) score = 1000;
            else if (rels.Contains("icon")) score = 100;
            else continue;

            score += LargestSize(sizes);
            if (href.Split('?')[0].EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) continue; // 原生界面画不了 SVG，找位图

            if (href.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            if (Uri.TryCreate(pageUri, href, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                found.Add((uri, score));
        }

        var ordered = found.OrderByDescending(f => f.Score).Select(f => f.Uri).Distinct().ToList();
        var fallback = new Uri(pageUri, "/favicon.ico");
        if (!ordered.Contains(fallback)) ordered.Add(fallback);
        return ordered;
    }

    private static int LargestSize(string? sizes)
    {
        if (string.IsNullOrEmpty(sizes)) return 0;
        if (sizes == "any") return 512;
        var best = 0;
        foreach (var part in sizes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var xy = part.Split('x');
            if (xy.Length == 2 && int.TryParse(xy[0], out var w)) best = Math.Max(best, Math.Min(w, 512));
        }
        return best;
    }
}
