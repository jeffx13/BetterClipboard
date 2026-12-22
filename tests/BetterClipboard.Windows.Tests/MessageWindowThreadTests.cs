using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Tests;

public sealed class MessageWindowThreadTests
{
    [Fact]
    public async Task Close_FromOutside_LeavesTheWindowToDispose()
    {
        using var thread = new MessageWindowThread("BC-TEST close", messageOnly: false);
        Assert.Equal(0, TrayIconTests.Send(thread.Handle, WM_CLOSE, 0, 0));
        Assert.True(IsWindow(thread.Handle));
        Assert.Equal(42, await thread.InvokeAsync(() => 42));
    }

    [Fact]
    public async Task Close_AfterAFailingHandler_LeavesTheWindowToo()
    {
        using var thread = new MessageWindowThread("BC-TEST close", messageOnly: false);
        thread.MessageHandler = FailOnClose;
        Assert.Equal(0, TrayIconTests.Send(thread.Handle, WM_CLOSE, 0, 0));
        Assert.True(IsWindow(thread.Handle));
        Assert.Equal(7, await thread.InvokeAsync(() => 7));
    }

    private static nint? FailOnClose(uint message, nint wParam, nint lParam) =>
        message == WM_CLOSE ? throw new InvalidOperationException("BC-TEST handler failure") : null;

    [Fact]
    public void Dispose_StillEndsTheWindow()
    {
        var thread = new MessageWindowThread("BC-TEST close", messageOnly: false);
        nint handle = thread.Handle;
        thread.Dispose();
        Assert.False(IsWindow(handle));
    }
}
