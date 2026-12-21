namespace BetterClipboard.Core.Presentation;

public sealed class DoubleClickTracker(double distance)
{
    private bool pending;
    private long tick;
    private double x;
    private double y;

    public bool Press(long now, double pressX, double pressY, long interval)
    {
        double dx = pressX - x;
        double dy = pressY - y;
        if (pending && now - tick <= interval && (dx * dx) + (dy * dy) <= distance * distance)
        {
            pending = false;
            return true;
        }

        pending = true;
        tick = now;
        x = pressX;
        y = pressY;
        return false;
    }

    public void Cancel() => pending = false;
}
