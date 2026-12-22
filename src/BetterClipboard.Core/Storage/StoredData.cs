using BetterClipboard.Core.Everything;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Shells;

namespace BetterClipboard.Core.Storage;

public enum StoredSource
{
    ShareX,

    Snipping,

    NotepadPlusPlusTabs,

    NotepadPlusPlusFiles,

    Everything,

    RunHistory,

    PowerShell,

    Cmd,

    ClaudeCode,

    Codex,
}

public enum StoredPartKind
{
    Entries,

    PromptArchive,

    KeptCommands,

    /// <summary>Emptied, so that what the list hides shows again.</summary>
    HiddenList,
}

public enum StoredProtection
{
    Unprotected,

    /// <summary>Pinned items and items in a group stay, unless the user ticks them.</summary>
    Protected,
}

/// <summary>One slice of the history: the items a tab lists, narrowed by where they came from and whether they are protected.</summary>
/// <param name="Origins">Null for every origin.</param>
public sealed record StoredSelection(
    ClipFilter Filter,
    IReadOnlyList<ClipOrigin>? Origins = null,
    bool ExcludeOrigins = false,
    StoredProtection Protection = StoredProtection.Unprotected);

/// <summary>One row of the dialog "Delete stored…".</summary>
/// <param name="Selections">The slices whose items it counts and deletes; empty for the other kinds.</param>
public sealed record StoredPart(
    string Id,
    StoredPartKind Kind,
    bool SelectedByDefault,
    IReadOnlyList<StoredSelection> Selections,
    string? StateName = null,
    PromptAgent? Agent = null);

/// <summary>
/// What each app list has stored, in the parts its dialog shows. The parts with items make up exactly what the tab lists; the files
/// of the other app are never touched.
/// </summary>
public static class StoredData
{
    public const string ProtectedPartId = "protected";

    private static readonly ClipOrigin[] RunOrigins = [ClipOrigin.RunDialog, ClipOrigin.RunDialogHistory];

    private static readonly ClipOrigin[] NotepadPlusPlusOrigins = [ClipOrigin.NotepadPlusPlusTab, ClipOrigin.NotepadPlusPlusFile];

    public static IReadOnlyList<StoredSource> Sources { get; } = Enum.GetValues<StoredSource>();

