using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Integrations;

/// <summary>
/// The list of Win+R commands Windows keeps: 26, the last run first, each once. Between two looks only hashes are remembered, never
/// a command.
/// </summary>
public static partial class RunMru
{
    public const string DefaultKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU";

    /// <summary>Without a process: the Run box is part of Explorer, and ignoring Explorer must not depend on it.</summary>
    public static readonly SourceAppInfo Source = new("Win+R", null, "Win+R");

    private const string SnapshotPrefix = "v1:";

    /// <summary>Anybody can change this key in the registry: what does not fit is skipped.</summary>
    /// <param name="mruList">The letters of the entries, last run first.</param>
    public static IReadOnlyList<string> Parse(string? mruList, Func<string, string?> valueOf)
    {
        var commands = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (char letter in mruList ?? string.Empty)
        {
            if (letter is < 'a' or > 'z' || valueOf(letter.ToString()) is not { } raw)
            {
                continue;
            }

            var command = StripShowCommand(raw).Trim();
            if (command.Length > 0 && seen.Add(command))
            {
                commands.Add(command);
            }
        }

        return commands;
    }

    /// <summary>Windows adds "\1" to every entry. An entry without it that ends in such a folder name loses it.</summary>
    public static string StripShowCommand(string value) => ShowCommandSuffix().Replace(value, string.Empty);

    /// <summary>Letter case does not count, as in the Run box itself.</summary>
    public static string Fingerprint(string command)
    {
        // 64 bits are plenty to tell 26 entries apart; the snapshot stays small and holds no text.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(command.ToUpperInvariant()));
        return Convert.ToHexStringLower(hash.AsSpan(0, 8));
    }

    /// <returns>The first ones of the list; empty when nothing changed or the list was cleared.</returns>
    public static IReadOnlyList<string> RunsSince(IReadOnlyList<string> previousFingerprints, IReadOnlyList<string> currentCommands)
    {
        var current = currentCommands.Select(Fingerprint).ToArray();

        // The shortest beginning that explains the change: what follows must be the earlier list in its order, without the
        // commands moved to the front and with gaps for those that fell off. All of them always qualify, so this ends.
        for (int k = 0; ; k++)
        {
            var moved = new HashSet<string>(current.Take(k), StringComparer.Ordinal);
            var rest = previousFingerprints.Where(fingerprint => !moved.Contains(fingerprint)).ToList();
            if (IsSubsequence(current.AsSpan(k), rest))
            {
                return currentCommands.Take(k).ToArray();
            }
        }
    }

    public static string FormatSnapshot(IEnumerable<string> commands) => SnapshotPrefix + string.Join(",", commands.Select(Fingerprint));

    /// <returns>False when there is none.</returns>
    public static bool TryParseSnapshot(string? raw, out IReadOnlyList<string> fingerprints)
    {
        fingerprints = [];
        if (raw is null || !raw.StartsWith(SnapshotPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        fingerprints = raw[SnapshotPrefix.Length..].Split(',', StringSplitOptions.RemoveEmptyEntries);
        return true;
    }

    /// <summary>Oldest first, so that the newest ends up on top.</summary>
    /// <param name="previousFingerprints">Null at the first look.</param>
    public static IReadOnlyList<ClipCapture> PlanCaptures(IReadOnlyList<string>? previousFingerprints, IReadOnlyList<string> commands, DateTimeOffset newestRunUtc)
    {
        if (previousFingerprints is null)
        {
            return commands
                .Select((command, index) => CreateCapture(command, newestRunUtc - TimeSpan.FromSeconds(index), observedRun: false))
                .Reverse()
                .ToArray();
        }

        return RunsSince(previousFingerprints, commands)
            .Select((command, index) => CreateCapture(command, newestRunUtc - TimeSpan.FromMilliseconds(index), observedRun: true))
            .Reverse()
            .ToArray();
    }

    public static ClipCapture CreateCapture(string command, DateTimeOffset ranAtUtc, bool observedRun)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        return new ClipCapture
        {
            Formats = [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(command))],
            CapturedAtUtc = ranAtUtc,
            Source = Source,
            Origin = observedRun ? ClipOrigin.RunDialog : ClipOrigin.RunDialogHistory,
        };
    }

    private static bool IsSubsequence(ReadOnlySpan<string> items, List<string> sequence)
    {
        int position = 0;
        foreach (var item in items)
        {
            while (position < sequence.Count && !string.Equals(sequence[position], item, StringComparison.Ordinal))
            {
                position++;
            }

            if (position == sequence.Count)
            {
                return false;
            }

            position++;
        }

        return true;
    }

    [GeneratedRegex(@"\\\d{1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex ShowCommandSuffix();
}
