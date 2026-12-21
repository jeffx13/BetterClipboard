using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

public sealed partial class ClipStore
{
    private const string PictureTextIndexedKey = "state.picture_text_indexed";

    private static readonly string TextStamp = $"(c.content_hash || CASE WHEN c.kind = {(int)ClipKind.Image} THEN ':' || length(c.search_text) ELSE '' END)";

    private static void EnsurePictureTextColumn(SqliteConnection connection)
    {
        using (var columns = Command(connection, "SELECT 1 FROM pragma_table_info('clips') WHERE name = 'picture_text';"))
        {
            if (columns.ExecuteScalar() is null)
            {
                Execute(connection, "ALTER TABLE clips ADD COLUMN picture_text TEXT;");
            }
        }

        Execute(connection, $"CREATE INDEX IF NOT EXISTS ix_clips_picture_unread ON clips (last_used_utc DESC) WHERE kind = {(int)ClipKind.Image} AND picture_text IS NULL;");
        Execute(connection, "CREATE INDEX IF NOT EXISTS ix_clips_picture_text ON clips (id) WHERE picture_text IS NOT NULL AND picture_text <> '';");
    }

    public ClipEntry? SetPictureText(long id, string text)
    {
        using var connection = Open();
        using var command = Command(connection,
            $"""
            UPDATE clips SET picture_text = $text,
                search_text = CASE WHEN (SELECT value FROM meta WHERE key = '{PictureTextIndexedKey}') = '1' THEN substr($text, 1, $max) ELSE search_text END
            WHERE id = $id AND kind = {(int)ClipKind.Image};
            """);
        command.Parameters.AddWithValue("$text", text);
        command.Parameters.AddWithValue("$max", ContentClassifier.SearchMaxChars);
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() > 0 ? GetEntry(connection, id) : null;
    }

    public int SetPictureTextSearchable(bool searchable)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var flag = Command(connection, "INSERT OR REPLACE INTO meta (key, value) VALUES ($key, $value);"))
        {
            flag.Parameters.AddWithValue("$key", PictureTextIndexedKey);
            flag.Parameters.AddWithValue("$value", searchable ? "1" : "0");
            flag.ExecuteNonQuery();
        }

        int changed;
        if (searchable)
        {
            using var on = Command(connection,
                """
                UPDATE clips SET search_text = substr(picture_text, 1, $max)
                WHERE id IN (SELECT id FROM clips WHERE picture_text IS NOT NULL AND picture_text <> '')
                  AND search_text <> substr(picture_text, 1, $max);
                """);
            on.Parameters.AddWithValue("$max", ContentClassifier.SearchMaxChars);
            changed = on.ExecuteNonQuery();
        }
        else
        {
            using var off = Command(connection, $"UPDATE clips SET search_text = '' WHERE kind = {(int)ClipKind.Image} AND search_text <> '';");
            changed = off.ExecuteNonQuery();
        }

        transaction.Commit();
        return changed;
    }

    public IReadOnlyList<long> FindUnreadPictures(int limit)
    {
        using var connection = Open();
        using var command = Command(connection,
            $"SELECT id FROM clips WHERE kind = {(int)ClipKind.Image} AND picture_text IS NULL ORDER BY last_used_utc DESC LIMIT $limit;");
        command.Parameters.AddWithValue("$limit", Math.Max(1, limit));
        var ids = new List<long>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }

        return ids;
    }
}
