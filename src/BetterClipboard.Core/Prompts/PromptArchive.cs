using System.Globalization;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Prompts;

/// <summary>
/// What one reading of a file brought. Prompts and checkpoint are stored in one transaction, so that the checkpoint never gets
/// ahead. While recording is paused only the checkpoint moves: these prompts are never recorded.
/// </summary>
public sealed record PromptBatch
{
    public required PromptAgent Agent { get; init; }

    public required PromptSourceKind Kind { get; init; }

    public required string FileKey { get; init; }

    public required string Path { get; init; }

    public required TailCheckpoint Checkpoint { get; init; }

    public IReadOnlyList<AgentPrompt> Prompts { get; init; } = [];

    public bool IsImport { get; init; }

    public bool SkipPrompts { get; init; }

    /// <summary>Set when the file was read again from its start: up to this time everything is known already.</summary>
    public DateTimeOffset? RewrittenAfterUtc { get; init; }

    public CodexThread? Thread { get; init; }
}

public sealed record PromptIngestResult(int Added, int Merged, int Skipped)
{
    public static readonly PromptIngestResult None = new(0, 0, 0);
}

public sealed record PromptFile(PromptAgent Agent, PromptSourceKind Kind, string FileKey, string Path, TailCheckpoint Checkpoint, CodexThread? Thread);

/// <summary>One row for each text, or one for each time it was sent.</summary>
public sealed record PromptQuery
{
    public PromptAgent? Agent { get; init; }

    public string? SearchText { get; init; }

    public SearchOptions SearchOptions { get; init; }

    public bool Distinct { get; init; } = true;

    public int Offset { get; init; }

    public int Limit { get; init; } = 60;

    public DateTimeOffset? SentSince { get; init; }

    /// <summary>The search as other keyboard layouts would have typed it.</summary>
    public IReadOnlyList<string>? SearchAlternates { get; init; }
}

public sealed record PromptSummary
{
    public required long Id { get; init; }

    public required PromptAgent Agent { get; init; }

    public required string TextHash { get; init; }

    public required string Preview { get; init; }

    public string? Project { get; init; }

    public string? SessionId { get; init; }

    public required DateTimeOffset LastSentUtc { get; init; }

    public required DateTimeOffset FirstSentUtc { get; init; }

    public required int Sends { get; init; }

    public int ImageCount { get; init; }

    public bool IsCommand { get; init; }

    public int TextLength { get; init; }

    public string? Text { get; init; }

    public double? SearchQuality { get; init; }
}

public sealed record PromptStats(long Sends, long Distinct, long Files)
{
    public static readonly PromptStats Empty = new(0, 0, 0);
}

public static class PromptArchiveState
{
    public static string ImportedStateName(PromptAgent agent) => $"prompts.{PromptAgents.WireName(agent)}.imported";

    public static string FormatImported(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
