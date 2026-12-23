using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BetterClipboard.Core.Content;

namespace BetterClipboard.Core.Shells;

/// <summary>
/// The Cmd tab. A cmd window keeps its last commands in memory (50 as a rule) and loses them when it closes, so they are read while
/// it is open. The same command twice in a row is there once; typed again later, it is there twice, or moved to the end with the
/// setting HistoryNoDup.
/// </summary>
public static class CmdHistory
{
    public const string KeptStateName = "cmd.kept";

    public const string WindowsStateName = "cmd.windows";

    public const int MaxCommandLength = 8191;

    /// <summary>
    /// When neither new commands nor dropped old ones explain the change (HistoryNoDup, or a cleared history), only the unknown
    /// ones count: never the whole list again.
    /// </summary>
    /// <returns>Oldest first.</returns>
    public static IReadOnlyList<string> NewSince(IReadOnlyList<string> previous, IReadOnlyList<string> current)
    {
        for (int evicted = 0; evicted <= previous.Count; evicted++)
        {
            int kept = previous.Count - evicted;
            if (kept > current.Count)
            {
                continue;
            }

            bool aligned = true;
            for (int i = 0; i < kept && aligned; i++)
            {
                aligned = string.Equals(previous[evicted + i], current[i], StringComparison.Ordinal);
            }

            if (aligned && (kept > 0 || previous.Count == 0))
            {
                return current.Skip(kept).ToList();
            }
        }

        // No eviction explains the change (see remarks).
        var before = previous.ToHashSet(StringComparer.Ordinal);
        var added = current.Where(c => !before.Contains(c)).ToList();
        if (current.Count > 0 && previous.Count > 0
            && !string.Equals(current[^1], previous[^1], StringComparison.Ordinal)
            && before.Contains(current[^1]))
        {
            // The last command was in the list before and is now at the end: it was typed again.
            added.Add(current[^1]);
        }

        return added;
    }

    /// <summary>
    /// Letter case and spaces count, as in the window's own list. No text: this is also kept while recording is paused, and a
    /// command typed then must not be stored.
    /// </summary>
    public static string Fingerprint(string command)
    {
        // 64 bits tell a window's 50 commands apart with room to spare; the memory stays small and holds no text.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(command));
        return Convert.ToHexStringLower(hash.AsSpan(0, 8));
    }

    /// <returns>Oldest first.</returns>
    public static IReadOnlyList<string> NewSinceRead(IReadOnlyList<string> previousFingerprints, IReadOnlyList<string> commands)
    {
        var fingerprints = new List<string>(commands.Count);
        var textOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var command in commands)
        {
            var fingerprint = Fingerprint(command);
            fingerprints.Add(fingerprint);
            textOf.TryAdd(fingerprint, command);
        }

        return NewSince(previousFingerprints, fingerprints).Select(fingerprint => textOf[fingerprint]).ToList();
    }

    public static IReadOnlyList<KeptCommand> Remember(IReadOnlyList<KeptCommand> kept, IReadOnlyList<string> commands, bool typedAgain, DateTimeOffset now)
    {
        var byText = new Dictionary<string, KeptCommand>(StringComparer.Ordinal);
        foreach (var command in kept)
        {
            byText.TryAdd(command.Text, command);
        }

        if (typedAgain)
        {
            // Every command here was typed since the last read, oldest first: each is one more typing, newest at now.
            for (int i = 0; i < commands.Count; i++)
            {
                var text = commands[i];
                if (!IsKeepable(text))
                {
                    continue;
                }

                var at = now.AddMilliseconds(i - (commands.Count - 1));
                if (byText.TryGetValue(text, out var known))
                {
                    byText[text] = known with { Count = known.Count + 1, LastSeen = at > known.LastSeen ? at : known.LastSeen };
                }
                else
                {
                    byText[text] = new KeptCommand(text, 1, at);
                }
            }
        }
        else
        {
            // From the newest command back, each a millisecond earlier, so that the window's own order stays.
            var below = now.AddMilliseconds(1);
            for (int i = commands.Count - 1; i >= 0; i--)
            {
                var text = commands[i];
                if (!IsKeepable(text))
                {
                    continue;
                }

                if (byText.TryGetValue(text, out var known))
                {
                    // Kept already: its count and time stand, and the window's older commands go below it.
                    if (known.LastSeen < below)
                    {
                        below = known.LastSeen;
                    }

                    continue;
                }

                below = below.AddMilliseconds(-1);
                byText[text] = new KeptCommand(text, 1, below);
            }
        }

        return byText.Values.OrderByDescending(c => c.LastSeen).ToList();
    }

    /// <summary>Without the commands the user asked to forget for good.</summary>
    public static IReadOnlyList<KeptCommand> Without(IReadOnlyList<KeptCommand> kept, IReadOnlySet<string> forgottenFingerprints) =>
        forgottenFingerprints.Count == 0 ? kept
            : [.. kept.Where(command => ForgetFingerprint.ForText(command.Text) is not { } fingerprint || !forgottenFingerprints.Contains(fingerprint))];

    /// <summary>A bad line loses one command.</summary>
    public static IReadOnlyList<KeptCommand> ParseKept(string? value)
    {
        var result = new List<KeptCommand>();
        if (string.IsNullOrEmpty(value))
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in value.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.TrimEnd('\r').Split('\t', 3);
            if (parts.Length != 3
                || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1
                || !IsKeepable(parts[2]) || !seen.Add(parts[2]))
            {
                continue;
            }

            result.Add(new KeptCommand(parts[2], count, new DateTimeOffset(ticks, TimeSpan.Zero)));
        }

        return result.OrderByDescending(c => c.LastSeen).ToList();
    }

    public static string FormatKept(IEnumerable<KeptCommand> kept)
    {
        var builder = new StringBuilder();
        foreach (var command in kept.Where(c => IsKeepable(c.Text)).OrderByDescending(c => c.LastSeen))
        {
            builder.Append(command.LastSeen.UtcTicks.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(command.Count.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(command.Text).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>Sorted, so that the same windows give the same text and it is only written when something changed.</summary>
    public static string FormatWindows(IEnumerable<KeyValuePair<(uint ProcessId, long StartTicks), IReadOnlyList<string>>> windows)
    {
        var builder = new StringBuilder();
        foreach (var (window, fingerprints) in windows.OrderBy(w => w.Key.ProcessId).ThenBy(w => w.Key.StartTicks))
        {
            builder.Append(window.ProcessId.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(window.StartTicks.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .AppendJoin(',', fingerprints).Append('\n');
        }

        return builder.ToString();
    }

    public static IReadOnlyDictionary<(uint ProcessId, long StartTicks), IReadOnlyList<string>> ParseWindows(string? value)
    {
        var result = new Dictionary<(uint ProcessId, long StartTicks), IReadOnlyList<string>>();
        if (string.IsNullOrEmpty(value))
        {
            return result;
        }

        foreach (var line in value.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.TrimEnd('\r').Split('\t');
            if (parts.Length != 3
                || !uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var startTicks))
            {
                continue;
            }

            var fingerprints = parts[2].Length == 0 ? [] : parts[2].Split(',');
            if (fingerprints.All(IsFingerprint))
            {
                result.TryAdd((processId, startTicks), fingerprints);
            }
        }

        return result;
    }

    /// <summary>Not blank, and in one line, which is what the format of the list needs.</summary>
    private static bool IsKeepable(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= MaxCommandLength && text.AsSpan().IndexOfAny('\r', '\n') < 0;

    private static bool IsFingerprint(string text) =>
        text.Length == 16 && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

public sealed record KeptCommand(string Text, int Count, DateTimeOffset LastSeen);
