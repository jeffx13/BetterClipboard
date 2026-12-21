using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Storage;

public sealed partial class ClipStore
{
    public IReadOnlyList<ClipEntry> GetEntriesWithFile(IReadOnlyList<long>? ids)
    {
        using var connection = Open();
        if (ids is not null)
        {
            return [.. ids.Distinct().Select(id => GetEntry(connection, id)).OfType<ClipEntry>().Where(entry => entry.File is not null)];
        }

        using var command = Command(connection, $"SELECT {EntryColumns} FROM clips c WHERE c.file_path IS NOT NULL;");
        using var reader = command.ExecuteReader();
        var found = new List<ClipEntry>();
        while (reader.Read())
        {
            found.Add(ReadEntry(reader));
        }

        return found;
    }

    public IReadOnlySet<string> GetFilePaths()
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT DISTINCT file_path FROM clips WHERE file_path IS NOT NULL;");
        using var reader = command.ExecuteReader();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            paths.Add(reader.GetString(0));
        }

        return paths;
    }
}
