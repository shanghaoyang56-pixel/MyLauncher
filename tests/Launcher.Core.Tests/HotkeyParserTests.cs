using Launcher.Core.Services;

namespace Launcher.Core.Tests;

public class HotkeyParserTests
{
    [Theory]
    [InlineData("Alt+Q", HotkeyModifiers.Alt, "Q")]
    [InlineData("alt + q", HotkeyModifiers.Alt, "Q")]
    [InlineData("Ctrl+Alt+C", HotkeyModifiers.Control | HotkeyModifiers.Alt, "C")]
    [InlineData("Win+Shift+1", HotkeyModifiers.Win | HotkeyModifiers.Shift, "D1")]
    [InlineData("Ctrl+Space", HotkeyModifiers.Control, "Space")]
    [InlineData("F9", HotkeyModifiers.None, "F9")]
    [InlineData("Alt+`", HotkeyModifiers.Alt, "OemTilde")]
    public void Parses(string text, HotkeyModifiers mods, string key)
    {
        Assert.True(HotkeyParser.TryParse(text, out var gesture, out var error), error);
        Assert.Equal(mods, gesture!.Modifiers);
        Assert.Equal(key, gesture.Key);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Q")]
    [InlineData("Alt")]
    [InlineData("Alt+Q+W")]
    [InlineData("Alt+Banana")]
    public void Rejects(string text)
    {
        Assert.False(HotkeyParser.TryParse(text, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void ToString_RoundTrips()
    {
        HotkeyParser.TryParse("ctrl+alt+5", out var gesture, out _);
        Assert.Equal("Ctrl+Alt+5", gesture!.ToString());
    }
}
