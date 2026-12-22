using BetterClipboard.Windows.Diagnostics;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>
/// Windows lets few programs bring a window to the front, so harder tricks follow when the plain call fails: an empty input, then
/// sharing the input of the thread in front.
/// </summary>
public static class ForegroundHelper
{
    public static bool Activate(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd))
        {
            return false;
        }

        if (Headless.IsOn)
        {
            Headless.Foreground = hwnd;
            return true;
        }

        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SW_RESTORE);
        }

        if (IsForeground(hwnd) || (SetForegroundWindow(hwnd) && IsForeground(hwnd)))
        {
            return true;
        }

        KeyboardInput.SendNoOpMouseInput();
        if (SetForegroundWindow(hwnd) && IsForeground(hwnd))
        {
            return true;
        }

        nint foreground = Current();
        uint foregroundThread = foreground == 0 ? 0 : GetWindowThreadProcessId(foreground, out _);
        uint self = GetCurrentThreadId();
        if (foregroundThread != 0 && foregroundThread != self && AttachThreadInput(self, foregroundThread, true))
        {
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                // Always: two threads that share their input hang together.
                AttachThreadInput(self, foregroundThread, false);
            }
        }

        return IsForeground(hwnd);
    }

    public static async Task<bool> WaitForForegroundAsync(nint hwnd, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (IsForeground(hwnd))
            {
                return true;
            }

            await Task.Delay(15, cancellationToken).ConfigureAwait(false);
        }

        return IsForeground(hwnd);
    }

    /// <summary>A window's own menu in front counts as the window.</summary>
    public static bool IsForeground(nint hwnd)
    {
        nint foreground = Current();
        return foreground == hwnd || (foreground != 0 && GetAncestor(foreground, GA_ROOTOWNER) == hwnd);
    }

    public static bool IsAnotherWindowInForeground(nint hwnd)
    {
        nint foreground = Current();
        return foreground != 0 && foreground != hwnd && GetAncestor(foreground, GA_ROOTOWNER) != hwnd;
    }

    private static nint Current() => Headless.IsOn ? Headless.Foreground : GetForegroundWindow();
}
