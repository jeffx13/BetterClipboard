using System.Diagnostics;
using System.Runtime.InteropServices;
using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Tests;

public sealed class AccessibleCaretTests
{
    private const uint WM_GETOBJECT = 0x003D;

    private const int OBJID_CLIENT = -4;

    private const uint MoveQuietly = 0x0004 | 0x0010;

    /// <summary>Edge's window when these carets were measured.</summary>
    private static readonly ScreenRect EdgeWindow = new(17, 10, 1053, 835);

    private static readonly ScreenRect Everywhere = new(-10_000, -10_000, 10_000, 10_000);

    [Theory]
    [MemberData(nameof(Reports))]
    public void Accept_TakesOnlyACaretWithASizeOnTheWindow(int left, int top, int width, int height, bool accepted)
    {
        var caret = AccessibleCaret.Accept(left, top, width, height, EdgeWindow);
        if (accepted)
        {
            Assert.Equal(new ScreenRect(left, top, left + width, top + height), caret);
        }
        else
        {
            Assert.Null(caret);
        }
    }

    public static TheoryData<int, int, int, int, bool> Reports => new()
    {
        { 185, 210, 1, 24, true },              // Edge, a textarea
        { 246, 59, 1, 20, true },               // Edge, its address bar
        { 185, 210, 0, 24, false },             // Edge with no text field focused: hidden, 0 wide
        { 0, 0, 0, 0, false },                  // oleacc's object for a window without a caret
        { 177, 210, 1, 24, true },              // Firefox (flagged invisible, but real)
        { 478, 141, 8, 16, true },              // the classic console's cursor cell
        { 185, 210, -1, 24, false },            // a negative size
        { 185, 210, 1, 0, false },              // no height
        { 1500, 800, 1, 24, false },            // off the window: a stale caret elsewhere
        { 1053, 400, 1, 24, false },            // just past the window's right edge
        { 1052, 400, 1, 24, true },             // its last column
        { int.MaxValue - 5, 0, 10, 10, false }, // overflow
        { 0, int.MaxValue - 5, 10, 10, false },
    };

    [Fact]
    public void Accept_NegativeCoordinates_OnALeftMonitor() =>
        Assert.Equal(new ScreenRect(-1500, 300, -1499, 320), AccessibleCaret.Accept(-1500, 300, 1, 20, new ScreenRect(-1920, 6, 0, 1038)));

