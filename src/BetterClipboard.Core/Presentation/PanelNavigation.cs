namespace BetterClipboard.Core.Presentation;

public static class PanelNavigation
{
    public const int PageStep = 5;

    /// <returns>-1 without tabs.</returns>
    public static int CycleTab(int current, int count, bool forward, bool isRepeat)
    {
        if (count <= 0)
        {
            return -1;
        }

        int last = count - 1;
        if (current < 0 || current > last)
        {
            return forward ? 0 : last;
        }

        if (forward)
        {
            return current < last ? current + 1 : isRepeat ? current : 0;
        }

        return current > 0 ? current - 1 : isRepeat ? current : last;
    }

    /// <returns>-1 for an empty list.</returns>
    public static int ArmedRow<T>(IReadOnlyList<T> rows, Func<T, bool> isPinned, bool pinnedFirst)
    {
        if (rows.Count == 0)
        {
            return -1;
        }

        int pinned = 0;
        while (pinned < rows.Count && isPinned(rows[pinned]))
        {
            pinned++;
        }

        return !pinnedFirst || pinned == rows.Count || rows.Skip(pinned).Any(isPinned) ? 0 : pinned;
    }
}
