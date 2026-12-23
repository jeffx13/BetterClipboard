using System.Runtime.InteropServices;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>A point in physical screen pixels.</summary>
public readonly record struct ScreenPoint(int X, int Y);

/// <summary>A rectangle in physical screen pixels, right and bottom exclusive.</summary>
public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;

    public bool Intersects(ScreenRect other) =>
        Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom &&
        Width > 0 && Height > 0 && other.Width > 0 && other.Height > 0;
}

/// <summary>A window to ask for its text cursor (<see cref="AccessibleCaret"/>).</summary>
public readonly record struct AccessibleCaretQuery(nint Window, ScreenRect Within);

/// <summary>Where the user was when the shortcut was pressed: the window to paste into, and what the panel opens next to.</summary>
public sealed record ForegroundContext(nint TargetWindow, uint TargetProcessId, ScreenRect? Caret, ScreenPoint Cursor)
{
    /// <summary>
    /// Asking waits for the other app, and <c>Capture</c> runs on the thread of the keyboard hook, where every key of the PC would
    /// wait too.
    /// </summary>
    public AccessibleCaretQuery? CaretQuery { get; init; }

    /// <summary>Start, Search or another surface above every app window was in front.</summary>
    public bool IsShellSurface { get; init; }

    /// <summary>Where Start or Search is, when one of them was in front: a paste goes into its search box.</summary>
    public ScreenRect? SearchBounds { get; init; }

    /// <summary>No window to paste into.</summary>
    public static ForegroundContext CursorOnly() => ForWindow(0);

    /// <summary>A window to paste into, without its text cursor.</summary>
    public static ForegroundContext ForWindow(nint window)
    {
        GetCursorPos(out var cursor);
        uint processId = 0;
        if (window != 0)
        {
            GetWindowThreadProcessId(window, out processId);
        }

        return new ForegroundContext(window, processId, null, new ScreenPoint(cursor.X, cursor.Y));
    }

    /// <summary>The window the user was in before they clicked the taskbar.</summary>
    /// <param name="last">The last one that was in front. If it is not known or gone, the highest one counts but for those that float above all others.</param>
    public static ForegroundContext LastUsed(nint last)
    {
        nint window = last;
        if (!IsAppWindow(last, orFloating: true))
        {
            window = GetTopWindow(0);
            while (window != 0 && !IsAppWindow(window, orFloating: false))
            {
                window = GetWindow(window, GW_HWNDNEXT);
            }
        }

        return ForWindow(window);
    }

    private static bool IsAppWindow(nint window, bool orFloating)
    {
        long unwanted = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | (orFloating ? 0 : WS_EX_TOPMOST);
        if (!IsWindowVisible(window) || IsIconic(window) || (GetWindowLongPtr(window, GWL_EXSTYLE) & unwanted) != 0
            || (DwmGetWindowAttribute(window, DWMWA_CLOAKED, out int cloaked, sizeof(int)) >= 0 && cloaked != 0) || ShellSurfaces.IsShellWindow(window))
        {
            return false;
        }

        GetWindowThreadProcessId(window, out uint process);
        return process != (uint)Environment.ProcessId && GetWindowRect(window, out var bounds) && bounds.Right > bounds.Left && bounds.Bottom > bounds.Top;
    }

    /// <summary>The window in front. Call it before the panel shows. Never waits for another app.</summary>
    public static ForegroundContext Capture()
    {
        nint foreground = GetForegroundWindow();
        uint thread = foreground == 0 ? 0 : GetWindowThreadProcessId(foreground, out _);
        var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        bool hasInfo = thread != 0 && GetGUIThreadInfo(thread, ref info);
        ScreenRect? caret = null;
        if (hasInfo && info.hwndCaret != 0)
        {
            var topLeft = new POINT { X = info.rcCaret.Left, Y = info.rcCaret.Top };
            var bottomRight = new POINT { X = info.rcCaret.Right, Y = info.rcCaret.Bottom };
            if (ClientToScreen(info.hwndCaret, ref topLeft) && ClientToScreen(info.hwndCaret, ref bottomRight))
            {
                caret = new ScreenRect(topLeft.X, topLeft.Y, Math.Max(bottomRight.X, topLeft.X + 1), Math.Max(bottomRight.Y, topLeft.Y + 1));
            }
        }

        var context = ForWindow(foreground) with
        {
            Caret = caret,
            IsShellSurface = ShellSurfaces.ClosesOnEsc(foreground),
            SearchBounds = ShellSurfaces.SearchBounds(foreground),
        };
        bool canAsk = caret is null && foreground != 0 && !context.IsShellSurface && context.TargetProcessId != (uint)Environment.ProcessId;
        if (!canAsk || !GetWindowRect(foreground, out var bounds))
        {
            return context;
        }

        // The classic console names cmd.exe's thread, which has no such information: its window is asked then.
        nint asked = hasInfo && info.hwndFocus != 0 ? info.hwndFocus : foreground;
        return context with { CaretQuery = new AccessibleCaretQuery(asked, new ScreenRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)) };
    }

    /// <summary>Call it before the panel becomes the active window: a Chromium window that lost the keyboard hides its cursor.</summary>
    public ForegroundContext WithAccessibleCaret(TimeSpan deadline) =>
        Caret is null && CaretQuery is { } query
            ? this with { Caret = AccessibleCaret.Read(query.Window, query.Within, deadline), CaretQuery = null }
            : this;
}
