using BetterClipboard.Windows.Input;

namespace BetterClipboard.Windows.Tests;

/// <summary>Reads only: no layout is loaded or added.</summary>
public sealed class KeyboardLayoutsTests
{
    [Fact]
    public void Installed_RoundTripsTheirOwnKeys()
    {
        var layouts = KeyboardLayouts.Installed();
        Assert.NotEmpty(layouts);
        foreach (var layout in layouts)
        {
            foreach (char c in "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")
            {
                // Only keys reached with nothing but Shift: this test cannot press AltGr or a layout's own modifiers for sure.
                if (layout.KeyOf(c) is { Shift: 0 or 1 } key)
                {
                    Assert.Equal(c.ToString(), layout.TextOf(key));
                }
            }
        }
    }

    [Fact]
    public void SearchAlternates_NeverTheSearch()
    {
        var readings = KeyboardLayouts.SearchAlternates("akuo");
        Assert.DoesNotContain("akuo", readings);
        if (KeyboardLayouts.Installed().Count < 2)
        {
            Assert.Empty(readings);
        }

        Assert.Empty(KeyboardLayouts.SearchAlternates("   "));
        Assert.Empty(KeyboardLayouts.SearchAlternates(null));
    }

    [Theory]
    [InlineData(0x200, 20)]
    [InlineData(0x100, 10)]
    [InlineData(0x400, 10)] // closed meanwhile
    public void Typing_IsTheLayoutOfTheFocusWindow(int focus, int expected)
    {
        var threads = new Dictionary<nint, uint> { [0x100] = 10, [0x200] = 20 };
        Assert.Equal((nint)expected, KeyboardLayouts.Typing(0x100, _ => focus, window => threads.GetValueOrDefault(window), thread => (nint)thread));
    }

    [Fact]
    public void Typing_WithNothingInFront_IsTheOwnLayout() =>
        Assert.Equal(0, KeyboardLayouts.Typing(0, _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), thread => (nint)thread));
}
