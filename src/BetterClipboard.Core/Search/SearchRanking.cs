using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Search;

/// <summary>
/// The order of a search that forgives typing mistakes: in three parts (as typed, close, loose), and in each the pinned items
/// first, then the better matches, then the newer ones. One number per item, so that the store can sort by it and the lists of
/// other apps merge with the history.
/// </summary>
public sealed class SearchRanking(bool pinnedFirst)
{
    /// <summary>The lowest quality that counts as found as typed.</summary>
    public const double AsTypedFloor = 0.9;

    /// <summary>The lowest quality that counts as close.</summary>
    public const double CloseFloor = 0.7;

    /// <summary>Qualities this close to each other are equal, and the newer item comes first.</summary>
    private const int StepsPerUnit = 50;

    // From the highest bit: part (2 bits), pinned (1), step (6), time (54, in units of 25.6 µs).
    private const int PartShift = 61;
    private const long PinBit = 1L << 60;
    private const int StepShift = 54;
    private const int TimeShift = 8;

    public bool PinnedFirst { get; } = pinnedFirst;

    public static int PartOf(double quality) => quality >= AsTypedFloor ? 2 : quality >= CloseFloor ? 1 : 0;

    /// <summary>A quality on the edge of a step counts to that step, although a double may hold it a hair too small.</summary>
    private static int StepOf(double quality) => (int)Math.Clamp(Math.Floor((quality * StepsPerUnit) + 1e-9), 0, StepsPerUnit);

    /// <summary>The higher, the further up.</summary>
    public long Key(double quality, bool pinned, DateTimeOffset time) =>
        ((long)PartOf(quality) << PartShift)
        | (pinned && PinnedFirst ? PinBit : 0)
        | ((long)StepOf(quality) << StepShift)
        | (Math.Max(0, time.UtcTicks) >> TimeShift);
}
