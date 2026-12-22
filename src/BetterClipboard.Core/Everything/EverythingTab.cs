using System.Globalization;
using System.Text;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Everything;

/// <summary>What the Everything tab lists: the files opened from Everything, and the history's entries of the tab.</summary>
public static class EverythingTab
{
    /// <summary>Where the store keeps the files the user deleted from the tab.</summary>
    public const string HiddenStateName = "everything.hidden";

    public static IReadOnlyList<MergedTabRow<EverythingPick>> Merge(
        IReadOnlyList<ClipEntry> stored,
        IReadOnlyList<EverythingPick> picks,
        IReadOnlyDictionary<string, DateTimeOffset> hidden,
        IReadOnlySet<string> forgottenHashes,
        bool pinnedFirst)
    {
        var shown = picks.DistinctBy(pick => pick.FullPath, StringComparer.OrdinalIgnoreCase)
            .Where(pick => !forgottenHashes.Contains(pick.FilesHash) && !IsHidden(pick, hidden))
            .OrderByDescending(OpenedOrOldest);
        return new MergedTabOrder<EverythingPick>(stored, pinnedFirst, pick => pick.FilesHash, pick => OpenedOrOldest(pick)).Next([.. shown], last: true);
    }

    public static bool IsHidden(EverythingPick pick, IReadOnlyDictionary<string, DateTimeOffset> hidden) =>
        hidden.TryGetValue(pick.FullPath, out var hiddenAt) && (pick.LastOpened is not { } opened || opened <= hiddenAt);

    /// <summary>Hides a file up to its own last opening, not up to now: no change of the clock hides a later one.</summary>
    public static Dictionary<string, DateTimeOffset> Hide(IReadOnlyDictionary<string, DateTimeOffset> hidden, EverythingPick pick, DateTimeOffset now) =>
        new Dictionary<string, DateTimeOffset>(hidden, StringComparer.OrdinalIgnoreCase) { [pick.FullPath] = pick.LastOpened ?? now };

    /// <summary>Reads what <see cref="FormatHidden"/> wrote: a line with the time in ticks, a tab and the path for each file. Other lines are skipped.</summary>
    public static Dictionary<string, DateTimeOffset> ParseHidden(string? value)
    {
        var hidden = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in (value ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.TrimEnd('\r').Split('\t', 2) is [var ticksText, { Length: > 0 } path]
                && long.TryParse(ticksText, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && ticks <= DateTimeOffset.MaxValue.UtcTicks)
            {
                var at = new DateTimeOffset(ticks, TimeSpan.Zero);
                if (!hidden.TryGetValue(path, out var known) || at > known)
                {
                    hidden[path] = at;
                }
            }
        }

        return hidden;
    }

    public static string FormatHidden(IReadOnlyDictionary<string, DateTimeOffset> hidden)
    {
        var text = new StringBuilder();
        foreach (var (path, at) in hidden.OrderByDescending(p => p.Value))
        {
            text.Append(CultureInfo.InvariantCulture, $"{at.UtcTicks}\t{path}\n");
        }

        return text.ToString();
    }

    private static DateTimeOffset OpenedOrOldest(EverythingPick pick) => pick.LastOpened ?? DateTimeOffset.MinValue;
}
