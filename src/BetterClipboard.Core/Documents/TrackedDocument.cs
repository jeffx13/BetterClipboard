using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Documents;

/// <summary>One version of a document that is followed while it changes, such as an unsaved Notepad++ tab. Scope and Key stay the same.</summary>
public sealed record TrackedDocument(string Scope, string Key, string? Title, ClipCapture Capture);

public enum TrackedDocumentOutcomeKind
{
    /// <summary>The document was seen for the first time (or its entry was gone) and its text became an entry, new or a duplicate's.</summary>
    Created,

    Updated,

    /// <summary>The old item keeps its text: too much of it was lost, or something else holds the item too.</summary>
    NewCopy,

    /// <summary>The text is the one recorded last: nothing was written (a new name may have been).</summary>
    Unchanged,

    /// <summary>The user deleted this text before. Nothing is stored, but the document is remembered with it.</summary>
    Suppressed,

    /// <summary>The history's rules rejected the text (paused, ignored app, too large, not text, forgotten forever): nothing was written.</summary>
    Skipped,
}

/// <param name="PreviousEntryId">After <c>NewCopy</c>: the item that keeps the version before.</param>
public sealed record TrackedDocumentOutcome(TrackedDocumentOutcomeKind Kind, ClipEntry? Entry, long? PreviousEntryId = null, bool IsNewEntry = false)
{
    /// <summary>An outcome without an entry (<see cref="TrackedDocumentOutcomeKind.Skipped"/>).</summary>
    public static TrackedDocumentOutcome Skipped { get; } = new(TrackedDocumentOutcomeKind.Skipped, null);
}

