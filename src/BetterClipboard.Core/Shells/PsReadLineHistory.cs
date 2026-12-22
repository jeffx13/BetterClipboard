using System.Globalization;
using System.Text;

namespace BetterClipboard.Core.Shells;

/// <summary>
/// PowerShell's own history file, read by the rules of PSReadLine, which writes it: a line ending in a backtick goes on in the next
/// one.
/// </summary>
public static class PsReadLineHistory
{
    public static string Decode(byte[] bytes)
    {
        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }

    public static IReadOnlyList<string> ParseRecords(string text)
    {
        var records = new List<string>();
        var current = new StringBuilder();
        int start = 0;
        while (start < text.Length)
        {
            // One line: up to CRLF, LF or CR (File.ReadAllLines' rule, which PSReadLine reads with).
            int length = text.AsSpan(start).IndexOfAny('\r', '\n');
            bool lastLine = length < 0;
            var line = lastLine ? text.AsSpan(start) : text.AsSpan(start, length);
            int breakAt = start + length;
            start = lastLine ? text.Length
                : breakAt + (text[breakAt] == '\r' && breakAt + 1 < text.Length && text[breakAt + 1] == '\n' ? 2 : 1);

            if (line.EndsWith("`", StringComparison.Ordinal))
            {
                // An inner line break of a multi-line command: the backtick is PSReadLine's escape, not content.
                current.Append(line[..^1]).Append('\n');
                continue;
            }

            current.Append(line);
            AddRecord(records, current);
        }

        // The last one ended with a backtick: PSReadLine has not finished writing it, or the file is torn.
        return records;
    }

    public static IReadOnlyList<(string Text, int Count)> NewestFirst(IReadOnlyList<string> records)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            counts[record] = counts.TryGetValue(record, out var count) ? count + 1 : 1;
        }

        var result = new List<(string, int)>(counts.Count);
        var listed = new HashSet<string>(StringComparer.Ordinal);
        for (int i = records.Count - 1; i >= 0; i--)
        {
            if (listed.Add(records[i]))
            {
                result.Add((records[i], counts[records[i]]));
            }
        }

        return result;
    }

    public static string SourceName(string fileName)
    {
        const string Suffix = "_history.txt";
        var host = fileName.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) ? fileName[..^Suffix.Length] : fileName;
        return host switch
        {
            "ConsoleHost" or "" => "PowerShell",
            "Visual Studio Code Host" => VsCodeHostName,
            _ => $"PowerShell ({host})",
        };
    }

    public const string VsCodeHostName = "PowerShell in VS Code";

    private static void AddRecord(List<string> records, StringBuilder current)
    {
        if (current.Length > 0)
        {
            var record = current.ToString();
            if (!string.IsNullOrWhiteSpace(record))
            {
                records.Add(record);
            }
        }

        current.Clear();
    }
}
