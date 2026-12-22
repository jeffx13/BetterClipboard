using BetterClipboard.Core.Content;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Everything;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Shells;

namespace BetterClipboard.App;

/// <summary>An item of another app's own list that the history does not hold: a file opened in Everything, a typed command, a sent prompt.</summary>
public abstract class OutsideItem
{
    /// <summary>What the panel shows of it. Its id is 0.</summary>
    public required ClipEntry Entry { get; init; }

    public required SourceAppInfo Source { get; init; }

    /// <summary>Its name among the unsaved edits.</summary>
    public required string DraftKey { get; init; }

    public abstract string Caption(DateTimeOffset now);

    public abstract Task<IReadOnlyList<ClipFormatData>> FormatsAsync(ClipHistoryService history, bool plainText);

    /// <summary>Takes it off its list until it is used again.</summary>
    public abstract Task HideAsync(ClipHistoryService history);

    /// <summary>Takes it off its list and keeps every later copy of it out of the history.</summary>
    public abstract Task ForgetAsync(ClipHistoryService history);

    private protected static ClipEntry TextEntry(string preview, string hash, long length, ClipOrigin origin, SourceAppInfo source, DateTimeOffset? used) => new()
    {
        Kind = ClipKind.Text,
        Preview = preview,
        ContentHash = hash,
        SizeBytes = length * 2,
        FormatNames = [ClipFormatNames.UnicodeText],
        Origin = origin,
        SourceAppName = source.DisplayName,
        LastUsedUtc = used ?? DateTimeOffset.MinValue,
    };
}

/// <summary>A file or folder opened from Everything's results.</summary>
public sealed class OpenedFile(EverythingPick pick) : OutsideItem
{
    public EverythingPick Pick { get; } = pick;

    public static OpenedFile From(EverythingPick pick, string? program)
    {
        return new OpenedFile(pick)
        {
            Entry = new ClipEntry
            {
                Kind = ClipKind.Files,
                Preview = pick.Folder is { Length: > 0 } folder ? $"{pick.Name}\n{folder}" : pick.Name,
                ContentHash = pick.FilesHash,
                FormatNames = [ClipFormatNames.HDrop],
                Origin = ClipOrigin.Everything,
                SourceAppName = "Everything",
                LastUsedUtc = pick.LastOpened ?? DateTimeOffset.MinValue,
            },
            Source = new SourceAppInfo("Everything", program, "Everything"),
            DraftKey = EditDrafts.PickKey(pick.FilesHash),
        };
    }

    public override string Caption(DateTimeOffset now) => CardCaption.For(Pick, now);

    public override Task<IReadOnlyList<ClipFormatData>> FormatsAsync(ClipHistoryService history, bool plainText) =>
        Task.FromResult(ReplayFormats.ForFiles([Pick.FullPath], plainText));

    public override async Task HideAsync(ClipHistoryService history)
    {
        var hidden = EverythingTab.ParseHidden(await history.GetStateValueAsync(EverythingTab.HiddenStateName));
        await history.SetStateValueAsync(EverythingTab.HiddenStateName, EverythingTab.FormatHidden(EverythingTab.Hide(hidden, Pick, DateTimeOffset.UtcNow)));
    }

    public override Task ForgetAsync(ClipHistoryService history) => history.ForgetFilesAsync([Pick.FullPath], Source.DisplayName);
}

/// <summary>A command typed in PowerShell or the Command Prompt.</summary>
public sealed class TypedCommand(ShellCommand command) : OutsideItem
{
    public ShellCommand Command { get; } = command;

    public static TypedCommand From(ShellCommand command)
    {
        return new TypedCommand(command)
        {
            Entry = TextEntry(
                ContentClassifier.BuildTextPreview(command.ClipboardText), command.ContentHash, command.ClipboardText.Length,
                ShellSources.OriginOf(command.Shell), new SourceAppInfo(command.Source, null, command.Source), command.LastSeen),
            Source = ShellSources.For(command.Shell),
            DraftKey = EditDrafts.CommandKey(command.Shell, command.ContentHash),
        };
    }

    public override string Caption(DateTimeOffset now) => CardCaption.For(Command, now);

    public override Task<IReadOnlyList<ClipFormatData>> FormatsAsync(ClipHistoryService history, bool plainText) =>
        Task.FromResult(ClipEdits.TextFormats(Command.ClipboardText));

    public override async Task HideAsync(ClipHistoryService history)
    {
        string name = ShellTab.HiddenStateName(Command.Shell);
        var hidden = ShellTab.ParseHidden(await history.GetStateValueAsync(name));
        await history.SetStateValueAsync(name, ShellTab.FormatHidden(ShellTab.Hide(hidden, Command.ContentHash, Command.Count)));
    }

    public override Task ForgetAsync(ClipHistoryService history) => history.ForgetTextAsync(Command.ClipboardText, Command.Source);
}

/// <summary>A prompt sent to Claude Code or Codex.</summary>
public sealed class SentPrompt(PromptSummary prompt) : OutsideItem
{
    public PromptSummary Prompt { get; } = prompt;

    public static SentPrompt From(PromptSummary prompt)
    {
        var source = PromptAgents.SourceOf(prompt.Agent);
        return new SentPrompt(prompt)
        {
            Entry = TextEntry(prompt.Preview, prompt.TextHash, prompt.TextLength, PromptAgents.OriginOf(prompt.Agent), source, prompt.LastSentUtc),
            Source = source,
            DraftKey = EditDrafts.PromptKey(prompt.Agent, prompt.TextHash),
        };
    }

    public override string Caption(DateTimeOffset now) => CardCaption.For(Prompt, now);

    public override async Task<IReadOnlyList<ClipFormatData>> FormatsAsync(ClipHistoryService history, bool plainText) =>
        await TextAsync(history) is { } text ? ClipEdits.TextFormats(text) : [];

    public override Task HideAsync(ClipHistoryService history) => history.DeletePromptsAsync(Prompt.Agent, Prompt.TextHash);

    public override async Task ForgetAsync(ClipHistoryService history)
    {
        if (await TextAsync(history) is { } text)
        {
            await history.ForgetTextAsync(text, Source.DisplayName);
        }
    }

    private async Task<string?> TextAsync(ClipHistoryService history) =>
        (Prompt.Text ?? (await history.GetPromptAsync(Prompt.Id))?.Text) is { } text ? ShellCommand.ToClipboardText(text) : null;
}
