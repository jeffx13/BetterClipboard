using System.Globalization;
using System.Text.Json;

namespace BetterClipboard.Core.Prompts;

/// <summary>What the first line of a session file says about it.</summary>
/// <param name="ExcludedAs">Why its prompts are not the user's own, such as <c>subagent</c> or <c>exec</c>; null when they are.</param>
public sealed record CodexThread(string Id, DateTimeOffset? StartedUtc, string? Cwd, string? ExcludedAs)
{
    public bool IsUserThread => ExcludedAs is null;
}

/// <summary>
/// Reads Codex's own history and its session files, which also hold the prompts typed in its app. Both have most prompts, so the
/// twins are merged.
/// </summary>
public static class CodexSessions
{
    public const string HistoryFileName = "history.jsonl";

    public const string SessionsFolder = "sessions";

    public const string ArchivedSessionsFolder = "archived_sessions";

    public const string CompressedSuffix = ".zst";

    public static bool IsSessionFileName(string? fileName) =>
        fileName is not null
        && fileName.StartsWith("rollout-", StringComparison.OrdinalIgnoreCase)
        && (fileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".jsonl" + CompressedSuffix, StringComparison.OrdinalIgnoreCase));

    public static string CanonicalName(string fileName) =>
        fileName.EndsWith(CompressedSuffix, StringComparison.OrdinalIgnoreCase) ? fileName[..^CompressedSuffix.Length] : fileName;

    public static string? ThreadIdFromFileName(string? fileName)
    {
        if (fileName is null)
        {
            return null;
        }

        var plain = CanonicalName(fileName);
        var stem = plain.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) ? plain[..^".jsonl".Length] : plain;
        return stem.Length >= 36 && Guid.TryParse(stem.AsSpan(stem.Length - 36), out _) ? stem[^36..] : null;
    }

    /// <summary>A session file without that line belongs to the user.</summary>
    public static CodexThread ReadThread(ReadOnlySpan<byte> firstLine, string? fileName)
    {
        var fallbackId = ThreadIdFromFileName(fileName) ?? fileName ?? string.Empty;
        if (firstLine.IsEmpty)
        {
            return new CodexThread(fallbackId, null, null, null);
        }

        try
        {
            using var document = JsonDocument.Parse(firstLine.ToArray());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new CodexThread(fallbackId, null, null, null);
            }

            // The meta is the payload of a "session_meta" line; the oldest files had it as the whole line.
            var meta = root.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object
                && StringOf(root, "type") == "session_meta" ? payload : root;
            var id = StringOf(meta, "id") ?? fallbackId;
            var started = TimeOf(StringOf(meta, "timestamp")) ?? TimeOf(StringOf(root, "timestamp"));
            return new CodexThread(id, started, StringOf(meta, "cwd"), ExclusionOf(meta));
        }
        catch (JsonException)
        {
            return new CodexThread(fallbackId, null, null, null);
        }
    }

    /// <summary>Looks at the bytes before anything is parsed: session files hold gigabytes that are no prompts.</summary>
    public static bool MayHoldPrompt(ReadOnlySpan<byte> line) =>
        line.IndexOf("\"UserMessage\""u8) >= 0 || line.IndexOf("\"user_message\""u8) >= 0;

    /// <returns>Null when the line holds no prompt of the user.</returns>
    public static AgentPrompt? ParseSessionLine(ReadOnlySpan<byte> line, CodexThread thread)
    {
        if (!thread.IsUserThread || !MayHoldPrompt(line))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(line.ToArray());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || StringOf(root, "type") != "event_msg"
                || !root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object
                || TimeOf(StringOf(root, "timestamp")) is not { } at)
            {
                return null;
            }

            switch (StringOf(payload, "type"))
            {
                case "item_completed"
                    when payload.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object
                        && StringOf(item, "type") == "UserMessage" && StringOf(item, "id") is { } itemId:
                {
                    var (text, images) = ReadInputs(item);
                    return string.IsNullOrWhiteSpace(text)
                        ? null
                        : new AgentPrompt(PromptSourceKind.CodexRollout, PromptRules.CodexItemKey(itemId, text), thread.Id, thread.Cwd, at, text, images, PromptRules.IsSlashCommand(text));
                }

                case "user_message":
                {
                    // Older builds also sent the injected instructions and environment as user messages, marked by a kind.
                    if (StringOf(payload, "kind") is { } kind && kind != "plain")
                    {
                        return null;
                    }

                    var text = StringOf(payload, "message");
                    if (string.IsNullOrWhiteSpace(text) || text.StartsWith("<user_instructions>", StringComparison.Ordinal)
                        || text.StartsWith("<environment_context>", StringComparison.Ordinal))
                    {
                        return null;
                    }

                    int images = CountOf(payload, "images") + CountOf(payload, "local_images");
                    return new AgentPrompt(PromptSourceKind.CodexRollout, PromptRules.CodexEventKey(at.ToUnixTimeMilliseconds(), text), thread.Id, thread.Cwd, at, text, images, PromptRules.IsSlashCommand(text));
                }

                default:
                    return null;
            }
        }
        catch (JsonException)
        {
            // A line torn by a crash, or cut by the length limit: not a prompt.
            return null;
        }
    }

    /// <returns>Null when the line holds no prompt.</returns>
    public static AgentPrompt? ParseHistoryLine(ReadOnlySpan<byte> line)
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
                || StringOf(root, "text") is not { } text || string.IsNullOrWhiteSpace(text)
                || !root.TryGetProperty("ts", out var tsElement) || !tsElement.TryGetInt64(out long seconds)
                || seconds <= 0 || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            {
                return null;
            }

            var session = StringOf(root, "session_id");
            return new AgentPrompt(PromptSourceKind.CodexHistory, PromptRules.CodexHistoryKey(session, seconds, text), session, null,
                DateTimeOffset.FromUnixTimeSeconds(seconds), text, 0, PromptRules.IsSlashCommand(text));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ExclusionOf(JsonElement meta)
    {
        var threadSource = StringOf(meta, "thread_source");
        if (threadSource is "subagent" or "guardian_review" or "memory_consolidation")
        {
            return threadSource;
        }

        if (!meta.TryGetProperty("source", out var source))
        {
            return null;
        }

        if (source.ValueKind == JsonValueKind.String)
        {
            // cli, vscode (also the app) and unknown future front-ends are people; exec and mcp are programs.
            return source.GetString() is "exec" or "mcp" ? source.GetString() : null;
        }

        if (source.ValueKind == JsonValueKind.Object)
        {
            // {"custom": "client"} is a front-end someone built on Codex's app server: a person types there too.
            foreach (var property in source.EnumerateObject())
            {
                return property.Name is "subagent" or "internal" ? property.Name : null;
            }
        }

        return null;
    }

    private static (string Text, int Images) ReadInputs(JsonElement item)
    {
        if (!item.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return (string.Empty, 0);
        }

        var text = new System.Text.StringBuilder();
        int images = 0;
        foreach (var input in content.EnumerateArray())
        {
            switch (StringOf(input, "type"))
            {
                case "text":
                    text.Append(StringOf(input, "text"));
                    break;
                case "image" or "local_image" or "localImage":
                    images++;
                    break;
            }
        }

        return (text.ToString(), images);
    }

    private static int CountOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.GetArrayLength() : 0;

    private static DateTimeOffset? TimeOf(string? value) =>
        value is not null && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
            ? at
            : null;

    private static string? StringOf(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text
            ? text
            : null;
}
