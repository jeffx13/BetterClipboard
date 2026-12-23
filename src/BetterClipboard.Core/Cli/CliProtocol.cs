using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BetterClipboard.Core.Cli;

public static class CliCommands
{
    public const string List = "list";

    public const string Search = "search";

    public const string Grep = "grep";

    public const string Get = "get";

    public const string Copy = "copy";

    public const string Put = "put";

    public const string Pin = "pin";

    public const string Unpin = "unpin";

    public const string Delete = "delete";

    public const string Forget = "forget";

    public const string Title = "title";

    public const string Groups = "groups";

    public const string Group = "group";

    public const string Ungroup = "ungroup";

    public const string Wait = "wait";

    public const string Status = "status";

    public const string Prompts = "prompts";

    public const string Prompt = "prompt";

    public const string Export = "export";

    public const string Import = "import";
}

public static class CliErrorCodes
{
    public const string BadRequest = "bad_request";

    public const string NotFound = "not_found";

    public const string Unsupported = "unsupported";

    public const string Timeout = "timeout";

    /// <summary>Recording is paused, so no copy arrives.</summary>
    public const string Paused = "paused";

    public const string ClipboardBusy = "clipboard_busy";

    public const string TransferFailed = "transfer_failed";

    /// <summary>The app cannot be reached or does not accept bclip.</summary>
    public const string Unavailable = "unavailable";

    public const string Internal = "internal";
}

public sealed record CliRequest
{
    /// <summary>The oldest one that understands the request: an app that does not refuses it instead of answering something else.</summary>
    public int ProtocolVersion { get; init; } = 1;

    public string Command { get; init; } = string.Empty;

    public string? Query { get; init; }

    public string? Filter { get; init; }

    public int? Limit { get; init; }

    public int? Offset { get; init; }

    public DateTimeOffset? Since { get; init; }

    public long? Id { get; init; }

    /// <summary>For <c>delete</c>, <c>group</c> and <c>ungroup</c>; the other commands take one <c>Id</c>.</summary>
    public IReadOnlyList<long>? Ids { get; init; }

    /// <summary>A group's name, or its id.</summary>
    public string? Group { get; init; }

    public string? Sort { get; init; }

    public int? Recent { get; init; }

    public bool IgnoreCase { get; init; }

    public bool PlainText { get; init; }

    public bool Full { get; init; }

    public string? Format { get; init; }

    /// <summary>What <c>put</c> copies, or the title; an empty title takes the old one away.</summary>
    public string? Text { get; init; }

    public int? TimeoutSeconds { get; init; }

    public string? Agent { get; init; }

    public bool AllSends { get; init; }

    public string? Path { get; init; }

    public string? Password { get; init; }
}

public sealed record CliResponse
{
    public bool Ok { get; init; }

    public string? Error { get; init; }

    public string? ErrorCode { get; init; }

    public string? Message { get; init; }

    /// <summary>How many results there are, whatever the page; null while <c>grep</c> has not looked at every item.</summary>
    public int? Total { get; init; }

    /// <summary>Whether results follow after these.</summary>
    public bool? More { get; init; }

    public IReadOnlyList<CliItem>? Items { get; init; }

    public CliItem? Item { get; init; }

    public CliContent? Content { get; init; }

    public CliStatus? Status { get; init; }

    public int? Scanned { get; init; }

    public IReadOnlyList<CliPrompt>? Prompts { get; init; }

    public IReadOnlyList<CliGroup>? Groups { get; init; }

    public static CliResponse Fail(string code, string error) => new() { Ok = false, ErrorCode = code, Error = error };
}

public sealed record CliItem
{
    public long Id { get; init; }

    public string Kind { get; init; } = string.Empty;

    public string Preview { get; init; } = string.Empty;

    public string? Text { get; init; }

    public bool Pinned { get; init; }

    /// <summary>A grouped item is kept like a pinned one, so deleting it makes no room for others.</summary>
    public int? Groups { get; init; }

    public IReadOnlyList<string>? GroupNames { get; init; }

    public string? Source { get; init; }

    public string? SourcePath { get; init; }

    public string Origin { get; init; } = string.Empty;

