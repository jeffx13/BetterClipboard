namespace BetterClipboard.Core.Storage;

public enum ClipFilter
{
    All = 0,

    Pinned = 1,

    Text = 2,

    Images = 3,

    Links = 4,

    /// <summary>Copied files, and texts that are nothing but paths.</summary>
    Files = 5,

    ShareX = 6,

    Run = 7,

    /// <summary>The files Everything finds are not in the history, so this lists only the stored ones.</summary>
    Everything = 8,

    /// <summary>The commands in PowerShell's own file are not in the history, so this lists only the stored ones.</summary>
    PowerShell = 9,

    Cmd = 10,

    /// <summary>The prompts in the archive are not in the history, so this lists only the stored ones.</summary>
    ClaudeCode = 11,

    Codex = 12,

    Snipping = 13,

    NotepadPlusPlus = 14,
}

public sealed record ClipQuery
{
    public string? SearchText { get; init; }

    public SearchOptions SearchOptions { get; init; }

    public ClipFilter Filter { get; init; } = ClipFilter.All;

    public int Offset { get; init; }

    public int Limit { get; init; } = 100;

    public bool PinnedFirst { get; init; } = true;

    /// <summary>By stored size instead of by time; pinned items are then not first.</summary>
    public bool LargestFirst { get; init; }

    /// <summary>Compared with the last use, so an old item copied again counts as new.</summary>
    public DateTimeOffset? UsedSince { get; init; }

    public long? GroupId { get; init; }

    /// <summary>The search as other keyboard layouts would have typed it.</summary>
    public IReadOnlyList<string>? SearchAlternates { get; init; }

    /// <summary>Left out: the user cleared these and can still bring them back.</summary>
    public ClearedEntries? Except { get; init; }
}

/// <summary>What a clear takes away: each entry as it was used last then. One that is copied or used again since is not meant any more.</summary>
public sealed class ClearedEntries(IReadOnlyDictionary<long, long> lastUsed, DateTimeOffset at)
{
    public DateTimeOffset At => at;

    public int Count => lastUsed.Count;

    public bool Contains(long id, long lastUsedUtc) => lastUsed.TryGetValue(id, out long then) && then == lastUsedUtc;
}
