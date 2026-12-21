using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

public sealed class DoubleClickTrackerTests
{
    private const long Interval = 500;

    [Fact]
    public void TwoClosePresses_AreADoubleClick()
    {
        var tracker = new DoubleClickTracker(6);

        Assert.False(tracker.Press(1000, 10, 10, Interval));
        Assert.True(tracker.Press(1300, 12, 11, Interval));
        Assert.False(tracker.Press(1400, 12, 11, Interval));
    }

    [Theory]
    [InlineData(1600, 10, 10)]
    [InlineData(1200, 30, 10)]
    public void SlowOrDistantPresses_AreNotADoubleClick(long second, double x, double y)
    {
        var tracker = new DoubleClickTracker(6);

        tracker.Press(1000, 10, 10, Interval);

        Assert.False(tracker.Press(second, x, y, Interval));
    }

    [Fact]
    public void DragThenClick_IsNotADoubleClick_ButTwoClicksAfterItAre()
    {
        var tracker = new DoubleClickTracker(6);

        tracker.Press(1000, 10, 10, Interval);
        tracker.Cancel();

        Assert.False(tracker.Press(1200, 10, 10, Interval));
        Assert.True(tracker.Press(1400, 10, 10, Interval));
    }
}
