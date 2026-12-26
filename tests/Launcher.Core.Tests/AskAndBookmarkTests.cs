using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public class AskLinksTests
{
    private static Item Ai(string id, string url) => new() { Id = id, Name = id, Type = ItemTypes.AiWeb, Target = url };

    [Fact]
    public void SitesThatTakeAQuestionGetItInTheUrl()
    {
        Assert.Equal("https://claude.ai/new?q=%E4%BD%A0%E5%A5%BD%20a%26b", AskLinks.For(Ai("c", "https://claude.ai"), "你好 a&b").Url);
        Assert.False(AskLinks.For(Ai("c", "https://claude.ai"), "x").NeedsPaste);
        Assert.StartsWith("https://chatgpt.com/?q=", AskLinks.For(Ai("g", "https://chat.openai.com/"), "x").Url);
    }

    [Fact]
    public void OtherSitesOpenAndAskForPaste()
    {
        var t = AskLinks.For(Ai("d", "https://chat.deepseek.com"), "解释一下");
        Assert.Equal("https://chat.deepseek.com", t.Url);
        Assert.True(t.NeedsPaste);
        Assert.True(AskLinks.For(Ai("c", "https://claude.ai"), new string('长', 2000)).NeedsPaste); // 太长放不进网址
        Assert.False(AskLinks.For(Ai("d", "https://chat.deepseek.com"), "").NeedsPaste);     // 没问题就只是打开
    }

    [Theory]
    [InlineData("把下面的内容翻译成中文：\n{clipboard}", "hello", "把下面的内容翻译成中文：\nhello")]
    [InlineData("解释：{text}", "x", "解释：x")]
    [InlineData("润色一下", "原文", "润色一下\n\n原文")]
    [InlineData("", "原文", "原文")]
    public void FillsPrompt(string prompt, string text, string expected) => Assert.Equal(expected, AskLinks.Fill(prompt, text));

    [Fact]
    public void PicksSitesAndProvider()
    {
        var config = new LauncherConfig
        {
            Items =
            [
                Ai("chatgpt-web", "https://chatgpt.com"),
                new Item { Id = "kimi", Name = "Kimi", Type = ItemTypes.Url, Target = "https://www.kimi.com" },
                new Item { Id = "gh", Name = "GitHub", Type = ItemTypes.Url, Target = "https://github.com" },
                Ai("deepseek-web", "https://chat.deepseek.com"),
            ],
        };
        var sites = AskLinks.Sites(config, id => id == "deepseek-web" ? 5 : 0);
        Assert.Equal(["deepseek-web", "chatgpt-web", "kimi"], sites.Select(s => s.Id).ToArray());
        Assert.Equal("deepseek-web", AskLinks.SiteFor(new Item { Provider = "DeepSeek" }, sites)!.Id);
        Assert.Equal("deepseek-web", AskLinks.SiteFor(new Item { Provider = "nope" }, sites)!.Id);
        Assert.Null(AskLinks.SiteFor(new Item(), []));
    }
}

public sealed class BookmarkReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private const string Json = """
    { "roots": {
        "bookmark_bar": { "type": "folder", "name": "收藏夹栏", "children": [
          { "type": "url", "name": "GitHub", "url": "https://github.com/" },
          { "type": "folder", "name": "学习", "children": [
            { "type": "url", "name": "掘金", "url": "https://juejin.cn/" },
            { "type": "folder", "name": "论文", "children": [ { "type": "url", "name": "", "url": "https://arxiv.org/list/cs.AR" } ] }
          ] },
          { "type": "url", "name": "重复的 GitHub", "url": "https://github.com/" },
          { "type": "url", "name": "本地", "url": "file:///C:/a.html" },
          { "type": "url", "name": "脚本", "url": "javascript:alert(1)" }
        ] },
        "other": { "type": "folder", "name": "其他收藏夹", "children": [ { "type": "url", "name": "知乎", "url": "https://www.zhihu.com" } ] },
        "sync_transaction_version": "1"
    }, "version": 1 }
    """;

    [Fact]
    public void ReadsUrlsWithFoldersAndSkipsOthers()
    {
        var list = BookmarkReader.Parse(Json);
        Assert.Equal(["GitHub", "掘金", "arxiv.org", "知乎"], list.Select(b => b.Name).ToArray());
        Assert.Equal(["", "学习", "学习/论文", ""], list.Select(b => b.Folder).ToArray());
        Assert.Equal("https://www.zhihu.com/", list[3].Url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{oops")]
    [InlineData("""{"roots": 3}""")]
    public void BrokenFilesGiveNothing(string json) => Assert.Empty(BookmarkReader.Parse(json));

    [Fact]
    public void FindsProfilesOfEachBrowser()
    {
        var edge = Path.Combine(_dir, "Microsoft", "Edge", "User Data");
        foreach (var p in new[] { "Default", "Profile 2", "System Profile", "Guest Profile" })
        {
            Directory.CreateDirectory(Path.Combine(edge, p));
            File.WriteAllText(Path.Combine(edge, p, "Bookmarks"), Json);
        }
        var chrome = Path.Combine(_dir, "Google", "Chrome", "User Data", "Default");
        Directory.CreateDirectory(chrome);
        File.WriteAllText(Path.Combine(chrome, "Bookmarks"), Json);
        var found = BookmarkReader.Find(_dir);
        Assert.Equal(["Edge 默认", "Edge Profile 2", "Chrome 默认"], found.Select(f => f.Browser + " " + f.Profile).ToArray());
        Assert.Equal(4, BookmarkReader.Read(found[0].Path).Count);
        Assert.Empty(BookmarkReader.Read(Path.Combine(_dir, "missing")));
    }
}
