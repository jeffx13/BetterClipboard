using System.Diagnostics;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>
/// Start, Search, Quick settings, the notification center and Task View. Windows keeps them in layers ("bands") above every app
/// window, so the panel can only open beside them, and none of them gives up the keyboard while it is open. The band numbers are
/// undocumented (<c>GetWindowBand</c>); these were measured on Windows 11.
/// </summary>
public static class ShellSurfaces
{
    private const uint NoBand = 0;
    private const uint Desktop = 1;
    private const uint UiAccess = 2;
    private const uint Notifications = 4;
    private const uint TaskView = 5;
    private const uint Start = 6;
    private const uint Wallpaper = 12;
    private const uint Search = 13;

    public static bool ClosesOnEsc(nint window) => BandOf(window) is { } band && IsClosable(band);

    /// <summary>Where Start or Search is, the two with a box to paste into; null for any other window.</summary>
    public static ScreenRect? SearchBounds(nint window) => BandOf(window) is Start or Search && GetWindowRect(window, out var bounds)
        ? new ScreenRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)
        : null;

    /// <summary>Whether a window belongs to Windows itself, such as the taskbar or Alt+Tab: a pinned panel does not follow the user there.</summary>
    public static bool IsShellWindow(nint window) =>
        window != 0 && (ForegroundTracker.IsShellSurface(ClassNameOf(window)) || (BandOf(window) is { } band && IsShellBand(band)));

    /// <summary>
    /// Closes it the way Esc does, which takes 14 to 45 ms. Blocks without handling messages: a key or click handled in between
    /// would meet a panel that is neither open nor closed.
    /// </summary>
    /// <returns>Where the user is then.</returns>
    public static ForegroundContext Close(ForegroundContext context, TimeSpan timeout)
    {
        nint surface = context.TargetWindow;

        // Gone already, the Esc would reach the app behind it.
        if (surface != 0 && GetForegroundWindow() == surface)
        {
            // The shortcut's Win key is usually still down, and Win+Esc ends Magnifier.
            KeyboardInput.ReleaseModifiers();
            KeyboardInput.SendEscape();
            var waited = Stopwatch.StartNew();
            while (waited.Elapsed < timeout && GetForegroundWindow() is var foreground && (foreground == 0 || foreground == surface))
            {
                Thread.Sleep(10);
            }
        }

        return ForegroundContext.Capture() with { IsShellSurface = false, SearchBounds = null };
    }

    internal static bool IsClosable(uint band) => band is Notifications or TaskView or Start or Search;

    internal static bool IsShellBand(uint band) => band is not (NoBand or Desktop or UiAccess or Wallpaper);

    private static uint? BandOf(nint window)
    {
        try
        {
            return window != 0 && GetWindowBand(window, out uint band) ? band : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    internal static unsafe string ClassNameOf(nint window)
    {
        const int Longest = 256;
        char* buffer = stackalloc char[Longest];
        int length = GetClassName(window, buffer, Longest);
        return length > 0 ? new string(buffer, 0, length) : string.Empty;
    }
}
