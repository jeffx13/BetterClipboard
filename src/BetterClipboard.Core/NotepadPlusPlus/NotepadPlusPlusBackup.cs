using System.Globalization;
using System.Text;

namespace BetterClipboard.Core.NotepadPlusPlus;

/// <summary>
/// The files in which Notepad++ keeps unsaved tabs: "&lt;tab&gt;@&lt;time&gt;". Renaming the tab changes the first part, never the
/// second.
/// </summary>
public static class NotepadPlusPlusBackup
{
    private const int StampLength = 17;

    public static bool TryParseName(string? fileName, out string tabName, out string stamp)
    {
        tabName = string.Empty;
        stamp = string.Empty;
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        int at = fileName.LastIndexOf('@');
        if (at <= 0 || fileName.Length - at - 1 != StampLength)
        {
            return false;
        }

        var candidate = fileName[(at + 1)..];
        if (!DateTime.TryParseExact(candidate, "yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return false;
        }

        tabName = fileName[..at];
        stamp = candidate;
        return true;
    }

    /// <param name="sessionEncoding">-1 for Unicode, else a code page.</param>
    public static string DecodeText(ReadOnlySpan<byte> bytes, int sessionEncoding, int ansiCodePage)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return Encoding.Unicode.GetString(bytes[2..]);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }

        if (sessionEncoding > 0 && CodePage(sessionEncoding) is { } named)
        {
            // Notepad++ converted the document to this character set when it wrote the backup.
            return named.GetString(bytes);
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Not UTF-8: an "ANSI" document, written in the system's code page.
            return (CodePage(ansiCodePage) ?? Encoding.Latin1).GetString(bytes);
        }
    }

    /// <summary>Tells UTF-8 from a text in the system's old code page.</summary>
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <returns>Null when .NET does not know it.</returns>
    private static Encoding? CodePage(int codePage)
    {
        if (codePage == 65001)
        {
            return Encoding.UTF8;
        }

        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.GetEncoding(codePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
