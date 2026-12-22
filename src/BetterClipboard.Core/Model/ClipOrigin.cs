namespace BetterClipboard.Core.Model;

/// <summary>
/// Stored as numbers: append only, never renumber. A new copy moves an existing item to the top; imports, which run at every start,
/// leave it in place.
/// </summary>
public enum ClipOrigin
{
    Captured = 0,

    /// <summary>Imported from the WinRT <c>Clipboard.GetHistoryItemsAsync()</c> history (Win+V).</summary>
    WindowsHistory = 1,

    /// <summary>Imported by decrypting Windows' on-disk pinned store (<c>...\Clipboard\Pinned</c>).</summary>
    WindowsPinned = 2,

    /// <summary>New like a copy, but found again by every start's catch-up, so it never brings back what was deleted.</summary>
    ShareX = 3,

    /// <summary>Only runs newer than the last look at Windows' list.</summary>
    RunDialog = 4,

    /// <summary>The list Windows already had: an import, which brings back nothing that was deleted.</summary>
    RunDialogHistory = 5,

    /// <summary>Picked by hand, like the next four, so it behaves like a copy.</summary>
    Everything = 6,

    PowerShell = 7,

    Cmd = 8,

    ClaudeCode = 9,

    Codex = 10,

    /// <summary>Like a ShareX screenshot.</summary>
    WindowsScreenshot = 11,

    /// <summary>New like a copy, but every start reads the tabs again, so it never brings back what was deleted.</summary>
    NotepadPlusPlusTab = 12,

    NotepadPlusPlusFile = 13,

    /// <summary>Saved from the editor: neither a pause nor the ignored apps keep it out.</summary>
    Edited = 14,
}
