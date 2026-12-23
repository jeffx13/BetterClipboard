using BetterClipboard.Windows.Shell;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Tests;

public sealed class TrayIconTests
{
    private const uint Add = 0, Change = 1, Delete = 2, SetVersion = 4;
    private const uint HasPicture = 0x2, HasText = 0x10;

    private readonly List<uint> calls = [];
    private readonly List<string> looks = [];
    private readonly List<string> notifications = [];
    private Func<uint, int, bool> answer = (_, _) => true;

    [Fact]
    public void Icon_IsAddedAndRemoved()
    {
        using (NewIcon())
        {
            Assert.Equal([Add, SetVersion], calls);
        }

        Assert.Equal([Add, SetVersion, Delete], calls);
    }

    [Fact]
    public void Icon_ThatWindowsAddedLate_IsNotAddedTwice()
    {
        answer = (command, _) => command != Add;
        using (NewIcon())
        {
            Assert.Equal([Add, Change, SetVersion], calls);
        }
    }

    /// <summary>With another scaling, Windows asks for the icon anew while it is there.</summary>
    [Fact]
    public void Look_ChangesWithItsPicture_AlsoWhenTheIconIsThere()
    {
        using var icon = NewIcon();
        icon.Show("no such paused file.ico", "Paused");
        Sync(icon);
        Assert.Equal(["Paused"], looks);

        answer = (command, _) => command != Add;
        Send(icon, RegisterWindowMessage("TaskbarCreated"), 0, 0);
        Assert.Equal(["Paused", "Paused"], looks);
    }

    /// <summary>At sign-in, Explorer can be slower than the app.</summary>
    [Fact]
    public void Icon_WaitsForExplorer_WithItsNotification()
    {
        var ready = new ManualResetEventSlim();
        answer = (command, _) => ready.IsSet;
        using var icon = NewIcon();
        icon.ShowNotification("Title", "Text");
        Sync(icon);
        Assert.Empty(notifications);

        ready.Set();
        Assert.True(SpinWait.SpinUntil(() => { lock (calls) { return notifications.Count > 0; } }, TimeSpan.FromSeconds(30)));
        Assert.Equal(["Title: Text"], notifications);
        int adds = calls.Count(command => command == Add);
        Send(icon, WM_TIMER, 0xBAD, 0);
        Assert.Equal(adds, calls.Count(command => command == Add));
    }

    [Fact]
    public void Notification_RunsItsActionOnce_AndGoesWithTheIcon()
    {
        int clicks = 0;
        using (var icon = NewIcon())
        {
            icon.ShowNotification("Title", new string('x', 300), () => clicks++);
            Sync(icon);
            Assert.Equal(["Title: " + new string('x', 255)], notifications);
            Send(icon, TrayIcon.CallbackMessage, 0, (nint)TrayIcon.NIN_BALLOONUSERCLICK);
            Send(icon, TrayIcon.CallbackMessage, 0, (nint)TrayIcon.NIN_BALLOONUSERCLICK);
            Assert.Equal(1, clicks);
        }

        Assert.Equal([Change, Delete], calls.TakeLast(2));
        Assert.Equal(string.Empty, notifications[^1]);
    }

    [Fact]
    public void Clicks_OpenThePanel()
    {
        using var icon = NewIcon();
        int opened = 0;
        icon.Invoked += (_, _) => opened++;
        Send(icon, TrayIcon.CallbackMessage, 0, (nint)TrayIcon.NIN_SELECT);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void Close_IsAsked_AndLeavesTheWindow()
    {
        using var icon = NewIcon();
        int asked = 0;
        icon.CloseRequested += (_, _) => asked++;

        Assert.Equal(1, Send(icon, WM_QUERYENDSESSION, 0, 0));
        Assert.Equal(0, Send(icon, WM_ENDSESSION, 0, 0));
        Assert.Equal(0, asked);
        Assert.Equal(0, Send(icon, WM_ENDSESSION, 1, 0));
        Assert.Equal(0, Send(icon, WM_CLOSE, 0, 0));
        Assert.Equal(2, asked);
        Assert.NotEqual(0, TrayIcon.FindWindowOf(Environment.ProcessId));
    }

    private TrayIcon NewIcon() => new("no such file.ico", "Tooltip", Notify, TimeSpan.FromMilliseconds(20));

    private unsafe bool Notify(uint command, NOTIFYICONDATAW data)
    {
        lock (calls)
        {
            calls.Add(command);
            bool accepted = answer(command, calls.Count);
            if (accepted && command == Change && (data.uFlags & HasPicture) != 0)
            {
                looks.Add(new string(data.szTip));
            }

            if (accepted && command == Change && (data.uFlags & HasText) != 0)
            {
                string title = new(data.szInfoTitle);
                notifications.Add(title.Length == 0 ? string.Empty : $"{title}: {new string(data.szInfo)}");
            }

            return accepted;
        }
    }

    /// <summary>Everything asked of the icon before has been done when this returns: it is posted, and a sent message would overtake it.</summary>
    private static void Sync(TrayIcon icon)
    {
        using var reached = new ManualResetEventSlim();
        void Reach(object? sender, EventArgs e) => reached.Set();
        icon.Invoked += Reach;
        PostMessage(TrayIcon.FindWindowOf(Environment.ProcessId), TrayIcon.CallbackMessage, 0, (nint)TrayIcon.NIN_SELECT);
        Assert.True(reached.Wait(TimeSpan.FromSeconds(30)));
        icon.Invoked -= Reach;
    }

    private static nint Send(TrayIcon icon, uint message, nint wParam, nint lParam)
    {
        Assert.NotNull(icon);
        return Send(TrayIcon.FindWindowOf(Environment.ProcessId), message, wParam, lParam);
    }

    internal static nint Send(nint window, uint message, nint wParam, nint lParam)
    {
        Assert.NotEqual(0, SendMessageTimeout(window, message, wParam, lParam, 0, 30_000, out nint result));
        return result;
    }
}
