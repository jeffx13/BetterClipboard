using BetterClipboard.Core.Model;

namespace BetterClipboard.Windows.Diagnostics;

/// <summary>A debug run nobody sees (dev/ui.ps1): it never touches the real focus, keyboard, clipboard or tray.</summary>
public static class Headless
{
#if DEBUG
    /// <summary>The scenarios to run, from BETTERCLIPBOARD_HEADLESS; null outside such a run. Needs a data folder of its own.</summary>
    public static string? Scenarios { get; } =
        Environment.GetEnvironmentVariable("BETTERCLIPBOARD_DATA_DIR") is { Length: > 0 }
        && Environment.GetEnvironmentVariable("BETTERCLIPBOARD_HEADLESS") is { Length: > 0 } names ? names : null;

    /// <summary>Whether this is such a run.</summary>
    public static bool IsOn => Scenarios is not null;
#else
    /// <summary>Whether this is such a run: never in Release.</summary>
    public static bool IsOn => false;
#endif

    /// <summary>The window that would be in front.</summary>
    public static nint Foreground { get; set; }

    /// <summary>What would be on the clipboard.</summary>
    public static IReadOnlyList<ClipFormatData>? Written { get; set; }

    /// <summary>Another program holds the clipboard.</summary>
    public static bool ClipboardIsHeld { get; set; }

    /// <summary>The text of the last notification there would have been.</summary>
    public static string? Notified { get; set; }

    /// <summary>How many key presses would have been sent to another app.</summary>
    public static int KeysSent { get; set; }
}
