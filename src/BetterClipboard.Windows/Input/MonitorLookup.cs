using System.Runtime.InteropServices;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>A screen's work area (without the taskbar, in physical pixels) and its scale (1.0 = 96 DPI).</summary>
public static class MonitorLookup
{
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    public static (ScreenRect WorkArea, double Scale) FromPoint(ScreenPoint point) =>
        Describe(MonitorFromPoint(new POINT { X = point.X, Y = point.Y }, MONITOR_DEFAULTTONEAREST));

    /// <summary>The screen that shows most of a window.</summary>
    public static (ScreenRect WorkArea, double Scale) FromWindow(nint window) => Describe(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST));

    private static (ScreenRect WorkArea, double Scale) Describe(nint monitor)
    {
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return (new ScreenRect(0, 0, 1280, 720), 1.0);
        }

        double scale = GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1.0;
        var work = info.rcWork;
        return (new ScreenRect(work.Left, work.Top, work.Right, work.Bottom), scale);
    }
}
