using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BetterClipboard.Core.Prompts;

/// <summary>Reads <c>history.jsonl</c> in <c>~/.claude</c>, one line at a time.</summary>
public static partial class ClaudeCodeHistory
{
    public const string FileName = "history.jsonl";

    private const string PasteCacheFolder = "paste-cache";

    /// <returns>Null for a line that is no prompt.</returns>
    public static AgentPrompt? Parse(ReadOnlySpan<byte> line, Func<string, string?> resolvePaste)
    {
        if (line.IsEmpty)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(line.ToArray());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("display", out var displayElement) || displayElement.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("timestamp", out var timeElement) || !timeElement.TryGetInt64(out long timestamp)
                || timestamp <= 0 || timestamp > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            {
                return null;
            }

            var display = displayElement.GetString()!;
            var session = StringOf(root, "sessionId");
            var project = StringOf(root, "project");
            var pastes = root.TryGetProperty("pastedContents", out var pasteElement) && pasteElement.ValueKind == JsonValueKind.Object
                ? ReadPastes(pasteElement)
                : new Dictionary<int, PastedText>();
            var (text, images) = Expand(display, pastes, resolvePaste);
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            return new AgentPrompt(
                PromptSourceKind.ClaudeHistory,
                PromptRules.ClaudeHistoryKey(session, timestamp, display),
                session,
                project,
                DateTimeOffset.FromUnixTimeMilliseconds(timestamp),
                text,
                images,
                PromptRules.IsSlashCommand(display));
        }
        catch (JsonException)
        {
            // A torn or hand-edited line: Claude Code itself skips such lines ("Skipping malformed history line").
            return null;
        }
    }

    public static (string Text, int Images) Expand(string display, IReadOnlyDictionary<int, PastedText> pastes, Func<string, string?> resolvePaste)
    {
        int images = 0;
        var text = Placeholder().Replace(display, match =>
        {
            var kind = match.Groups["kind"].Value;
            if (kind == "Image")
            {
                images++;
                return match.Value;
            }

            if (kind is not ("Pasted text" or "...Truncated text")
                || !int.TryParse(match.Groups["id"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
                || !pastes.TryGetValue(id, out var paste))
            {
                return match.Value;
            }

            // Inline text first; a hash only when the text was kept beside the history (and is still there).
            return paste.Content ?? (paste.ContentHash is { } hash ? resolvePaste(hash) : null) ?? match.Value;
        });
        return (text, images);
    }

    /// <returns>Null for anything but hex digits, so that a changed file cannot point outside the folder.</returns>
    public static string? PasteCachePath(string configFolder, string contentHash)
    {
        return contentHash.Length is >= 8 and <= 64 && contentHash.All(char.IsAsciiHexDigit)
            ? Path.Combine(configFolder, PasteCacheFolder, contentHash + ".txt")
            : null;
    }

    private static Dictionary<int, PastedText> ReadPastes(JsonElement element)
    {
        var pastes = new Dictionary<int, PastedText>();
        foreach (var property in element.EnumerateObject())
        {
            var value = property.Value;
            if (value.ValueKind != JsonValueKind.Object
                || !int.TryParse(property.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
                || StringOf(value, "type") is not "text")
            {
                continue;
            }

            pastes[id] = new PastedText(
                value.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String ? content.GetString() : null,
                StringOf(value, "contentHash"));
        }

        return pastes;
    }

    private static string? StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    [GeneratedRegex(@"\[(?<kind>Pasted text|Image|Audio|\.\.\.Truncated text) #(?<id>\d{1,9})(?: \+\d{1,9} lines)?\.*\]", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();
}

/// <param name="ContentHash">The name of the file in Claude Code's paste cache that holds the text instead.</param>
public sealed record PastedText(string? Content, string? ContentHash);
