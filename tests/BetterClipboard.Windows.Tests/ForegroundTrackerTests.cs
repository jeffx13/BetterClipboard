using BetterClipboard.Windows.Input;

namespace BetterClipboard.Windows.Tests;

/// <summary>Its reports are not tested: they come only when another app's window comes to the front.</summary>
public sealed class ForegroundTrackerTests
{
    [Theory]
    [InlineData("Shell_TrayWnd", true)]
    [InlineData("shell_traywnd", true)]
    [InlineData("Shell_SecondaryTrayWnd", true)]
    [InlineData("NotifyIconOverflowWindow", true)]
    [InlineData("TopLevelWindowForOverflowXamlIsland", true)]
    [InlineData("Windows.UI.Core.CoreWindow", true)]
    [InlineData("XamlExplorerHostIslandWindow", true)]
    [InlineData("MultitaskingViewFrame", true)]
    [InlineData("TaskSwitcherWnd", true)]
    [InlineData("TaskListThumbnailWnd", true)]
    [InlineData("ForegroundStaging", true)]
    [InlineData("Notepad", false)]
    [InlineData("CASCADIA_HOSTING_WINDOW_CLASS", false)]
    [InlineData("Chrome_WidgetWin_1", false)]
    [InlineData("ApplicationFrameWindow", false)]
    [InlineData("CabinetWClass", false)]
    [InlineData("Progman", false)]
    [InlineData("WorkerW", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ShellSurfaces_AreNotPasteTargets(string? className, bool expected) =>
        Assert.Equal(expected, ForegroundTracker.IsShellSurface(className));

    [Fact]
    public void Hook_StartsAndStopsRepeatedly()
    {
        int reports = 0;
        using var tracker = new ForegroundTracker(_ => reports++);
        Assert.False(tracker.IsRunning);

        for (int round = 0; round < 3; round++)
        {
            Assert.True(tracker.Start());
            Assert.True(tracker.IsRunning);
            Assert.True(tracker.Start());
            tracker.Stop();
            Assert.False(tracker.IsRunning);
            tracker.Stop();
        }

        tracker.Dispose();
        Assert.False(tracker.IsRunning);

        // This thread pumps no messages, so nothing can have been reported.
        Assert.Equal(0, reports);
    }

    [Fact]
    public void ForWindow_NamesTheTarget()
    {
        var none = ForegroundContext.ForWindow(0);
        Assert.Equal(0, none.TargetWindow);
        Assert.Equal(0u, none.TargetProcessId);
        Assert.Null(none.Caret);

        // A window that closed meanwhile keeps its handle: the paste then finds it gone and says so, as for any target.
        var gone = ForegroundContext.ForWindow(0x7FFFFFF1);
        Assert.Equal(0x7FFFFFF1, gone.TargetWindow);
        Assert.Null(gone.Caret);
    }
}
