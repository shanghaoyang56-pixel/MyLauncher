using Launcher.Core.Models;
using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public class ConfigServiceTests
{
    [Fact]
    public void DefaultConfig_ParsesWithSixGroupsAndNoWarnings()
    {
        var result = ConfigService.Parse(DefaultConfig.Json);

        Assert.Empty(result.Warnings);
        Assert.Equal(["home", "ai", "work", "web", "tools", "custom"], result.Config.Groups.Select(g => g.Id));
        Assert.Equal("Alt+Q", result.Config.Settings.Hotkeys.TogglePanel);
        Assert.Equal(8, result.Config.Settings.Columns);
        Assert.Single(result.Config.AiProviders);
    }

    [Fact]
    public void BallSettingsDefaultOffAndRoundTrip()
    {
        var c = ConfigService.Parse(DefaultConfig.Json).Config;
        Assert.False(c.Settings.Ball.AlwaysShow);
        Assert.False(c.Settings.Sticky.InBall);
        c.Settings.Ball.AlwaysShow = true;
        c.Settings.Ball.X = 1800;
        c.Settings.Sticky.InBall = true;
        var back = ConfigService.Parse(ConfigService.ToJson(c)).Config;
        Assert.True(back.Settings.Ball.AlwaysShow);
        Assert.Equal(1800, back.Settings.Ball.X);
        Assert.True(back.Settings.Sticky.InBall);
        // 老配置没有 ball 这一项也能读
        var old = ConfigService.Parse(DefaultConfig.Json.Replace("\"settings\": {", "\"settings\": { \"ball\": null,")).Config;
        Assert.NotNull(old.Settings.Ball);
    }

    [Fact]
    public void Load_CreatesDefaultConfigWhenMissing_ThenReadsIt()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mylauncher-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new ConfigService(dir);
            var first = service.Load();
            Assert.True(first.CreatedDefault);
            Assert.True(File.Exists(service.ConfigPath));
            Assert.DoesNotContain(Directory.GetFiles(dir), f => f.EndsWith(".tmp"));

            var second = service.Load();
            Assert.False(second.CreatedDefault);
            Assert.Equal(first.Config.Items.Count, second.Config.Items.Count);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Parse_AllowsCommentsAndTrailingCommas()
    {
        const string json = """
        {
          // 注释
          "groups": [ { "id": "home", "name": "首页常用" }, ],
          "items": [ { "id": "a", "group": "home", "name": "A", "type": "URL", "target": "https://a.com" }, ],
        }
        """;
        var result = ConfigService.Parse(json);
        Assert.Equal("url", result.Config.Items[0].Type); // 类型统一转小写
    }

    [Fact]
    public void Parse_BadJson_ThrowsWithLineNumber()
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigService.Parse("{\n  \"groups\": [ \n  oops \n]}"));
        Assert.Contains("第", ex.Message);
    }

    [Fact]
    public void Parse_FixesDuplicateIdsAndUnknownGroups()
    {
        const string json = """
        {
          "groups": [ { "id": "home", "name": "首页" }, { "id": "custom", "name": "自定义" }, { "id": "home", "name": "重复" } ],
          "items": [
            { "id": "a", "group": "home", "name": "A", "type": "url", "target": "https://a.com" },
            { "id": "a", "group": "home", "name": "A2", "type": "url", "target": "https://a2.com" },
            { "id": "b", "group": "nowhere", "name": "B", "type": "url", "target": "https://b.com" }
          ]
        }
        """;
        var result = ConfigService.Parse(json);

        Assert.Equal(2, result.Config.Groups.Count);
        Assert.Equal(2, result.Config.Items.Count);
        Assert.Equal("custom", result.Config.Items.Single(i => i.Id == "b").Group);
        Assert.Equal(3, result.Warnings.Count);
    }

    [Fact]
    public void ItemsForGroup_PinnedFirstThenOwnItems_NoDuplicates()
    {
        var config = ConfigService.Parse(DefaultConfig.Json).Config;
        config.Items.Add(new Item { Id = "own", Group = "home", Name = "Own", Type = "url", Target = "https://x.com" });
        config.Groups[0].PinnedItems!.Add("own"); // 既钉住又属于首页，只出现一次

        var ids = ConfigService.ItemsForGroup(config, "home").Select(i => i.Id).ToList();

        Assert.Equal(["chatgpt-web", "claude-web", "deepseek-web", "kimi-web", "github", "bili", "vscode", "downloads", "own"], ids);
    }

    [Fact]
    public void UnknownFields_ArePreserved()
    {
        var config = ConfigService.Parse("""{ "groups": [ { "id": "g", "name": "G" } ], "futureField": 42 }""").Config;
        Assert.NotNull(config.Extra);
        Assert.True(config.Extra!.ContainsKey("futureField"));
    }
}
