using BetterClipboard.Core.Settings;

namespace BetterClipboard.Windows.Input;

/// <summary>
/// The panel's remembered size (whole DIPs, frame included) to and from physical pixels. A size read back can be one pixel off at
/// 125 % or 150 %, but never drifts further.
/// </summary>
public static class FlyoutSizing
{
    /// <summary>The size to remember, inside the panel's limits.</summary>
    public static (int Width, int Height) ToDips(int widthPixels, int heightPixels, double scale)
    {
        scale = Usable(scale);
        return (Math.Clamp((int)Math.Round(widthPixels / scale), AppSettings.MinFlyoutWidth, AppSettings.MaxFlyoutSize),
                Math.Clamp((int)Math.Round(heightPixels / scale), AppSettings.MinFlyoutHeight, AppSettings.MaxFlyoutSize));
    }

    public static (int Width, int Height) ToPixels(int widthDip, int heightDip, double scale)
    {
        scale = Usable(scale);
        return ((int)Math.Round(widthDip * scale), (int)Math.Round(heightDip * scale));
    }

    /// <summary>Asked at every drag: WinUI's own <c>PreferredMinimumWidth</c> takes pixels and keeps them on a screen with another scale.</summary>
    public static (int Width, int Height) MinimumTrackSize(double scale)
    {
        scale = Usable(scale);
        return ((int)Math.Ceiling(AppSettings.MinFlyoutWidth * scale), (int)Math.Ceiling(AppSettings.MinFlyoutHeight * scale));
    }

    private static double Usable(double scale) => double.IsFinite(scale) && scale > 0 ? scale : 1.0;
}
