using System.Text.Json.Nodes;
using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public class SearchUrlBuilderTests
{
    [Theory]
    [InlineData("存内计算", "bing", "https://www.bing.com/search?q=%E5%AD%98%E5%86%85%E8%AE%A1%E7%AE%97")]
    [InlineData("wpf webview2", "baidu", "https://www.baidu.com/s?wd=wpf%20webview2")]
    [InlineData("a&b", "google", "https://www.google.com/search?q=a%26b")]
    [InlineData("hello", "unknown", "https://www.bing.com/search?q=hello")]
    public void BuildsEngineUrl(string q, string engine, string expected) =>
        Assert.Equal(expected, SearchUrlBuilder.Build(q, engine));

    [Theory]
    [InlineData("github.com", "https://github.com/")]
    [InlineData("juejin.cn/post/1", "https://juejin.cn/post/1")]
    [InlineData("https://claude.ai", "https://claude.ai/")]
    public void UrlLikeInputOpensDirectly(string q, string expected) =>
        Assert.Equal(expected, SearchUrlBuilder.Build(q, "bing"));

    [Theory]
    [InlineData("1.5")]          // 数字不是域名
    [InlineData("v1.0 release")]
    [InlineData("知乎.com")]
    public void NotUrlsGoToSearch(string q) =>
        Assert.StartsWith("https://www.bing.com/search?q=", SearchUrlBuilder.Build(q, "bing"));

    [Fact]
    public void EmptyQueryReturnsNull() => Assert.Null(SearchUrlBuilder.Build("   ", "bing"));
}

public class FaviconResolverTests
{
    private static readonly Uri Page = new("https://www.example.com/path/index.html");

    [Fact]
    public void PrefersAppleTouchIconThenLargestIcon()
    {
        const string html = """
            <link rel="icon" href="/favicon-16.png" sizes="16x16">
            <link rel='icon' href='/favicon-32.png' sizes='32x32'>
            <LINK REL="apple-touch-icon" HREF="/apple.png">
            <link rel="stylesheet" href="/a.css">
            """;
        var list = FaviconResolver.FindCandidates(html, Page).Select(u => u.AbsolutePath).ToList();
        Assert.Equal(["/apple.png", "/favicon-32.png", "/favicon-16.png", "/favicon.ico"], list);
    }

    [Fact]
    public void ResolvesRelativeAndProtocolRelativeUrls()
    {
        const string html = """<link rel="shortcut icon" href="img/i.ico"><link rel="icon" href="//cdn.example.com/x.png" sizes="64x64">""";
        var list = FaviconResolver.FindCandidates(html, Page).Select(u => u.AbsoluteUri).ToList();
        Assert.Equal("https://cdn.example.com/x.png", list[0]);
        Assert.Contains("https://www.example.com/path/img/i.ico", list);
    }

    [Fact]
    public void IgnoresDataUrisAndFallsBackToFaviconIco()
    {
        var list = FaviconResolver.FindCandidates("""<link rel="icon" href="data:image/png;base64,AAA">""", Page);
        Assert.Equal("https://www.example.com/favicon.ico", Assert.Single(list).AbsoluteUri);
    }

    [Fact]
    public void NullHtmlStillGivesFallback() =>
        Assert.Single(FaviconResolver.FindCandidates(null, Page));
}

public class ItemFactoryTests
{
    [Theory]
    [InlineData("https://claude.ai/new", ItemTypes.AiWeb)]
    [InlineData("https://www.kimi.com", ItemTypes.AiWeb)]
    [InlineData("https://www.bilibili.com", ItemTypes.Url)]
    [InlineData(@"D:\Apps\WeChat\WeChat.exe", ItemTypes.App)]
    [InlineData(@"C:\Users\me\Desktop\微信.lnk", ItemTypes.App)]
    [InlineData(@"D:\docs\简历.pdf", ItemTypes.File)]
    public void InfersType(string target, string expected) =>
        Assert.Equal(expected, ItemFactory.InferType(target));

    [Fact]
    public void ExistingDirectoryIsFolder() =>
        Assert.Equal(ItemTypes.Folder, ItemFactory.InferType(Path.GetTempPath()));

