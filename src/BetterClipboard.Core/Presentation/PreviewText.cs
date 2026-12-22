using System.Globalization;
using System.Text.RegularExpressions;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Presentation;

/// <summary>Previews the app words itself, such as "+3 more", are stored in English and translated where they are shown.</summary>
public static partial class PreviewText
{
    public static string Display(ClipEntry entry) => Display(entry.Kind, entry.Preview, entry.FormatNames);

    public static string Display(ClipKind kind, string preview, IReadOnlyList<string> formatNames)
    {
        switch (kind)
        {
            case ClipKind.Image:
                return ImageText(preview);
            case ClipKind.Files:
                return FilesText(preview);
            case ClipKind.RichText when preview == ContentClassifier.RichOnlyPreview && !formatNames.Contains(ClipFormatNames.UnicodeText):
                // Formatted content that never had plain text: the words are the app's, not a copy's text.
                return UiText.Translate("Formatted content");
            case ClipKind.Text or ClipKind.RichText:
                return WhitespaceText(preview);
            default:
                return preview;
        }
    }

    private static string ImageText(string preview)
    {
        if (preview == ContentClassifier.ImagePreview)
        {
            return UiText.Translate("Image");
        }

        var match = ImageSizePattern().Match(preview);
        if (!match.Success
            || !int.TryParse(match.Groups["width"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int width)
            || !int.TryParse(match.Groups["height"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int height))
        {
            return preview;
        }

        // The forgotten list's title uses the same words (ForgottenText.Title): one catalog entry for both.
        return UiText.Format($"Image · {width} × {height}");
    }

    private static string FilesText(string preview)
    {
        // Only the line after a full list of names can be the app's: a cheap test first, since most lists are short.
        int lastBreak = preview.LastIndexOf('\n');
        int breaks = preview.AsSpan().Count('\n');
        if (breaks != ContentClassifier.PreviewMaxFiles)
        {
            return preview;
        }

        var match = MoreFilesPattern().Match(preview[(lastBreak + 1)..]);
        if (!match.Success || !long.TryParse(match.Groups["count"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long more))
        {
            return preview;
        }

        // The Delete stored dialog says the same after its examples: one catalog entry for both.
        return string.Concat(preview.AsSpan(0, lastBreak + 1), UiText.Format($"+{more:N0} more"));
    }

    private static string WhitespaceText(string preview)
    {
        // Every text preview passes here: a prefix test keeps the regular expression for the rare placeholder.
        if (!preview.StartsWith("(whitespace · ", StringComparison.Ordinal))
        {
            return preview;
        }

        var match = WhitespacePattern().Match(preview);
        if (!match.Success || !long.TryParse(match.Groups["count"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long count))
        {
            return preview;
        }

        return UiText.Plural(count, $"(whitespace · {count:N0} char)", $"(whitespace · {count:N0} chars)");
    }

    [GeneratedRegex(@"^Image · (?<width>[0-9]+) × (?<height>[0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ImageSizePattern();

    [GeneratedRegex(@"^\+(?<count>[0-9]+) more$", RegexOptions.CultureInvariant)]
    private static partial Regex MoreFilesPattern();

    [GeneratedRegex(@"^\(whitespace · (?<count>[0-9]+) chars?\)$", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespacePattern();
}