    public static IReadOnlyList<StoredPart> PartsOf(StoredSource source) => source switch
    {
        StoredSource.ShareX => WithProtected(
            Entries("sharex.saved", new StoredSelection(ClipFilter.ShareX, [ClipOrigin.ShareX])),
            Entries("sharex.copied", new StoredSelection(ClipFilter.ShareX, [ClipOrigin.ShareX], ExcludeOrigins: true))),
        StoredSource.Snipping => WithProtected(
            Entries("snipping.saved", new StoredSelection(ClipFilter.Snipping, [ClipOrigin.WindowsScreenshot])),
            Entries("snipping.copied", new StoredSelection(ClipFilter.Snipping, [ClipOrigin.WindowsScreenshot], ExcludeOrigins: true))),
        StoredSource.NotepadPlusPlusTabs => WithProtected(
            Entries("npp.tabs", new StoredSelection(ClipFilter.NotepadPlusPlus, [ClipOrigin.NotepadPlusPlusTab])),
            Entries("npp.copied", new StoredSelection(ClipFilter.NotepadPlusPlus, NotepadPlusPlusOrigins, ExcludeOrigins: true))),
        StoredSource.NotepadPlusPlusFiles => WithProtected(
            Entries("npp.files", new StoredSelection(ClipFilter.NotepadPlusPlus, [ClipOrigin.NotepadPlusPlusFile])),
            Entries("npp.copied", new StoredSelection(ClipFilter.NotepadPlusPlus, NotepadPlusPlusOrigins, ExcludeOrigins: true))),
        StoredSource.Everything => WithProtected(
            [Entries("everything.kept", new StoredSelection(ClipFilter.Everything, [ClipOrigin.Everything])),
             Entries("everything.copied", new StoredSelection(ClipFilter.Everything, [ClipOrigin.Everything], ExcludeOrigins: true))],
            [new StoredPart("everything.hidden", StoredPartKind.HiddenList, SelectedByDefault: false, [], StateName: EverythingTab.HiddenStateName)]),
        StoredSource.RunHistory => WithProtected(
            Entries("run.recorded", new StoredSelection(ClipFilter.Run, RunOrigins)),
            Entries("run.copied", new StoredSelection(ClipFilter.Run, RunOrigins, ExcludeOrigins: true))),
        StoredSource.PowerShell => WithProtected(
            [Entries("pwsh.kept", new StoredSelection(ClipFilter.PowerShell))],
            [new StoredPart("pwsh.hidden", StoredPartKind.HiddenList, SelectedByDefault: false, [], StateName: ShellTab.HiddenStateName(ShellKind.PowerShell))]),
        StoredSource.Cmd => WithProtected(
            [new StoredPart("cmd.list", StoredPartKind.KeptCommands, SelectedByDefault: true, [], StateName: CmdHistory.KeptStateName),
             Entries("cmd.kept", new StoredSelection(ClipFilter.Cmd))],
            [new StoredPart("cmd.hidden", StoredPartKind.HiddenList, SelectedByDefault: false, [], StateName: ShellTab.HiddenStateName(ShellKind.Cmd))]),
        StoredSource.ClaudeCode => WithProtected(
            [new StoredPart("claude.archive", StoredPartKind.PromptArchive, SelectedByDefault: true, [], Agent: PromptAgent.ClaudeCode),
             Entries("claude.kept", new StoredSelection(ClipFilter.ClaudeCode, [ClipOrigin.ClaudeCode])),
             Entries("claude.copied", new StoredSelection(ClipFilter.ClaudeCode, [ClipOrigin.ClaudeCode], ExcludeOrigins: true))],
            []),
        StoredSource.Codex => WithProtected(
            [new StoredPart("codex.archive", StoredPartKind.PromptArchive, SelectedByDefault: true, [], Agent: PromptAgent.Codex),
             Entries("codex.kept", new StoredSelection(ClipFilter.Codex))],
            []),
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Not a stored source."),
    };

    public static ClipFilter TabOf(StoredSource source) => source switch
    {
        StoredSource.ShareX => ClipFilter.ShareX,
        StoredSource.Snipping => ClipFilter.Snipping,
        StoredSource.NotepadPlusPlusTabs or StoredSource.NotepadPlusPlusFiles => ClipFilter.NotepadPlusPlus,
        StoredSource.Everything => ClipFilter.Everything,
        StoredSource.RunHistory => ClipFilter.Run,
        StoredSource.PowerShell => ClipFilter.PowerShell,
        StoredSource.Cmd => ClipFilter.Cmd,
        StoredSource.ClaudeCode => ClipFilter.ClaudeCode,
        StoredSource.Codex => ClipFilter.Codex,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Not a stored source."),
    };

    private static StoredPart Entries(string id, StoredSelection selection) => new(id, StoredPartKind.Entries, SelectedByDefault: true, [selection]);

    private static IReadOnlyList<StoredPart> WithProtected(params StoredPart[] parts) => WithProtected(parts, []);

    private static IReadOnlyList<StoredPart> WithProtected(IReadOnlyList<StoredPart> parts, IReadOnlyList<StoredPart> after)
    {
        var protectedSlices = parts
            .Where(p => p.Kind == StoredPartKind.Entries)
            .SelectMany(p => p.Selections)
            .Select(s => s with { Protection = StoredProtection.Protected })
            .ToArray();
        var all = new List<StoredPart>(parts);
        if (protectedSlices.Length > 0)
        {
            all.Add(new StoredPart(ProtectedPartId, StoredPartKind.Entries, SelectedByDefault: false, protectedSlices));
        }

        all.AddRange(after);
        return all;
    }
}

public sealed record StoredCount(StoredPart Part, long Count);
