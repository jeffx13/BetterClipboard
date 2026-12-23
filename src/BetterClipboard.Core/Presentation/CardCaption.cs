using BetterClipboard.Core.Content;
using BetterClipboard.Core.Everything;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Shells;

namespace BetterClipboard.Core.Presentation;

/// <summary>The small line under an item: where it came from, when, and what it is.</summary>
public static class CardCaption
{
    public static string For(ClipEntry entry, DateTimeOffset? newerTime, DateTimeOffset now)
    {
        var used = newerTime is { } newer && newer > entry.LastUsedUtc ? newer : entry.LastUsedUtc;
        return Join(
            string.IsNullOrWhiteSpace(entry.SourceAppName) ? null : SourceNames.Display(entry.SourceAppName),
            entry.SourceTitle,
            RelativeTimeFormatter.Format(used, now),
            entry.EditedUtc is { } edited && edited > entry.LastUsedUtc ? UiText.Format($"edited {RelativeTimeFormatter.Format(edited, now)}")
                : entry.Origin == ClipOrigin.Edited ? UiText.Translate("edited")
                : null,
            Details(entry));
    }

    public static string For(EverythingPick pick, DateTimeOffset now)
    {
        return Join(
            "Everything",
            Time(pick.LastOpened, now),
            UiText.Plural(pick.RunCount, $"opened once", $"opened {pick.RunCount:N0} times"));
    }

    public static string For(PromptSummary prompt, DateTimeOffset now)
    {
        return Join(
            PromptAgents.NameOf(prompt.Agent),
            FolderName(prompt.Project),
            Time(prompt.LastSentUtc, now),
            prompt.Sends > 1 ? UiText.Plural(prompt.Sends, $"sent once", $"sent {prompt.Sends:N0} times") : null,
            prompt.ImageCount > 0 ? UiText.Plural(prompt.ImageCount, $"{prompt.ImageCount:N0} image", $"{prompt.ImageCount:N0} images") : null);
    }

    public static string For(ShellCommand command, DateTimeOffset now)
    {
        return Join(
            SourceNames.Display(command.Source),
            Time(command.LastSeen, now),
            UiText.Plural(command.Count, $"typed once", $"typed {command.Count:N0} times"));
    }

    private static string Join(params string?[] parts) => UiText.JoinLine(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!));

    private static string? Time(DateTimeOffset? time, DateTimeOffset now) => time is { } known ? RelativeTimeFormatter.Format(known, now) : null;

    private static string? Details(ClipEntry entry)
    {
        if (entry.Kind == ClipKind.Image)
        {
            return entry is { ImageWidth: > 0, ImageHeight: > 0 } ? UiText.Measure($"{entry.ImageWidth} × {entry.ImageHeight}") : null;
        }

        if (entry.Kind == ClipKind.Files)
        {
            int count = ContentClassifier.FileCountOf(entry.Preview);
            return count > 1 ? UiText.Plural(count, $"{count:N0} file", $"{count:N0} files") : null;
        }

        return entry.PathCount > 1 ? UiText.Plural(entry.PathCount, $"path", $"{entry.PathCount:N0} paths") : null;
    }

    private static string? FolderName(string? path)
    {
        string trimmed = (path ?? string.Empty).TrimEnd('\\', '/');
        string name = trimmed[(trimmed.LastIndexOfAny(['\\', '/']) + 1)..];
        return name.Length > 0 ? name : trimmed;
    }
}
