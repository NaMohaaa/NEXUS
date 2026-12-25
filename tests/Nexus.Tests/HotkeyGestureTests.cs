using Nexus.Core.Model;

namespace Nexus.Tests;

public class HotkeyGestureTests
{
    [Theory]
    [InlineData("Alt+Space", "Alt+Space")]
    [InlineData("ctrl + shift + k", "Ctrl+Shift+K")]
    [InlineData("Win+Alt+F12", "Win+Alt+F12")]
    [InlineData("F9", "F9")]
    [InlineData("Ctrl+`", "Ctrl+`")]
    public void Round_trips(string text, string expected)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var g));
        Assert.Equal(expected, g.ToString());
        Assert.True(HotkeyGesture.TryParse(g.ToString(), out var again));
        Assert.Equal(g, again);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Alt")]
    [InlineData("K")]
    [InlineData("Shift+K")]
    [InlineData("Ctrl+K+L")]
    [InlineData("Ctrl+F99")]
    [InlineData("Ctrl+Banana")]
    public void Rejects_unusable(string text) => Assert.False(HotkeyGesture.TryParse(text, out _));
}
