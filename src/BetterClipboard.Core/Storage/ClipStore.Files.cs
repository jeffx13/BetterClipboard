using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

/// <summary>What is known about pictures besides their pixels: the file they were saved as, and the text read in them.</summary>
public sealed partial class ClipStore
{
    /// <summary>Whether searches look in the text of pictures; <c>search_text</c> then holds a copy of it.</summary>
    private const string PictureTextSearchable = "state.picture_text_indexed";

    /// <param name="ids">Null for all.</param>
    public IReadOnlyList<ClipEntry> GetEntriesWithFile(IReadOnlyList<long>? ids)
    {
        using var connection = Open();
        return ids is null
            ? connection.Read($"SELECT {EntryColumns} FROM clips c WHERE c.file_path IS NOT NULL;", ReadEntry)
            : [.. ids.Distinct().Select(id => GetEntry(connection, id)).OfType<ClipEntry>().Where(entry => entry.File is not null)];
    }

    /// <summary>The same for what <see cref="DeletePending"/> would delete.</summary>
    public IReadOnlyList<ClipEntry> GetPendingWithFile(long? batch)
    {
        using var connection = Open();
        return connection.Read($"SELECT {EntryColumns} FROM clips c WHERE c.id IN (SELECT clip_id {Due}) AND c.file_path IS NOT NULL;", ReadEntry, ("$batch", batch));
    }

    public IReadOnlySet<string> GetFilePaths()
    {
        using var connection = Open();
        return connection.Read("SELECT DISTINCT file_path FROM clips WHERE file_path IS NOT NULL;", row => row.GetString(0)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public ClipEntry? SetPictureText(long id, string text)
    {
        using var connection = Open();
        return connection.Run(
            """
            UPDATE clips SET picture_text = $text,
                search_text = iif((SELECT value FROM meta WHERE key = $searchable) = '1', substr($text, 1, $max), search_text)
            WHERE id = $id AND kind = 4;
            """,
            ("$text", text), ("$searchable", PictureTextSearchable), ("$max", ContentClassifier.SearchMaxChars), ("$id", id)) > 0 ? GetEntry(connection, id) : null;
    }

    /// <returns>How many entries a search now finds differently.</returns>
    public int SetPictureTextSearchable(bool searchable)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        connection.Run("INSERT OR REPLACE INTO meta (key, value) VALUES ($key, $value);", ("$key", PictureTextSearchable), ("$value", searchable ? "1" : "0"));
        int changed = searchable
            ? connection.Run(
                """
                UPDATE clips SET search_text = substr(picture_text, 1, $max)
                WHERE id IN (SELECT id FROM clips WHERE picture_text IS NOT NULL AND picture_text <> '') AND search_text <> substr(picture_text, 1, $max);
                """,
                ("$max", ContentClassifier.SearchMaxChars))
            : connection.Run("UPDATE clips SET search_text = '' WHERE kind = 4 AND search_text <> '';");
        transaction.Commit();
        return changed;
    }

    /// <summary>Pictures whose text was never read, the last used first.</summary>
    public IReadOnlyList<long> FindUnreadPictures(int limit)
    {
        using var connection = Open();
        return connection.Read("SELECT id FROM clips WHERE kind = 4 AND picture_text IS NULL ORDER BY last_used_utc DESC LIMIT $limit;", row => row.GetInt64(0), ("$limit", limit));
    }

    private static bool WriteFile(SqliteConnection connection, long id, SourceFile file, bool onlyIfMissing = false) => connection.Run(
        $"""
        UPDATE clips SET file_path = $filePath, file_size = $fileSize, file_created_utc = $fileCreated, file_modified_utc = $fileModified, file_format = $fileFormat
        WHERE id = $id{(onlyIfMissing ? " AND file_path IS NULL" : string.Empty)};
        """,
        [("$id", id), .. FileValues(file)]) > 0;

    private static (string, object?)[] FileValues(SourceFile? file) =>
    [
        ("$filePath", file?.Path), ("$fileSize", file?.SizeBytes), ("$fileCreated", file?.CreatedUtc), ("$fileModified", file?.ModifiedUtc), ("$fileFormat", file?.Format),
    ];
}
