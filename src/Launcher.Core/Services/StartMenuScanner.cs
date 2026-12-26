namespace Launcher.Core.Services;

/// <summary>开始菜单里的一个程序：快捷方式的名字和路径。</summary>
public sealed record StartMenuEntry(string Name, string Path);

/// <summary>
/// 扫开始菜单文件夹里的快捷方式，装了的软件不用手动添加就能搜到。
/// 只读文件名，不打开快捷方式；卸载程序、帮助文档这类跳过，同名的只留一个。
/// </summary>
public static class StartMenuScanner
{
    private static readonly string[] Extensions = [".lnk", ".url", ".appref-ms"];
    private static readonly string[] Skip = ["uninstall", "uninst", "卸载", "readme", "release notes", "license", "帮助文档", "documentation"];

    /// <summary>当前用户的开始菜单排在前面，同名时留它的。</summary>
    public static IReadOnlyList<string> DefaultRoots() =>
    [
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
    ];

    public static IReadOnlyList<StartMenuEntry> Scan(IEnumerable<string> roots, int limit = 2000)
    {
        var result = new List<StartMenuEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (!Extensions.Contains(System.IO.Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;
                var name = System.IO.Path.GetFileNameWithoutExtension(file).Trim();
                if (name.Length == 0 || Skip.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase))) continue;
                if (!seen.Add(name)) continue;
                result.Add(new StartMenuEntry(name, file));
                if (result.Count >= limit) return result;
            }
        }
        return result;
    }
}
