using BetterClipboard.Core.Localization;
using System.Globalization;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Presentation;

public static class ForgottenText
{
    public static string Title(ForgottenItem item, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        return item.Kind switch
        {
            ClipKind.Files => item.FileCount is { } files ? UiText.Plural(culture, files, $"{files:N0} file", $"{files:N0} files") : UiText.Translate("Files"),
            ClipKind.Image => item.ImageWidth is > 0 && item.ImageHeight is > 0
                ? UiText.Format(culture, $"Image · {item.ImageWidth} × {item.ImageHeight}")
                : UiText.Translate("Image"),

            // Rich text without plain text (HTML/RTF only) has no characters to count.
            ClipKind.RichText when item.TextLength is null => UiText.Translate("Formatted content"),
            // One line of pieces: in a right-to-left language it reads from the right.
            _ => item.TextLength is { } length
                ? UiText.JoinLine(" · ", [KindName(item.Kind), UiText.Plural(culture, length, $"{length:N0} character", $"{length:N0} characters")])
                : KindName(item.Kind),
        };
    }

    public static string Details(ForgottenItem item, DateTimeOffset now, TimeZoneInfo? zone = null, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(item.SourceAppName))
        {
            // Stored in English; a name BetterClipboard made up ("Command Prompt") is shown in the interface language.
            parts.Add(UiText.Format($"from {SourceNames.Display(item.SourceAppName)}"));
        }

        parts.Add(UiText.Format($"forgotten {RelativeTimeFormatter.Format(item.ForgottenUtc, now, zone, culture)}"));
        parts.Add(item.BlockedCount == 0 || item.LastBlockedUtc is not { } last
            ? UiText.Translate("not copied since")
            : KeptOut(item.BlockedCount, RelativeTimeFormatter.Format(last, now, zone, culture), culture));

        var text = UiText.JoinLine(" · ", parts);
        return char.ToUpper(text[0], culture) + text[1..];
    }

    private static string KindName(ClipKind kind) => kind switch
    {
        ClipKind.RichText => UiText.Translate("Formatted text"),
        ClipKind.Link => UiText.Translate("Link"),
        ClipKind.Color => UiText.Translate("Color"),
        ClipKind.Image => UiText.Translate("Image"),
        ClipKind.Files => UiText.Translate("Files"),
        _ => UiText.Translate("Text"),
    };

    /// <summary>One whole phrase for each plural form: languages word the count and the rest together.</summary>
    private static string KeptOut(long count, string last, CultureInfo culture) =>
        UiText.Plural(culture, count, $"kept out {count:N0} time, last {last}", $"kept out {count:N0} times, last {last}");
}
