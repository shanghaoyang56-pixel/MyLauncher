using System.Text.Json;

namespace Launcher.Core.Services;

/// <summary>浏览器书签里的一条。Folder 是所在的文件夹，用 / 隔开。</summary>
public sealed record Bookmark(string Name, string Url, string Folder);

/// <summary>
/// 读 Edge、Chrome 这类 Chromium 浏览器的书签文件（User Data\配置名\Bookmarks，是一个 JSON）。
/// 只读，不改浏览器的任何东西；只要 http 和 https 的网址，同一个网址只留一条。
/// </summary>
public static class BookmarkReader
{
    public sealed record Source(string Browser, string Profile, string Path);

    /// <summary>本机找得到的书签文件：Edge、Chrome、Brave，每个配置一份。</summary>
    public static IReadOnlyList<Source> Find(string? localAppData = null)
    {
        var root = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var browsers = new[] { ("Edge", @"Microsoft\Edge\User Data"), ("Chrome", @"Google\Chrome\User Data"), ("Brave", @"BraveSoftware\Brave-Browser\User Data") };
        var found = new List<Source>();
        foreach (var (name, sub) in browsers)
        {
            var dir = System.IO.Path.Combine(root, sub.Replace('\\', System.IO.Path.DirectorySeparatorChar));
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> profiles;
            try { profiles = Directory.GetDirectories(dir).Select(System.IO.Path.GetFileName).Where(p => p is "Default" || p!.StartsWith("Profile ", StringComparison.Ordinal))!; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var profile in profiles.OrderBy(p => p == "Default" ? "" : p, StringComparer.Ordinal))
            {
                var file = System.IO.Path.Combine(dir, profile!, "Bookmarks");
                if (File.Exists(file)) found.Add(new Source(name, profile == "Default" ? "默认" : profile!, file));
            }
        }
        return found;
    }

    public static IReadOnlyList<Bookmark> Read(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // 浏览器开着也能读
            using var reader = new StreamReader(fs);
            return Parse(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public static IReadOnlyList<Bookmark> Parse(string json)
    {
        var result = new List<Bookmark>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 128 });
            if (!doc.RootElement.TryGetProperty("roots", out var roots) || roots.ValueKind != JsonValueKind.Object) return result;
            foreach (var root in roots.EnumerateObject())
                if (root.Value.ValueKind == JsonValueKind.Object) Walk(root.Value, "", result, seen, 0);
        }
        catch (JsonException) { }
        return result;
    }

    private static void Walk(JsonElement node, string folder, List<Bookmark> result, HashSet<string> seen, int depth)
    {
        if (depth > 40 || result.Count >= 5000) return;
        var type = node.TryGetProperty("type", out var t) ? t.GetString() : null;
        var name = node.TryGetProperty("name", out var n) ? n.GetString()?.Trim() ?? "" : "";
        if (type == "url")
        {
            var url = node.TryGetProperty("url", out var u) ? u.GetString() : null;
            if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && seen.Add(uri.AbsoluteUri))
                result.Add(new Bookmark(name.Length > 0 ? name : uri.Host, uri.AbsoluteUri, folder));
            return;
        }
        if (!node.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array) return;
        // 书签栏、其他书签这几个根文件夹不写进路径
        var path = depth == 0 ? "" : folder.Length == 0 ? name : folder + "/" + name;
        foreach (var child in children.EnumerateArray()) Walk(child, path, result, seen, depth + 1);
    }
}
