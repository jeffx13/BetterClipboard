using BetterClipboard.Core.Diagnostics;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>
/// The text cursor as accessibility reports it, for programs that draw their own: Chromium and everything built on it, Firefox, the
/// classic console. Asking this way does not switch on Chromium's web accessibility, as UI Automation does. Windows Terminal and
/// WinUI boxes report none.
/// </summary>
public static class AccessibleCaret
{
    /// <summary>The first question to a process takes longest, up to about 150 ms.</summary>
    public static readonly TimeSpan DefaultDeadline = TimeSpan.FromMilliseconds(250);

    private static int busy;

    internal static bool IsBusy => Volatile.Read(ref busy) != 0;

    /// <summary>
    /// One question at a time: while an earlier one still waits, that program does not answer. Blocks the caller without handling
    /// its messages, so never on the thread of the keyboard hook.
    /// </summary>
    public static ScreenRect? Read(nint window, ScreenRect within, TimeSpan deadline)
    {
        if (window == 0 || within.Width <= 0 || within.Height <= 0 || Interlocked.Exchange(ref busy, 1) != 0)
        {
            return null;
        }

        ScreenRect? found = null;
        var done = new ManualResetEvent(false);
        new Thread(() =>
        {
            try
            {
                found = Query(window, within);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Asking a window for its text cursor failed: {ex.Message}");
            }
            finally
            {
                Volatile.Write(ref busy, 0);
                done.Set();
            }
        })
        { IsBackground = true, Name = "Text cursor" }.Start();

        // Not WaitOne: .NET's waits handle messages on the UI thread.
        bool answered = WaitForSingleObject(done.SafeWaitHandle.DangerousGetHandle(), (uint)deadline.TotalMilliseconds) == WAIT_OBJECT_0;
        GC.KeepAlive(done);
        if (!answered)
        {
            AppLog.Info($"A window did not tell its text cursor within {deadline.TotalMilliseconds:0} ms, so the panel opens next to the mouse.");
        }

        return answered ? found : null;
    }

    /// <summary>
    /// The flag "invisible" does not count: Firefox and the console set it on their real cursor. Chromium hides its own by making
    /// it 0 wide. Checked arithmetic: huge numbers must not wrap into something that fits.
    /// </summary>
    /// <returns>Null when it is no text cursor.</returns>
    internal static ScreenRect? Accept(int left, int top, int width, int height, ScreenRect within)
    {
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        long right = (long)left + width;
        long bottom = (long)top + height;
        if (right > int.MaxValue || bottom > int.MaxValue)
        {
            return null;
        }

        var caret = new ScreenRect(left, top, (int)right, (int)bottom);
        return caret.Intersects(within) ? caret : null;
    }

    private static ScreenRect? Query(nint window, ScreenRect within) =>
        Locate(window) is { } report ? Accept(report.Left, report.Top, report.Width, report.Height, within) : null;

    internal static unsafe (int Left, int Top, int Width, int Height)? Locate(nint window)
    {
        // Its own, without messages: another kind would handle messages while it waits.
        int init = CoInitializeEx(0, COINIT_MULTITHREADED);
        try
        {
            if (AccessibleObjectFromWindow(window, OBJID_CARET, in IID_IAccessible, out nint accessible) < 0 || accessible == 0)
            {
                return null;
            }

            // Only two methods are needed of an interface the generated wrappers cannot take.
            nint* vtable = *(nint**)accessible;
            try
            {
                int left = 0, top = 0, width = 0, height = 0;
                var accLocation = (delegate* unmanaged[Stdcall]<nint, int*, int*, int*, int*, VARIANT_I4, int>)vtable[IAccessibleAccLocationSlot];
                int hr = accLocation(accessible, &left, &top, &width, &height, VARIANT_I4.ChildSelf);
                return hr < 0 ? null : (left, top, width, height);
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<nint, uint>)vtable[IUnknownReleaseSlot])(accessible);
            }
        }
        finally
        {
            if (init >= 0)
            {
                CoUninitialize();
            }
        }
    }
}
