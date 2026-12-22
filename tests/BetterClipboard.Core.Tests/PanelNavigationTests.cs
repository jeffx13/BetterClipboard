using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

public sealed class PanelNavigationTests
{
    [Theory]
    [InlineData(1, 5, true, false, 2)]
    [InlineData(4, 5, true, false, 0)]
    [InlineData(0, 5, false, false, 4)]
    [InlineData(4, 5, true, true, 4)]
    [InlineData(0, 5, false, true, 0)]
    [InlineData(-1, 5, true, false, 0)]
    [InlineData(-1, 5, false, false, 4)]
    [InlineData(99, 5, false, true, 4)]
    [InlineData(0, 1, true, false, 0)]
    [InlineData(0, 0, true, false, -1)]
    public void CycleTab_GoesAround_ButAHeldKeyStopsAtTheEnd(int current, int count, bool forward, bool isRepeat, int expected) =>
        Assert.Equal(expected, PanelNavigation.CycleTab(current, count, forward, isRepeat));

    [Theory]
    [InlineData("PPPcc", true, 3)]
    [InlineData("ccc", true, 0)]
    [InlineData("PP", true, 0)]
    [InlineData("", true, -1)]
    [InlineData("PPc", false, 0)]
    [InlineData("cPc", true, 0)]
    [InlineData("PcPc", true, 0)]
    public void ArmedRow_IsTheNewestCopy(string rows, bool pinnedFirst, int expected) =>
        Assert.Equal(expected, PanelNavigation.ArmedRow([.. rows], row => row == 'P', pinnedFirst));
}
