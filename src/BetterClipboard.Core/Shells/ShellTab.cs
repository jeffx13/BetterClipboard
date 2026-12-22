using System.Globalization;
using System.Text;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Search;

namespace BetterClipboard.Core.Shells;

/// <summary>A command the user deleted from a shell's tab. It stays away until it is typed again.</summary>
/// <param name="Count">How often it was in the shell's history then.</param>
public sealed record HiddenCommand(string ContentHash, int Count);

/// <summary>What the PowerShell and Cmd tabs list: the commands typed there, and the history's entries of the tab.</summary>
public static class ShellTab
{
    /// <summary>Where the store keeps the deleted commands of a shell.</summary>
    public static string HiddenStateName(ShellKind shell) => shell == ShellKind.PowerShell ? "pwsh.hidden" : "cmd.hidden";

    /// <param name="commands">Newest first.</param>
    /// <param name="forgottenFingerprints">Of the commands the user asked to forget for good.</param>
    /// <param name="newestTypedUtc">When the newest command was typed: PowerShell keeps no times.</param>
    public static IReadOnlyList<MergedTabRow<ShellCommand>> Merge(
        IReadOnlyList<ClipEntry> stored,
        IReadOnlyList<ShellCommand> commands,
        IReadOnlyList<HiddenCommand> hidden,
        IReadOnlySet<string> forgottenFingerprints,
        bool pinnedFirst,
        DateTimeOffset? newestTypedUtc = null,
        SearchRanking? ranking = null,
        Func<ShellCommand, double>? qualityOf = null)
    {
        var counts = ToLookup(hidden);
        var shown = commands.DistinctBy(command => command.ContentHash)
            .Where(command => !forgottenFingerprints.Contains(command.Fingerprint) && !IsHidden(command, counts));
        return new MergedTabOrder<ShellCommand>(stored, pinnedFirst, c => c.ContentHash, c => c.LastSeen, ranking, qualityOf)
            .Next([.. shown], last: true, newestTypedUtc);
    }

    public static bool IsHidden(ShellCommand command, IReadOnlyDictionary<string, int> hidden) =>
        hidden.TryGetValue(command.ContentHash, out var count) && command.Count <= count;

    public static IReadOnlyList<HiddenCommand> Hide(IReadOnlyList<HiddenCommand> hidden, string contentHash, int count)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
        return [new(contentHash, Math.Max(1, count)), .. hidden.Where(h => !string.Equals(h.ContentHash, contentHash, StringComparison.Ordinal))];
    }

    public static IReadOnlyDictionary<string, int> ToLookup(IReadOnlyList<HiddenCommand> hidden) =>
        hidden.DistinctBy(h => h.ContentHash).ToDictionary(h => h.ContentHash, h => h.Count, StringComparer.Ordinal);

    /// <summary>Reads what <see cref="FormatHidden"/> wrote: a line with the count, a tab and the hash for each command. Other lines are skipped.</summary>
    public static IReadOnlyList<HiddenCommand> ParseHidden(string? value)
    {
        var result = new List<HiddenCommand>();
        foreach (var line in (value ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.TrimEnd('\r').Split('\t', 2) is [var countText, { Length: > 0 } hash]
                && int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count >= 1)
            {
                result.Add(new HiddenCommand(hash, count));
            }
        }

        return result;
    }

    public static string FormatHidden(IReadOnlyList<HiddenCommand> hidden)
    {
        var text = new StringBuilder();
        foreach (var h in hidden)
        {
            text.Append(CultureInfo.InvariantCulture, $"{h.Count}\t{h.ContentHash}\n");
        }

        return text.ToString();
    }
}
