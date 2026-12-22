using BetterClipboard.Core.Content;

namespace BetterClipboard.Core.Shells;

public enum ShellKind
{
    /// <summary>Its history file is never cut, so the file itself is the list.</summary>
    PowerShell = 1,

    Cmd = 2,
}

/// <summary>
/// The hashes are those of a copy of the same text, so a kept copy and its command are shown once and a forgotten one is
/// recognized.
/// </summary>
public sealed record ShellCommand
{
    /// <param name="lastSeen">Null when the source keeps no times, like PowerShell's file.</param>
    public ShellCommand(ShellKind shell, string text, int count, DateTimeOffset? lastSeen, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        Shell = shell;
        Text = text;
        Count = count;
        LastSeen = lastSeen;
        Source = source;
        ClipboardText = ToClipboardText(text);
        ContentHash = ContentHasher.ForText(ClipboardText);

        // Never null here: the text is not blank, and only blank text has no text fingerprint.
        Fingerprint = ForgetFingerprint.ForText(ClipboardText) ?? ContentHash;
    }

    public ShellKind Shell { get; }

    public string Text { get; }

    public int Count { get; }

    public DateTimeOffset? LastSeen { get; }

    public string Source { get; }

    public string ClipboardText { get; }

    public string ContentHash { get; }

    public string Fingerprint { get; }

    public static string ToClipboardText(string text)
    {
        if (text.AsSpan().IndexOfAny('\r', '\n') < 0)
        {
            return text;
        }

        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", "\r\n", StringComparison.Ordinal);
    }
}
