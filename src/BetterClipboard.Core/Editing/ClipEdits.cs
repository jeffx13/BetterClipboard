using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Editing;

public static class ClipEdits
{
    public const int MaxChars = 1_000_000;

    public static bool CanEdit(ClipEntry entry)
    {
        return entry.Kind switch
        {
            ClipKind.Text or ClipKind.Link or ClipKind.Color or ClipKind.Files => true,

            // The plain text is what the editor shows and saves; an HTML- or RTF-only copy has none to edit.
            ClipKind.RichText => entry.FormatNames.Contains(ClipFormatNames.UnicodeText),
            _ => false,
        };
    }

    /// <summary>Another program keeps this item and may change or read it again, which would overwrite the edit.</summary>
    public static bool MustSaveAsCopy(ClipEntry entry, bool tracked)
    {
        return tracked || entry.HasRunHistory
            || entry.Origin is not (ClipOrigin.Captured or ClipOrigin.WindowsHistory or ClipOrigin.WindowsPinned or ClipOrigin.Edited);
    }

    /// <summary>
    /// The one it uses most. A text box gives every line back with "\r"; saving that would change all lines of a text copied with
    /// "\n".
    /// </summary>
    public static string LineEndingOf(string text)
    {
        int crlf = text.AsSpan().Count("\r\n");
        int lf = text.AsSpan().Count('\n') - crlf;
        int cr = text.AsSpan().Count('\r') - crlf;

        // With as many of each it is CRLF, as is usual on Windows' clipboard.
        return lf > crlf && lf >= cr ? "\n"
            : cr > crlf && cr > lf ? "\r"
            : "\r\n";
    }

    public static string WithLineEnding(string text, string lineEnding) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", lineEnding, StringComparison.Ordinal);

    public static bool SameText(string first, string second) => WithLineEnding(first, "\n") == WithLineEnding(second, "\n");

    /// <summary>One full path a line, with or without the quotes of "Copy as path".</summary>
    public static PathListResult ParsePaths(string text)
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = WithLineEnding(text, "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var path = lines[i].Trim();
            if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
            {
                path = path[1..^1].Trim();
            }

            if (path.Length == 0)
            {
                continue;
            }

            path = path.Replace('/', '\\');
            if (!IsFullPath(path))
            {
                return new PathListResult([], i + 1);
            }

            if (seen.Add(path))
            {
                paths.Add(path);
            }
        }

        return new PathListResult(paths, null);
    }

    public static IReadOnlyList<ClipFormatData> TextFormats(string text) =>
        [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(text))];

    public static IReadOnlyList<ClipFormatData> FileFormats(IReadOnlyList<string> paths) => ReplayFormats.ForFiles(paths, plainTextOnly: false);

    private static bool IsFullPath(string path)
    {
        // Not Path.IsPathFullyQualified, which depends on the system it runs on.
        if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
        {
            return true;
        }

        if (!path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        // A device path (\\?\C:\…, \\.\…) is whole; a share needs a server and a share name (\\server\share).
        if (path.Length > 3 && path[2] is '?' or '.' && path[3] == '\\')
        {
            return path.Length > 4;
        }

        int serverEnd = path.IndexOf('\\', 2);
        return serverEnd > 2 && serverEnd + 1 < path.Length && path[serverEnd + 1] != '\\';
    }
}

public sealed record PathListResult(IReadOnlyList<string> Paths, int? BadLine);
