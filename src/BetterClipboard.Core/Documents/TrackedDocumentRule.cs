using BetterClipboard.Core.Content;

namespace BetterClipboard.Core.Documents;

/// <summary>
/// Only lost text splits an item: typing more never does, and once more than a fifth of the longest text is gone, the old version
/// stays as an item of its own.
/// </summary>
public static class TrackedDocumentRule
{
    /// <summary>5 = a fifth.</summary>
    private const int SplitDenominator = 5;

    public static TrackedDocumentDecision Decide(string stored, string current, TrackedDocumentVersion version, long workBudget = TextLoss.DefaultWorkBudget)
    {
        if (string.Equals(stored, current, StringComparison.Ordinal))
        {
            return new TrackedDocumentDecision(TrackedDocumentChange.Unchanged, version, 0, IsExact: true);
        }

        // Never a smaller allowance than for the text the item holds.
        long peak = Math.Max(version.PeakLength, stored.Length);
        long lostSoFar = Math.Max(0, version.LostCharacters);

        // Split when (lostSoFar + lost) × 5 > peak, i.e. lost > floor(peak / 5) − lostSoFar.
        long allowed = (peak / SplitDenominator) - lostSoFar;
        var measured = TextLoss.Measure(stored, current, allowed, workBudget);
        if (measured.ExceedsAllowed)
        {
            return new TrackedDocumentDecision(
                TrackedDocumentChange.NewCopy,
                new TrackedDocumentVersion(0, current.Length),
                measured.LostCharacters,
                measured.IsExact);
        }

        return new TrackedDocumentDecision(
            TrackedDocumentChange.UpdateInPlace,
            new TrackedDocumentVersion(lostSoFar + measured.LostCharacters, Math.Max(peak, current.Length)),
            measured.LostCharacters,
            measured.IsExact);
    }
}

/// <param name="PeakLength">The longest text so far.</param>
public readonly record struct TrackedDocumentVersion(long LostCharacters, long PeakLength)
{
    public static TrackedDocumentVersion Start(string text) => new TrackedDocumentVersion(0, text.Length);
}

public enum TrackedDocumentChange
{
    /// <summary>The text is the same: nothing to write.</summary>
    Unchanged,

    UpdateInPlace,

    /// <summary>Keep the entry as it is and store the new text as a new copy.</summary>
    NewCopy,
}

public readonly record struct TrackedDocumentDecision(TrackedDocumentChange Change, TrackedDocumentVersion Next, long LostCharacters, bool IsExact);
