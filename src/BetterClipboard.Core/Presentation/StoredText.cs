using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Shells;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Presentation;

/// <summary>Says what is never touched and what is recorded again afterwards.</summary>
public static class StoredText
{
    public static string LabelOf(string partId) => partId switch
    {
        "sharex.saved" => UiText.Translate("Screenshots ShareX saved"),
        "sharex.copied" => UiText.Translate("Copied by ShareX"),
        "snipping.saved" => UiText.Translate("Screenshots Windows saved"),
        "snipping.copied" => UiText.Translate("Copied by Snipping Tool or Win+PrtScn"),
        "npp.tabs" => UiText.Translate("Versions of unsaved tabs"),
        "npp.files" => UiText.Translate("Paths of files opened in Notepad++"),
        "npp.copied" => UiText.Translate("Copied in Notepad++"),
        "everything.kept" => UiText.Translate("Picks you kept from the tab"),
        "everything.copied" => UiText.Translate("Copied in Everything"),
        "everything.hidden" => UiText.Translate("Picks you hid (they show in the tab again)"),
        "run.recorded" => UiText.Translate("Commands run with Win+R"),
        "run.copied" => UiText.Translate("Copied first, then run with Win+R"),
        "pwsh.kept" or "cmd.kept" => UiText.Translate("Commands you kept from the tab"),
        "pwsh.hidden" or "cmd.hidden" => UiText.Translate("Commands you hid (they show in the tab again)"),
        "cmd.list" => UiText.Translate("Commands kept from Command Prompt windows"),
        "claude.archive" or "codex.archive" => UiText.Translate("Archived prompts"),
        "claude.kept" or "codex.kept" => UiText.Translate("Prompts you kept from the tab"),
        "claude.copied" => UiText.Translate("Copied in Claude Code"),
        StoredData.ProtectedPartId => UiText.Translate("Pinned or in a group"),
        _ => partId,
    };

    public static string SwitchTitleOf(StoredSource source) => source switch
    {
        StoredSource.ShareX => "ShareX",
        StoredSource.Snipping => UiText.Translate("Snipping Tool"),
        StoredSource.NotepadPlusPlusTabs => UiText.Translate("Notepad++ tabs"),
        StoredSource.NotepadPlusPlusFiles => UiText.Translate("Notepad++ files"),
        StoredSource.Everything => "Everything",
        StoredSource.RunHistory => UiText.Translate("Run"),
        StoredSource.PowerShell => "PowerShell",
        StoredSource.Cmd => UiText.Translate("Command Prompt"),
        StoredSource.ClaudeCode => "Claude Code",
        StoredSource.Codex => "Codex",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Not a stored source."),
    };

    public static string NoteOf(StoredSource source) => source switch
    {
        StoredSource.ShareX => UiText.Translate("ShareX's own screenshots stay in its folders: only BetterClipboard's copies are deleted, and the next catch-up does not bring them back. New screenshots are recorded while the switch is on."),
        StoredSource.Snipping => UiText.Translate("Your Screenshots folder is not touched: only BetterClipboard's copies are deleted, and the next catch-up does not bring them back. New screenshots and snips are recorded while the switch is on."),
        StoredSource.NotepadPlusPlusTabs => UiText.Translate("Notepad++'s tabs and backup files are not touched. A tab's current text is not recorded again until it changes."),
        StoredSource.NotepadPlusPlusFiles => UiText.Translate("The files themselves are not touched. A file you open in Notepad++ again is recorded again while the switch is on."),
        StoredSource.Everything => UiText.Translate("Everything's own run history is not touched: the tab still lists the files you opened in Everything."),
        StoredSource.RunHistory => UiText.Translate("Windows' own Win+R list is not touched and is not imported again. Commands you run from now on are recorded while the switch is on."),
        StoredSource.PowerShell => UiText.Translate("PowerShell's history file is not touched: the tab still lists the commands in it."),
        StoredSource.Cmd => UiText.Translate("Open Command Prompt windows are not touched: the tab shows what they hold while they are open. Commands typed from now on are kept while the switch is on."),
        StoredSource.ClaudeCode => UiText.Translate("Claude Code's own files are not touched. While the switch is on, what Claude Code still has is read again right away: turn the switch off below to keep it out."),
        StoredSource.Codex => UiText.Translate("Codex's own files are not touched. While the switch is on, what Codex still has is read again right away: turn the switch off below to keep it out."),
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Not a stored source."),
    };
}
