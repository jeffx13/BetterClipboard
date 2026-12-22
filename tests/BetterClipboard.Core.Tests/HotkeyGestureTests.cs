using BetterClipboard.Core.Input;
using BetterClipboard.Core.Settings;

namespace BetterClipboard.Core.Tests;

public sealed class HotkeyGestureTests
{
    [Fact]
    public void EveryKey_IsReadBackFromItsText()
    {
        for (uint key = 0; key <= 0xFF; key++)
        {
            var gesture = new HotkeyGesture(HotkeyModifiers.Win | HotkeyModifiers.Shift, key);
            bool usable = HotkeyGesture.KindOf(key) != HotkeyKeyKind.Unusable;
            Assert.True(usable == HotkeyGesture.TryParse(gesture.ToString(), out var again), $"{key:X2} as {gesture}");
            Assert.Equal(usable ? gesture : default, again);
        }
    }

    [Theory]
    [InlineData("win + v", "Win+V", 0x56)]
    [InlineData("Shift+Alt+Ctrl+f12", "Ctrl+Alt+Shift+F12", 0x7B)]
    [InlineData("Ctrl+`", "Ctrl+`", 0xC0)]
    [InlineData("F9", "F9", 0x78)]
    [InlineData("PrintScreen", "PrintScreen", 0x2C)]
    [InlineData("Win+Tab", "Win+Tab", 0x09)]
    [InlineData("Ctrl+0x97", "Ctrl+0x97", 0x97)]
    public void Text_HasOneOrderOfTheKeys(string text, string standard, uint key)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var gesture));
        Assert.Equal(standard, gesture.ToString());
        Assert.Equal(key, gesture.VirtualKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Ctrl+K")]
    [InlineData("Hyper+K")]
    [InlineData("Ctrl+NoSuchKey")]
    [InlineData("Ctrl+Shift")]
    [InlineData("F25")]
    public void Text_ThatNamesNoKeys_IsRefused(string? text) => Assert.False(HotkeyGesture.TryParseChord(text, out _));

    /// <summary>In the panel these are allowed; as a shortcut they would take the keys from every program.</summary>
    [Theory]
    [InlineData("K")]
    [InlineData("Shift+K")]
    [InlineData("Num5")]
    [InlineData("Tab")]
    [InlineData("Shift+Insert")]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+V")]
    [InlineData("Ctrl+Insert")]
    [InlineData("Ctrl+Alt+Delete")]
    [InlineData("Win+L")]
    [InlineData("Alt+Tab")]
    [InlineData("Ctrl+Shift+Esc")]
    [InlineData("Alt+F4")]
    public void Keys_ThatOtherProgramsNeed_AreNoShortcut(string text)
    {
        Assert.True(HotkeyGesture.TryParseChord(text, out var gesture));
        Assert.NotNull(HotkeyGesture.Problem(gesture.Modifiers, gesture.VirtualKey));
        Assert.False(HotkeyGesture.TryParse(text, out _));
    }

    [Fact]
    public void Settings_KeepAShortcutOfEveryKind()
    {
        string[] keys = ["Win+V", "Ctrl+Shift+V", "Pause", "MediaPlayPause", "Alt+Insert"];
        Assert.Equal(keys, new AppSettings().WithOpenHotkeys(keys).Normalize().OpenHotkeys);
    }
}
