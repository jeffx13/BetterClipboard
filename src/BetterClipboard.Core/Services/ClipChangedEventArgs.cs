using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Services;

public enum ClipChangeKind
{
    Added,
    Updated,
    Removed,

    /// <summary>Many entries changed at once: read everything again.</summary>
    Reset,
}

/// <param name="entry">The entry as it is now, when one was added or updated.</param>
/// <param name="entryId">The entry that was removed.</param>
/// <param name="capture">What was recorded, if that changed the entry.</param>
public sealed class ClipChangedEventArgs(ClipChangeKind kind, ClipEntry? entry = null, long? entryId = null, ClipCapture? capture = null) : EventArgs
{
    public ClipChangeKind Kind { get; } = kind;

    public ClipEntry? Entry { get; } = entry;

    /// <summary>The added, updated or removed entry; null for a reset.</summary>
    public long? EntryId { get; } = entryId ?? entry?.Id;

    /// <summary>What was recorded; null for a paste, a pin, a title and all other changes of what is there.</summary>
    public ClipCapture? Capture { get; } = capture;
}
