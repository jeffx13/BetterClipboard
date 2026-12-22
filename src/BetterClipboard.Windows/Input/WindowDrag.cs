using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>
/// The pointer's place on the screen, for dragging a window by its background. Windows' own way of moving a window never ends in
/// WinUI, which takes the button's release for itself. A place inside the window will not do, because it changes while the window
/// moves.
/// </summary>
public static class ScreenPointer
{
    /// <returns>Null when it cannot be read, as on the lock screen.</returns>
    public static ScreenPoint? Cursor() => GetCursorPos(out var point) ? new ScreenPoint(point.X, point.Y) : null;

    public static bool TryGetPointer(uint pointerId, out ScreenPoint position)
    {
        if (GetPointerInfo(pointerId, out var info))
        {
            position = new ScreenPoint(info.ptPixelLocation.X, info.ptPixelLocation.Y);
            return true;
        }

        position = default;
        return false;
    }
}

/// <summary>Only the way since the press counts, so a constant difference in the places does not matter.</summary>
public sealed class WindowDragTracker
{
    private ScreenPoint pointerStart;

    /// <param name="thresholdPixels">How far the pointer goes before the window follows.</param>
    public WindowDragTracker(int thresholdPixels)
    {
        ThresholdPixels = Math.Max(0, thresholdPixels);
    }

    public int ThresholdPixels { get; }

    public bool IsTracking { get; private set; }

    public bool IsMoving { get; private set; }

    public ScreenPoint WindowStart { get; private set; }

    public void Begin(ScreenPoint pointer, ScreenPoint window)
    {
        pointerStart = pointer;
        WindowStart = window;
        IsTracking = true;
        IsMoving = false;
    }

    /// <returns>Null when the window stays where it is.</returns>
    public ScreenPoint? Update(ScreenPoint pointer)
    {
        if (!IsTracking)
        {
            return null;
        }

        int dx = pointer.X - pointerStart.X;
        int dy = pointer.Y - pointerStart.Y;
        if (!IsMoving && Math.Abs(dx) <= ThresholdPixels && Math.Abs(dy) <= ThresholdPixels)
        {
            return null;
        }

        // Once past the threshold the window follows the full offset (no jump by the threshold amount).
        IsMoving = true;
        return new ScreenPoint(WindowStart.X + dx, WindowStart.Y + dy);
    }

    public bool End()
    {
        bool moved = IsMoving;
        IsTracking = false;
        IsMoving = false;
        return moved;
    }
}