    public DateTimeOffset FirstCopied { get; init; }

    public DateTimeOffset LastUsed { get; init; }

    public int UseCount { get; init; }

    public long SizeBytes { get; init; }

    public IReadOnlyList<string> Formats { get; init; } = [];

    public int? ImageWidth { get; init; }

    public int? ImageHeight { get; init; }

    public int? Paths { get; init; }

    public DateTimeOffset? LastRun { get; init; }

    public string? SourceTitle { get; init; }

    public DateTimeOffset? Edited { get; init; }

    public string? Title { get; init; }

    public CliFile? File { get; init; }

    public IReadOnlyList<CliMatch>? Matches { get; init; }
}

public sealed record CliFile
{
    public string Path { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string? Extension { get; init; }

    public string? Format { get; init; }

    public long? SizeBytes { get; init; }

    public DateTimeOffset? Created { get; init; }

    public DateTimeOffset? Modified { get; init; }
}

public sealed record CliPrompt
{
    public long Id { get; init; }

    public string Agent { get; init; } = string.Empty;

    public string Preview { get; init; } = string.Empty;

    public string? Text { get; init; }

    public DateTimeOffset LastSent { get; init; }

    public DateTimeOffset FirstSent { get; init; }

    public int Sends { get; init; }

    public string? Project { get; init; }

    public string? Session { get; init; }

    public int? Images { get; init; }

    public bool Command { get; init; }

    public int Length { get; init; }
}

/// <param name="Line">0 for the title.</param>
public sealed record CliMatch(int Line, string Text, bool? Title = null);

public sealed record CliGroup(long Id, string Name, long Items);

public sealed record CliContent
{
    public string Format { get; init; } = string.Empty;

    public string MediaType { get; init; } = string.Empty;

    public string? Text { get; init; }

    public IReadOnlyList<string>? Files { get; init; }

    public string? DataBase64 { get; init; }

    public long Bytes { get; init; }

    public IReadOnlyList<CliFormatInfo>? StoredFormats { get; init; }
}

public sealed record CliFormatInfo(string Name, long Bytes);

public sealed record CliStatus
{
    public string Version { get; init; } = string.Empty;

    public int ProtocolVersion { get; init; } = CliEndpoint.ProtocolVersion;

    public long Items { get; init; }

    public long Pinned { get; init; }

    public long TotalBytes { get; init; }

    public long Forgotten { get; init; }

    public bool CapturePaused { get; init; }

    public long Prompts { get; init; }

    public CliCaptureStats? Capture { get; init; }

    public CliBudget? Budget { get; init; }
}

public sealed record CliBudget
{
    public long UsedBytes { get; init; }

    public long? BudgetBytes { get; init; }

    public double? PercentUsed { get; init; }

    public long CountedItems { get; init; }

    public long ProtectedItems { get; init; }

    public long ProtectedBytes { get; init; }

    public int? KeepDays { get; init; }

    public long LargestItemBytes { get; init; }

    public long DatabaseBytes { get; init; }
}

public sealed record CliCaptureStats(long Notifications, long Read, long Captured, long Superseded, long SelfWrites, long LockedOut, long Recovered);

/// <summary>Generated at build time, for a fast start.</summary>
public static class CliJson
{
    /// <summary>For people and AI agents: "é" and "文" as they are, not as \u codes.</summary>
    private static readonly JsonSerializerOptions Indented = new(CliJsonContext.Default.Options) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Serialize(CliRequest request) => JsonSerializer.Serialize(request, CliJsonContext.Default.CliRequest);

    public static string Serialize(CliResponse response, bool indented = false) => indented
        ? JsonSerializer.Serialize(response, Indented)
        : JsonSerializer.Serialize(response, CliJsonContext.Default.CliResponse);

    public static CliRequest DeserializeRequest(string json) =>
        JsonSerializer.Deserialize(json, CliJsonContext.Default.CliRequest) ?? throw new JsonException("Empty request.");

    public static CliResponse DeserializeResponse(string json) =>
        JsonSerializer.Deserialize(json, CliJsonContext.Default.CliResponse) ?? throw new JsonException("Empty response.");
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CliRequest))]
[JsonSerializable(typeof(CliResponse))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
