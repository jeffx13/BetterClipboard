using System.Text;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Content;

public sealed record ClassifiedClip(
    ClipKind Kind,
    string Preview,
    string SearchText,
    string ContentHash,
    string? PlainText,
    IReadOnlyList<string> FilePaths,
    int PathCount = 0);

/// <summary>Files come first: Explorer adds their names as text. Text that is nothing but paths stays text, so that it pastes as text.</summary>
public static class ContentClassifier
{
    /// <summary>
    /// As much as a card with the most lines can show. Twice this must stay below <c>SearchMaxChars</c>, because previews are built
    /// from the indexed text again.
    /// </summary>
    public const int PreviewMaxChars = 16_000;

    private const int ShortPreviewChars = 1000;

    /// <summary>Up to this many files the caption can count them.</summary>
    public const int PreviewMaxFiles = 40;

    /// <summary>Text after this is stored but not found: the index takes about three entries per character.</summary>
    public const int SearchMaxChars = 32 * 1024;

    public const string RichOnlyPreview = "Formatted content";

    public const string ImagePreview = "Image";

    public static ClassifiedClip? Classify(ClipCapture capture)
    {
        var hdrop = capture.Find(ClipFormatNames.HDrop);
        if (hdrop is not null)
        {
            var paths = DropFilesCodec.Decode(hdrop.Data);
            if (paths.Count > 0)
            {
                return new ClassifiedClip(
                    ClipKind.Files,
                    DescribeFiles(paths),
                    Truncate(string.Join('\n', paths), SearchMaxChars),
                    ContentHasher.ForFiles(paths),
                    null,
                    paths);
            }
        }

        var textFormat = capture.Find(ClipFormatNames.UnicodeText);
        var text = textFormat is null ? null : UnicodeTextCodec.Decode(textFormat.Data);
        bool hasRich = capture.Find(ClipFormatNames.Html) is not null || capture.Find(ClipFormatNames.Rtf) is not null;
        if (!string.IsNullOrEmpty(text))
        {
            var kind = LinkDetector.TryGetLink(text, out _) ? ClipKind.Link
                : ColorLiteral.TryParse(text, out _) ? ClipKind.Color
                : hasRich ? ClipKind.RichText
                : ClipKind.Text;

            // Links and colors are never paths.
            int pathCount = kind is ClipKind.Text or ClipKind.RichText ? PathDetector.CountPaths(text) : 0;
            return new ClassifiedClip(
                kind,
                BuildTextPreview(text),
                Truncate(text, SearchMaxChars),
                ContentHasher.ForText(text),
                text,
                [],
                pathCount);
        }

        var image = FindPrimaryImage(capture);
        if (image is not null)
        {
            return new ClassifiedClip(ClipKind.Image, DescribeImage(null, null), string.Empty, ContentHasher.ForImage(image.Data), null, []);
        }

        var rich = capture.Find(ClipFormatNames.Html) ?? capture.Find(ClipFormatNames.Rtf);
        if (rich is not null && rich.Data.Length > 0)
        {
            return new ClassifiedClip(ClipKind.RichText, RichOnlyPreview, string.Empty, ContentHasher.ForRichOnly(rich.Data), null, []);
        }

        return null;
    }

    /// <summary>Office and browsers add a picture of some copies: one with a blank text is still worth keeping.</summary>
    public static bool IsWhitespaceOnly(ClassifiedClip classified, ClipCapture capture)
    {
        return classified.Kind is ClipKind.Text or ClipKind.RichText
            && classified.PlainText is { Length: > 0 } text
            && string.IsNullOrWhiteSpace(text)
            && FindPrimaryImage(capture) is null;
    }

    /// <summary>In the order of <c>FindPrimaryImage</c>, so that the DIB beside a PNG is never read.</summary>
    public static IReadOnlyList<string> PrimaryImageFormats { get; } =
        [ClipFormatNames.Png, ClipFormatNames.PngMime, ClipFormatNames.DibV5, ClipFormatNames.Dib];

    public static ClipFormatData? FindPrimaryImage(ClipCapture capture)
    {
        return capture.Find(ClipFormatNames.Png)
            ?? capture.Find(ClipFormatNames.PngMime)
            ?? capture.Find(ClipFormatNames.DibV5)
            ?? capture.Find(ClipFormatNames.Dib);
    }

    public static string DescribeImage(int? width, int? height) =>
        width is > 0 && height is > 0 ? $"{ImagePreview} · {width} × {height}" : ImagePreview;

    public static string DescribeFiles(IReadOnlyList<string> paths)
    {
        const int shown = PreviewMaxFiles;
        var builder = new StringBuilder();
        for (int i = 0; i < paths.Count && i < shown; i++)
        {
            if (i > 0)
            {
                builder.Append('\n');
            }

            // Trailing separators (folders copied from some shells) would make GetFileName return "".
            var trimmed = paths[i].TrimEnd('\\', '/');
            var name = Path.GetFileName(trimmed);
            builder.Append(string.IsNullOrEmpty(name) ? trimmed : name);
        }

        if (paths.Count > shown)
        {
            builder.Append('\n').Append('+').Append(paths.Count - shown).Append(" more");
        }

        return builder.ToString();
    }

    public static string BuildTextPreview(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return $"(whitespace · {text.Length} char{(text.Length == 1 ? "" : "s")})";
        }

        // Only what is shown is normalized: a copied text can be 50 MB. Cutting a surrogate pair in half would make SQLite store
        // U+FFFD.
        var head = Truncate(text, PreviewMaxChars * 2);
        head = head.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        head = head.TrimEnd();
        int firstContent = 0;
        while (firstContent < head.Length && (head[firstContent] == '\n' || head[firstContent] == ' ' || head[firstContent] == '\t'))
        {
            // Skip leading blank lines but keep the indentation of the first real line.
            int lineEnd = head.IndexOf('\n', firstContent);
            if (lineEnd < 0 || !string.IsNullOrWhiteSpace(head[firstContent..lineEnd]))
            {
                break;
            }

            firstContent = lineEnd + 1;
        }

        head = head[firstContent..];
        bool truncated = head.Length > PreviewMaxChars || text.Length > PreviewMaxChars * 2;
        return truncated ? Truncate(head, PreviewMaxChars - 1) + "…" : head;
    }

    public static string ShortPreview(string preview) =>
        preview.Length <= ShortPreviewChars ? preview : Truncate(preview, ShortPreviewChars - 1) + "…";

    public static int FileCountOf(string preview)
    {
        int lines = preview.AsSpan().Count('\n') + 1;
        string last = preview[(preview.LastIndexOf('\n') + 1)..];
        return lines > 1 && last.StartsWith('+') && last.EndsWith(" more", StringComparison.Ordinal)
            && int.TryParse(last.AsSpan(1, last.Length - 6), out int more)
            ? lines - 1 + more
            : lines;
    }

    private static string Truncate(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        // Half a surrogate pair would become U+FFFD in SQLite.
        int cut = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..cut];
    }
}
