namespace BetterClipboard.Core.Presentation;

/// <summary>
/// Whether the mouse may select the item it is over: only after a real move. WinUI repeats the last pointer position whenever the
/// picture changes, so an item scrolling under a resting mouse looks like a move.
/// </summary>
public sealed class PointerSelectionGate
{
    private int anchorX;

    private int anchorY;

    private bool hasAnchor;

    private int threshold;

    private bool IsPointerActive { get; set; }

    public void Suspend(int x, int y, int thresholdPixels)
    {
        IsPointerActive = false;
        anchorX = x;
        anchorY = y;
        hasAnchor = true;
        threshold = Math.Max(0, thresholdPixels);
    }

    /// <summary>For a position that cannot be read: the first one seen becomes the spot to leave.</summary>
    public void Suspend(int thresholdPixels)
    {
        IsPointerActive = false;
        hasAnchor = false;
        threshold = Math.Max(0, thresholdPixels);
    }

    public bool Observe(int x, int y)
    {
        if (IsPointerActive)
        {
            return true;
        }

        if (!hasAnchor)
        {
            anchorX = x;
            anchorY = y;
            hasAnchor = true;
            return false;
        }

        // long: two screen coordinates can differ by more than an int holds only in theory, but the check costs nothing.
        if (Math.Abs((long)x - anchorX) > threshold || Math.Abs((long)y - anchorY) > threshold)
        {
            IsPointerActive = true;
        }

        return IsPointerActive;
    }

    public void Activate() => IsPointerActive = true;
}
