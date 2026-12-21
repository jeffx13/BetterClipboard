using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BetterClipboard.Core.Content;

public enum TextTransform
{
    Trim,

    UpperCase,

    LowerCase,

    TitleCase,

    JoinLines,

    PrettyJson,

    DecodeUrl,

    Tidy,
}

public static partial class TextTransforms
{
    [GeneratedRegex(@"\s*[\r\n\u0085\u2028\u2029]\s*")]
    private static partial Regex LineBreakRun();

    [GeneratedRegex(@"\r\n|[\r\n\u0085\u2028\u2029]")]
    private static partial Regex LineBreak();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex SpaceRun();

    [GeneratedRegex(@"^(?:[-*\u2022]|\d+[.)]) ")]
    private static partial Regex ListItemStart();

    public static bool TryApply(TextTransform transform, string text, out string result)
    {
        if (transform == TextTransform.PrettyJson)
        {
            return TryPrettyJson(text, out result);
        }

        result = transform switch
        {
            TextTransform.Trim => TextTrim.TrimEnds(text),
            TextTransform.UpperCase => text.ToUpperInvariant(),
            TextTransform.LowerCase => text.ToLowerInvariant(),
            TextTransform.TitleCase => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text),
            TextTransform.JoinLines => JoinLines(text),
            TextTransform.Tidy => Tidy(text),
            TextTransform.DecodeUrl => Uri.UnescapeDataString(text),
            _ => throw new ArgumentOutOfRangeException(nameof(transform), transform, null),
        };
        return true;
    }

    private static string JoinLines(string text) => LineBreakRun().Replace(text, match =>
    {
        int end = match.Index + match.Length;
        return match.Index == 0 || end == text.Length
            || (IsCjkOrHangul(LastRune(text.AsSpan(0, match.Index))) && IsCjkOrHangul(FirstRune(text.AsSpan(end))))
            ? string.Empty
            : " ";
    });

    public static string Tidy(string text)
    {
        string newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var paragraphs = new List<string>();
        var paragraph = new StringBuilder();
        foreach (var raw in LineBreak().Split(text).Append(string.Empty))
        {
            var line = SpaceRun().Replace(raw, " ").Trim();
            if (line.Length == 0)
            {
                if (paragraph.Length > 0)
                {
                    paragraphs.Add(paragraph.ToString());
                    paragraph.Clear();
                }
            }
            else if (paragraph.Length == 0)
            {
                paragraph.Append(line);
            }
            else if (ListItemStart().IsMatch(line))
            {
                paragraph.Append(newLine).Append(line);
            }
            else
            {
                if (!EndsInBrokenWord(paragraph) && !IsCjkJoin(paragraph, line))
                {
                    paragraph.Append(' ');
                }

                paragraph.Append(line);
            }
        }

        return string.Join(newLine + newLine, paragraphs);
    }

    public static bool IsNewCard(string? source, string result) => result.Length > 0 && result != source;

    private static bool EndsInBrokenWord(StringBuilder text) =>
        text.Length >= 2 && (text[^1] is '-' or '\u2010') && char.IsLetter(text[^2]);

    private static bool IsCjkJoin(StringBuilder before, string after) =>
        IsCjkOrHangul(LastRune(before.ToString(Math.Max(0, before.Length - 2), Math.Min(2, before.Length)))) && IsCjkOrHangul(FirstRune(after));

    private static Rune LastRune(ReadOnlySpan<char> text) =>
        Rune.DecodeLastFromUtf16(text, out var rune, out _) == OperationStatus.Done ? rune : Rune.ReplacementChar;

    private static Rune FirstRune(ReadOnlySpan<char> text) =>
        Rune.DecodeFromUtf16(text, out var rune, out _) == OperationStatus.Done ? rune : Rune.ReplacementChar;

    private static bool IsCjkOrHangul(Rune rune) =>
        OcrText.IsCjk(rune) || rune.Value is (>= 0x1100 and <= 0x11FF) or (>= 0x3130 and <= 0x318F) or (>= 0xA960 and <= 0xA97F) or (>= 0xAC00 and <= 0xD7FF);

    private static bool TryPrettyJson(string text, out string result)
    {
        result = text;
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 512 });
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
            {
                Indented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                NewLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n",
                MaxDepth = 0,
            }))
            {
                document.WriteTo(writer);
            }

            result = Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