    [Fact]
    public async Task Read_ReportsWhatTheWindowAnswers()
    {
        using var window = await AnsweringWindowAsync();
        window.Answer = false;
        Assert.Equal<(int, int, int, int)?>((0, 0, 0, 0), AccessibleCaret.Locate(window.Thread.Handle));
        Assert.Null(AccessibleCaret.Read(window.Thread.Handle, Everywhere, TimeSpan.FromSeconds(30)));

        window.Answer = true;
        Assert.Equal<(int, int, int, int)?>((100, 100, 300, 200), AccessibleCaret.Locate(window.Thread.Handle));
        Assert.Equal(new ScreenRect(100, 100, 400, 300), AccessibleCaret.Read(window.Thread.Handle, Everywhere, TimeSpan.FromSeconds(30)));

        // The same report with bounds of a window elsewhere: a stale caret, none.
        Assert.Null(AccessibleCaret.Read(window.Thread.Handle, new ScreenRect(1000, 1000, 1400, 1300), TimeSpan.FromSeconds(30)));
        Assert.Null(AccessibleCaret.Read(0, Everywhere, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task Read_AWindowThatDoesNotAnswer_GivesUpAtTheDeadline()
    {
        using var window = await AnsweringWindowAsync();
        using var gate = new ManualResetEventSlim(false);
        using var blocked = new ManualResetEventSlim(false);

        // The window's thread waits inside a message instead of pumping: WM_GETOBJECT cannot reach it.
        window.Thread.Post(() =>
        {
            blocked.Set();
            gate.Wait(TimeSpan.FromSeconds(90));
        });
        Assert.True(blocked.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        try
        {
            var watch = Stopwatch.StartNew();
            Assert.Null(AccessibleCaret.Read(window.Thread.Handle, Everywhere, TimeSpan.FromMilliseconds(150)));
            Assert.InRange(watch.ElapsedMilliseconds, 140, 20_000);
            Assert.True(AccessibleCaret.IsBusy);

            watch.Restart();
            Assert.Null(AccessibleCaret.Read(window.Thread.Handle, Everywhere, TimeSpan.FromSeconds(30)));
            Assert.InRange(watch.ElapsedMilliseconds, 0, 20_000);
        }
        finally
        {
            gate.Set();
        }

        // The lookup left behind finishes once the thread answers, and frees the gate for the next one.
        Assert.True(SpinWait.SpinUntil(() => !AccessibleCaret.IsBusy, TimeSpan.FromSeconds(30)));
        Assert.Equal(new ScreenRect(100, 100, 400, 300), AccessibleCaret.Read(window.Thread.Handle, Everywhere, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task WithAccessibleCaret_AsksOnlyWhatCaptureRecorded()
    {
        using var window = await AnsweringWindowAsync();
        var cursor = new ScreenPoint(5, 5);
        var query = new AccessibleCaretQuery(window.Thread.Handle, Everywhere);

        // A Win32 caret was found: the query is never made.
        var withCaret = new ForegroundContext(window.Thread.Handle, 1, new ScreenRect(1, 2, 3, 4), cursor) { CaretQuery = query };
        Assert.Same(withCaret, withCaret.WithAccessibleCaret(TimeSpan.FromSeconds(30)));

        // Nothing recorded: a context from the tray, Start or Search, a window of this process.
        var nothing = new ForegroundContext(window.Thread.Handle, 1, null, cursor);
        Assert.Same(nothing, nothing.WithAccessibleCaret(TimeSpan.FromSeconds(30)));

        var asked = new ForegroundContext(window.Thread.Handle, 1, null, cursor) { CaretQuery = query };
        var found = asked.WithAccessibleCaret(TimeSpan.FromSeconds(30));
        Assert.Equal(new ScreenRect(100, 100, 400, 300), found.Caret);
        Assert.Null(found.CaretQuery);
        Assert.Equal(cursor, found.Cursor);
        Assert.Same(found, found.WithAccessibleCaret(TimeSpan.FromSeconds(30)));

        window.Answer = false;
        var none = asked.WithAccessibleCaret(TimeSpan.FromSeconds(30));
        Assert.Null(none.Caret);
        Assert.Null(none.CaretQuery);
        Assert.Same(none, none.WithAccessibleCaret(TimeSpan.FromSeconds(30)));
    }

    private static async Task<AnsweringWindow> AnsweringWindowAsync()
    {
        var window = new AnsweringWindow(new MessageWindowThread("Accessible caret test", messageOnly: false));
        window.Thread.MessageHandler = window.OnMessage;
        await window.Thread.InvokeAsync(() =>
        {
            // LresultFromObject needs COM on this thread, and the thread ends with the window.
            Assert.True(CoInitializeEx(0, COINIT_MULTITHREADED) >= 0);
            Assert.True(SetWindowPos(window.Thread.Handle, 0, 100, 100, 300, 200, MoveQuietly));
        });
        return window;
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("oleacc.dll")]
    private static extern int CreateStdAccessibleObject(nint hwnd, int idObject, ref Guid riid, out nint ppvObject);

    [DllImport("oleacc.dll")]
    private static extern nint LresultFromObject(ref Guid riid, nint wParam, nint punk);

    private sealed class AnsweringWindow(MessageWindowThread thread) : IDisposable
    {
        public MessageWindowThread Thread { get; } = thread;

        private volatile bool answer = true;

        public bool Answer
        {
            get => answer;
            set => answer = value;
        }

        public nint? OnMessage(uint msg, nint wParam, nint lParam)
        {
            if (msg != WM_GETOBJECT || unchecked((uint)lParam) != OBJID_CARET || !Answer)
            {
                return null;
            }

            Guid iid = IID_IAccessible;
            if (CreateStdAccessibleObject(Thread.Handle, OBJID_CLIENT, ref iid, out nint client) < 0 || client == 0)
            {
                return null;
            }

            try
            {
                return LresultFromObject(ref iid, wParam, client);
            }
            finally
            {
                Marshal.Release(client);
            }
        }

        public void Dispose() => Thread.Dispose();
    }
}