    [Theory]
    [InlineData("https://www.bilibili.com", "Bilibili")]
    [InlineData("https://github.com/x/y", "Github")]
    [InlineData("https://www.bbc.co.uk", "Bbc")]
    [InlineData(@"D:\Apps\Snipaste\Snipaste.exe", "Snipaste")]
    public void SuggestsName(string target, string expected) =>
        Assert.Equal(expected, ItemFactory.SuggestName(target));

    [Fact]
    public void NewIdIsUniqueAndAscii()
    {
        Assert.Equal("vs-code", ItemFactory.NewId("VS Code", []));
        Assert.Equal("vs-code-2", ItemFactory.NewId("VS Code", ["vs-code"]));
        Assert.Equal("item-3", ItemFactory.NewId("微信", ["item", "item-2"]));
    }

    [Fact]
    public void CreatePutsItemInRequestedGroupOrFirstGroup()
    {
        var config = ConfigService.Parse(DefaultConfig.Json).Config;
        var a = ItemFactory.Create(config, "https://www.zhihu.com/hot", "", "web", null);
        Assert.Equal("web", a.Group);
        Assert.Equal("Zhihu", a.Name);
        Assert.Equal(ItemTypes.Url, a.Type);

        var b = ItemFactory.Create(config, "https://x.com", "X", "no-such-group", null);
        Assert.Equal("home", b.Group);
    }
}

public class ConfigSaveTests
{
    [Fact]
    public void SaveRoundTripsAndKeepsUnknownFields()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mylauncher-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new ConfigService(dir);
            Directory.CreateDirectory(dir);
            File.WriteAllText(service.ConfigPath, """
                {
                  "settings": { "columns": 9, "myOwnSetting": "keep" },
                  "groups": [ { "id": "home", "name": "首页常用", "pinnedItems": ["a"] } ],
                  "items": [ { "id": "a", "group": "home", "name": "A", "type": "url", "target": "https://a.com", "note": "keep me" } ],
                  "extraTop": [1, 2]
                }
                """);
            var config = service.Load().Config;
            config.Items.Add(new Item { Id = "b", Group = "home", Name = "微信", Type = "app", Target = @"D:\WeChat\WeChat.exe" });
            service.Save(config);

            var text = File.ReadAllText(service.ConfigPath);
            Assert.Contains("\"myOwnSetting\": \"keep\"", text);
            Assert.Contains("\"note\": \"keep me\"", text);
            Assert.Contains("\"extraTop\"", text);
            Assert.Contains("微信", text);              // 中文不被转义
            Assert.DoesNotContain("\"provider\": null", text); // 空字段不写

            var again = service.Load().Config;
            Assert.Equal(2, again.Items.Count);
            Assert.Equal(9, again.Settings.Columns);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

public class WidgetStoreTests
{
    [Fact]
    public void LoadsDefaultsThenSavesAndReloads()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mylauncher-widgets-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WidgetStore(dir);
            var data = store.Load();
            Assert.NotNull(data["todos"]);

            data["todos"]!.AsArray().Add(new JsonObject { ["id"] = "x", ["text"] = "写论文", ["done"] = false });
            Assert.True(store.TrySave(data, out _));
            var again = new WidgetStore(dir).Load();
            Assert.Contains(again["todos"]!.AsArray(), t => (string?)t!["text"] == "写论文");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void RejectsNonObjectAndCorruptFileFallsBack()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mylauncher-widgets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new WidgetStore(dir);
            Assert.False(store.TrySave(new JsonArray(), out var error));
            Assert.NotNull(error);

