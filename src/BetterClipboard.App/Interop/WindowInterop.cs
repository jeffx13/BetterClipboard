using System.Runtime.InteropServices;
using BetterClipboard.Windows.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace BetterClipboard.App.Interop;

internal static partial class WindowInterop
{
    private const uint DWMWA_TRANSITIONS_FORCEDISABLED = 3;
    private const uint DWMWA_CLOAK = 13;
    private const uint DWMWA_CLOAKED = 14;
    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;
    private const int GWL_EXSTYLE = -20;
    private const int GWLP_HWNDPARENT = -8;
    private const long WS_EX_TOPMOST = 0x00000008;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_NOACTIVATE = 0x08000000;
    private const nint HWND_TOPMOST = -1;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;

    /// <summary>Read from the window itself: OverlappedPresenter.IsAlwaysOnTop goes on answering what it was set to.</summary>
    public static bool IsTopmost(nint hwnd) => (GetWindowLongPtr(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;

    /// <summary>Raises it above other topmost windows, too, so only when it is not topmost: another one may be the user's choice.</summary>
    public static bool MakeTopmost(nint hwnd) => SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    /// <summary>A click leaves the keyboard with the app the user types in; the window can still take it on purpose.</summary>
    public static bool SetNoActivate(nint hwnd, bool noActivate)
    {
        long style = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        long wanted = noActivate ? style | WS_EX_NOACTIVATE : style & ~WS_EX_NOACTIVATE;
        if (wanted == style)
        {
            return true;
        }

        // Read again, because the call answers the value before, which can be 0 without an error.
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)wanted);
        return (GetWindowLongPtr(hwnd, GWL_EXSTYLE) & WS_EX_NOACTIVATE) == (noActivate ? WS_EX_NOACTIVATE : 0);
    }

    /// <summary>Neither a taskbar button nor a place in Alt+Tab.</summary>
    public static void HideFromTaskbar(AppWindow window)
    {
        try
        {
            window.IsShownInSwitchers = false;
        }
        catch (NotImplementedException)
        {
            // It asks Explorer, which may have crashed or not be this desktop's shell.
            nint hwnd = Win32Interop.GetWindowFromWindowId(window.Id);
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)(GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW));
        }
    }

    public static void MoveTo(this AppWindow window, RectInt32 bounds)
    {
        window.MoveAndResize(bounds);
        if (window.Size.Width != bounds.Width || window.Size.Height != bounds.Height)
        {
            // WinUI scales a window that comes to a monitor with another scale once more by itself.
            window.MoveAndResize(bounds);
        }
    }

    /// <summary>Keeps a window above its owner, and off the screen with it.</summary>
    public static void SetOwner(nint hwnd, nint owner) => SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, owner);

    public static bool DisableTransitions(nint hwnd)
    {
        int disabled = 1;
        return DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disabled, sizeof(int)) >= 0;
    }

    /// <summary>
    /// Cloaked instead of hidden, the panel is there at once: WinUI needs time to draw a window that was hidden. Windows picks no next
    /// foreground window for a cloaked one.
    /// </summary>
    public static bool SetCloaked(nint hwnd, bool cloaked)
    {
        cloaked |= Headless.IsOn;
        int value = cloaked ? 1 : 0;
        return DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref value, sizeof(int)) >= 0;
    }

    /// <summary>Also cloaked by Windows itself (on another virtual desktop) or by its owner.</summary>
    public static bool IsCloaked(nint hwnd) =>
        !Headless.IsOn && DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int reasons, sizeof(int)) >= 0 && reasons != 0;

    public static void UseRoundedCorners(nint hwnd)
    {
        int preference = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
    }

    public static double GetScale(nint hwnd)
    {
        uint dpi = GetDpiForWindow(hwnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, uint attribute, ref int value, int size);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, uint attribute, out int value, int size);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);
}
