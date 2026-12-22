using System.Security.Cryptography;
using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Shells;

namespace BetterClipboard.Core.Prompts;

/// <summary>
/// A prompt as read from the agent's own files. Its hashes are those of a copy of the same text, so a kept copy, its archived
/// prompt and "Forget forever" recognize each other.
/// </summary>
public sealed record AgentPrompt
{
    public AgentPrompt(PromptSourceKind source, string key, string? sessionId, string? project, DateTimeOffset sentUtc, string text, int imageCount = 0, bool isCommand = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentOutOfRangeException.ThrowIfNegative(imageCount);
        Source = source;
        Key = key;
        SessionId = string.IsNullOrWhiteSpace(sessionId) ? null : sessionId;
        Project = string.IsNullOrWhiteSpace(project) ? null : project;
        SentUtc = sentUtc.ToUniversalTime();
        Text = text;
        ImageCount = imageCount;
        IsCommand = isCommand;
        ClipboardText = ShellCommand.ToClipboardText(text);
        TextHash = ContentHasher.ForText(ClipboardText);

        // Never null here: the text is not blank, and only blank text has no text fingerprint.
        Fingerprint = ForgetFingerprint.ForText(ClipboardText) ?? TextHash;
    }

    public PromptSourceKind Source { get; }

    public PromptAgent Agent => PromptAgents.AgentOf(Source);

    public string Key { get; }

    public string? SessionId { get; }

    public string? Project { get; }

    public DateTimeOffset SentUtc { get; }

    public string Text { get; }

    /// <summary>Counted, never kept.</summary>
    public int ImageCount { get; }

    public bool IsCommand { get; }

    public string ClipboardText { get; }

    public string TextHash { get; }

    public string Fingerprint { get; }

    public long SizeBytes => ClipboardText.Length * 2L;
}

public static class PromptRules
{
    /// <summary>The time between a prompt in Codex's history and its twin in a session file: seldom more than a few seconds.</summary>
    public static readonly TimeSpan CodexMergeWindow = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan RewriteMargin = TimeSpan.FromMinutes(5);

    private const int KeyHashChars = 12;

    /// <summary>From the text as written, not with its pastes filled in: that changes when Claude Code clears its paste cache.</summary>
    public static string ClaudeHistoryKey(string? sessionId, long timestampMs, string display) =>
        $"c1:{sessionId ?? string.Empty}:{timestampMs}:{ShortHash(display)}";

    public static string CodexHistoryKey(string? sessionId, long unixSeconds, string text) =>
        $"x1:h:{sessionId ?? string.Empty}:{unixSeconds}:{ShortHash(text)}";

    /// <summary>
    /// A forked thread repeats its parent's prompts with the same ids and texts, and they must stay one. Short ids repeat in other
    /// threads, but with other texts.
    /// </summary>
    public static string CodexItemKey(string itemId, string text) => $"x1:i:{itemId}:{ShortHash(text)}";

    /// <summary>Without the thread, so that a fork's copy of a prompt stays one prompt.</summary>
    public static string CodexEventKey(long timestampMs, string text) => $"x1:e:{timestampMs}:{ShortHash(text)}";

    public static bool IsSlashCommand(string text)
    {
        var span = text.AsSpan().TrimStart();
        if (span.Length < 2 || span[0] != '/' || !char.IsAsciiLetter(span[1]))
        {
            return false;
        }

        foreach (var ch in span[1..])
        {
            if (char.IsWhiteSpace(ch))
            {
                return true;
            }

            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or ':' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    public static string ShortHash(string text)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(text), digest);
        return Convert.ToHexStringLower(digest)[..KeyHashChars];
    }
}
