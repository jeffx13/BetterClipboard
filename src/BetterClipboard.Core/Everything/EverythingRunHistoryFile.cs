using System.Globalization;
using System.Text;

namespace BetterClipboard.Core.Everything;

/// <summary>
/// Everything's own file. It is written only when Everything ends or is told to, so it is read when the program itself cannot be
/// asked.
/// </summary>
public static class EverythingRunHistoryFile
{
    public const string FileName = "Run History.csv";

    /// <summary>Real ones are a few hundred KB.</summary>
    public const long MaxFileBytes = 16 * 1024 * 1024;

    public static IReadOnlyList<string> CandidatePaths(string? appDataFolder, string? executableFolder, string? instance)
    {
        var name = string.IsNullOrEmpty(instance) ? FileName : $"Run History-{instance}.csv";
        var paths = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(appDataFolder))
        {
            paths.Add(Path.Combine(appDataFolder, "Everything", name));
        }

        if (!string.IsNullOrWhiteSpace(executableFolder))
        {
            paths.Add(Path.Combine(executableFolder, name));
        }

        return paths;
    }

    public static IReadOnlyList<EverythingPick> Parse(string text)
    {
        using var rows = ReadRecords(text).GetEnumerator();
        if (!rows.MoveNext())
        {
            return [];
        }

        var header = rows.Current;
        int pathColumn = header.FindIndex(h => h.Equals("Filename", StringComparison.OrdinalIgnoreCase));
        int countColumn = header.FindIndex(h => h.Equals("Run Count", StringComparison.OrdinalIgnoreCase));
        int dateColumn = header.FindIndex(h => h.Equals("Last Run Date", StringComparison.OrdinalIgnoreCase));
        if (pathColumn < 0)
        {
            // Not a run history (or a format we do not know): better nothing than misread columns.
            return [];
        }

        var picks = new List<EverythingPick>();
        while (rows.MoveNext())
        {
            var row = rows.Current;
            var path = Field(row, pathColumn)?.Trim();
            if (string.IsNullOrEmpty(path))
            {
                continue;
            }

            uint count = uint.TryParse(Field(row, countColumn), NumberStyles.None, CultureInfo.InvariantCulture, out var c) ? c : 1;
            DateTimeOffset? lastRun = long.TryParse(Field(row, dateColumn), NumberStyles.None, CultureInfo.InvariantCulture, out var fileTime)
                ? EverythingIpc.FromFileTime(fileTime)
                : null;
            picks.Add(new EverythingPick(path, IsFolder: false, RunCount: count, LastOpened: lastRun));
        }

        return picks
            .OrderByDescending(p => p.LastOpened ?? DateTimeOffset.MinValue)
            .ThenByDescending(p => p.RunCount)
            .ToList();
    }

    private static string? Field(List<string> row, int index) => index >= 0 && index < row.Count ? row[index] : null;

    /// <summary>Leaves out a record that was cut off: half a path names a file that does not exist.</summary>
    private static IEnumerable<List<string>> ReadRecords(string text)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, any = false;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }

                continue;
            }

            switch (ch)
            {
                case '"':
                    quoted = true;
                    any = true;
                    break;
                case ',':
                    fields.Add(field.ToString());
                    field.Clear();
                    any = true;
                    break;
                case '\r' or '\n':
                    if (any || field.Length > 0)
                    {
                        fields.Add(field.ToString());
                        yield return fields;
                        fields = [];
                    }

                    field.Clear();
                    any = false;
                    break;
                case '\uFEFF' when i == 0:
                    // A UTF-8 byte order mark decoded as text.
                    break;
                default:
                    field.Append(ch);
                    any = true;
                    break;
            }
        }

        // Still inside quotes at the end: the file was cut off inside a field, so the record is dropped.
        if (!quoted && (any || field.Length > 0))
        {
            fields.Add(field.ToString());
            yield return fields;
        }
    }
}