            File.WriteAllText(store.FilePath, "{ broken");
            Assert.NotNull(store.Load()["anniversary"]);
            Assert.True(File.Exists(store.FilePath + ".bad"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

public class MigrationTests
{
    [Fact]
    public void Version1ConfigIsUpgradedAndSaved()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mylauncher-mig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var service = new ConfigService(dir);
            File.WriteAllText(service.ConfigPath, """
                { "version": 1, "settings": { "iconSize": 48 }, "groups": [ { "id": "home", "name": "首页" } ], "items": [] }
                """);
            var config = service.Load().Config;
            Assert.Equal(56, config.Settings.IconSize);
            Assert.Equal(ConfigService.CurrentVersion, config.Version);
            Assert.Contains($"\"version\": {ConfigService.CurrentVersion}", File.ReadAllText(service.ConfigPath));
            Assert.Equal(960, config.Settings.WindowWidth); // 旧配置没有窗口大小，用默认值
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Version2FullScreenIconsShrinkToSmallWindowSize()
    {
        var config = ConfigService.Parse("""{ "version": 2, "settings": { "iconSize": 64 }, "groups": [ { "id": "g", "name": "G" } ] }""").Config;
        Assert.True(ConfigService.Migrate(config));
        Assert.Equal(56, config.Settings.IconSize);
    }

    [Fact]
    public void WindowSizeIsClamped()
    {
        var config = ConfigService.Parse("""{ "settings": { "windowWidth": 100, "windowHeight": 99999 }, "groups": [ { "id": "g", "name": "G" } ] }""").Config;
        Assert.Equal(ConfigService.MinWindowWidth, config.Settings.WindowWidth);
        Assert.Equal(ConfigService.MaxWindowHeight, config.Settings.WindowHeight);
    }

    [Fact]
    public void DefaultMountainsBecomePaperButOwnChoicesStay()
    {
        static LauncherConfig Parse(string settings) =>
            ConfigService.Parse($$"""{ "version": 3, "settings": {{settings}}, "groups": [ { "id": "g", "name": "G" } ] }""").Config;

        var plain = Parse("""{ "scene": "auto" }""");
        Assert.True(ConfigService.Migrate(plain));
        Assert.Equal("paper", plain.Settings.Scene);

        var fixedDusk = Parse("""{ "scene": "dusk" }""");
        ConfigService.Migrate(fixedDusk);
        Assert.Equal("dusk", fixedDusk.Settings.Scene);

        var withPicture = Parse("""{ "scene": "auto", "wallpaper": "wallpapers/a.jpg" }""");
        ConfigService.Migrate(withPicture);
        Assert.Equal("auto", withPicture.Settings.Scene);

        Assert.Equal("paper", ConfigService.Parse(DefaultConfig.Json).Config.Settings.Scene);
        Assert.Equal("paper", Parse("""{ "scene": "weird" }""").Settings.Scene);
    }

    [Fact]
    public void Version3IconSizeIsLeftAlone()
    {
        var config = ConfigService.Parse("""{ "version": 3, "settings": { "iconSize": 64 }, "groups": [ { "id": "g", "name": "G" } ] }""").Config;
        ConfigService.Migrate(config);
        Assert.Equal(64, config.Settings.IconSize);
    }

    [Fact]
    public void CustomIconSizeIsKept()
    {
        var config = ConfigService.Parse("""{ "version": 1, "settings": { "iconSize": 72 }, "groups": [ { "id": "g", "name": "G" } ] }""").Config;
        Assert.True(ConfigService.Migrate(config));
        Assert.Equal(72, config.Settings.IconSize);
        Assert.False(ConfigService.Migrate(config));
    }

    [Fact]
    public void Version5TurnsOnPlansAndPutsWorkspacesFirst()
    {
        var r = ConfigService.Parse("""
        { "version": 4, "settings": { "aiPlans": false, "clipboardHistory": true, "searchEngine": "baidu" },
          "groups": [ { "id": "home", "name": "首页", "pinnedItems": ["a", "w"] } ],
          "items": [ { "id": "a", "group": "home", "name": "A", "type": "url", "target": "https://a.example.com" },
                     { "id": "w", "group": "home", "name": "写论文", "type": "workspace", "members": ["a"] } ] }
        """);
        var c = r.Config;
        Assert.True(ConfigService.Migrate(c));
        Assert.True(c.Settings.AiPlans);
        Assert.Equal(["w", "a"], c.Items.Select(i => i.Id).ToArray());
        Assert.Equal(["w", "a"], c.Groups[0].PinnedItems);
        var json = ConfigService.ToJson(c);
        Assert.DoesNotContain("clipboardHistory", json);
        Assert.DoesNotContain("searchEngine", json);
    }
}
