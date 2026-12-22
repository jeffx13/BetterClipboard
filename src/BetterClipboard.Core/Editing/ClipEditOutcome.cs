using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Editing;

public sealed record ClipEditRequest(ClipCapture Capture, long? EntryId, bool AsCopy);

public enum ClipEditOutcomeKind
{
    InPlace,

    Merged,

    Copied,

    Unchanged,

    Forgotten,

    TooLarge,

    Empty,

    NotStorable,
}

public sealed record ClipEditOutcome(ClipEditOutcomeKind Kind, ClipEntry? Entry = null, long? RemovedId = null)
{
    public bool Saved => Kind is ClipEditOutcomeKind.InPlace or ClipEditOutcomeKind.Merged or ClipEditOutcomeKind.Copied or ClipEditOutcomeKind.Unchanged;
}
