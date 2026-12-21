using BetterClipboard.Core.Model;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

public sealed partial class ClipStore
{
    public PinnedExport ReadPinned()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        var groups = new List<PinnedGroupRecord>();
        using (var select = Command(connection,
            """
            SELECT name, glyph FROM groups
            WHERE id IN (SELECT cg.group_id FROM clip_groups cg JOIN clips c ON c.id = cg.clip_id WHERE c.is_pinned = 1)
            ORDER BY sort_order, id;
            """))
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                groups.Add(new PinnedGroupRecord(reader.GetString(0), reader.GetString(1)));
            }
        }

        var rows = new List<(long Id, PinnedClipRecord Record)>();
        using (var select = Command(connection,
            """
            SELECT id, kind, preview, search_text, content_hash, created_utc, last_used_utc, use_count, coalesce(pinned_utc, last_used_utc),
                   origin, source_app_name, source_app_path, image_width, image_height, thumbnail, coalesce(path_count, 0),
                   source_title, title, title_place, title_hides_source
            FROM clips WHERE is_pinned = 1 ORDER BY coalesce(pinned_utc, 0), id;
            """))
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add((reader.GetInt64(0), new PinnedClipRecord(
                    (ClipKind)reader.GetInt32(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
                    reader.GetInt32(7),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)),
                    (ClipOrigin)reader.GetInt32(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10),
                    reader.IsDBNull(11) ? null : reader.GetString(11),
                    reader.IsDBNull(12) ? null : reader.GetInt32(12),
                    reader.IsDBNull(13) ? null : reader.GetInt32(13),
                    reader.IsDBNull(14) ? null : (byte[])reader[14],
                    reader.GetInt32(15),
                    reader.IsDBNull(16) ? null : reader.GetString(16),
                    CardTitles.FromStore(
                        reader.IsDBNull(17) ? null : reader.GetString(17),
                        reader.IsDBNull(18) ? null : reader.GetInt64(18),
                        reader.IsDBNull(19) ? null : reader.GetInt64(19)),
                    [],
                    [])));
            }
        }

        var clips = new List<PinnedClipRecord>();
        foreach (var (id, record) in rows)
        {
            var names = new List<string>();
            using (var member = Command(connection, "SELECT g.name FROM clip_groups cg JOIN groups g ON g.id = cg.group_id WHERE cg.clip_id = $id ORDER BY cg.group_id;"))
            {
                member.Parameters.AddWithValue("$id", id);
                using var reader = member.ExecuteReader();
                while (reader.Read())
                {
                    names.Add(reader.GetString(0));
                }
            }

            clips.Add(record with { Formats = GetFormats(connection, id), GroupNames = names });
        }

        transaction.Commit();
        return new PinnedExport(groups, clips);
    }

    public PinnedImportResult ImportPinned(PinnedExport export, DateTimeOffset now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        var groupIds = new Dictionary<string, long>(StringComparer.Ordinal);
        using (var find = Command(connection, "SELECT id, name FROM groups ORDER BY sort_order, id;"))
        using (var reader = find.ExecuteReader())
        {
            while (reader.Read())
            {
                groupIds.TryAdd(reader.GetString(1), reader.GetInt64(0));
            }
        }

        int created = 0;
        foreach (var group in export.Groups)
        {
            string name = ValidGroupName(group.Name);
            if (groupIds.ContainsKey(name))
            {
                continue;
            }

            using var insert = Command(connection,
                """
                INSERT INTO groups (name, glyph, sort_order, created_utc)
                VALUES ($name, $glyph, coalesce((SELECT max(sort_order) FROM groups), -1) + 1, $now)
                RETURNING id;
                """);
            insert.Parameters.AddWithValue("$name", name);
            insert.Parameters.AddWithValue("$glyph", ValidGroupGlyph(group.Glyph));
            insert.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            groupIds[name] = (long)insert.ExecuteScalar()!;
            created++;
        }

        int added = 0, skipped = 0, updated = 0;
        foreach (var clip in export.Clips)
        {
            long id = 0;
            bool titled = false;
            using (var exists = Command(connection, "SELECT id, title IS NOT NULL FROM clips WHERE content_hash = $hash;"))
            {
                exists.Parameters.AddWithValue("$hash", clip.ContentHash);
                using var found = exists.ExecuteReader();
                if (found.Read())
                {
                    id = found.GetInt64(0);
                    titled = found.GetInt64(1) != 0;
                }
            }

            if (id == 0)
            {
                id = InsertImported(connection, clip);
                GiveImportedDetails(connection, id, titled: false, clip, groupIds, now);
                added++;
            }
            else if (GiveImportedDetails(connection, id, titled, clip, groupIds, now))
            {
                updated++;
            }
            else
            {
                skipped++;
            }
        }

        transaction.Commit();
        return new PinnedImportResult(added, skipped, created, updated);
    }

    private static long InsertImported(SqliteConnection connection, PinnedClipRecord clip)
    {
        using (var untomb = Command(connection, "DELETE FROM deleted_hashes WHERE content_hash = $hash;"))
        {
            untomb.Parameters.AddWithValue("$hash", clip.ContentHash);
            untomb.ExecuteNonQuery();
        }

        using var insert = Command(connection,
            """
            INSERT INTO clips (kind, preview, search_text, content_hash, created_utc, last_used_utc, use_count, origin,
                               source_app_name, source_app_path, size_bytes, format_names, image_width, image_height,
                               thumbnail, path_count, source_title)
            VALUES ($kind, $preview, $search, $hash, $created, $used, $count, $origin, $srcName, $srcPath, $size, $formats,
                    $width, $height, $thumb, $paths, $srcTitle)
            RETURNING id;
            """);
        insert.Parameters.AddWithValue("$kind", (int)clip.Kind);
        insert.Parameters.AddWithValue("$preview", clip.Preview);
        insert.Parameters.AddWithValue("$search", clip.Kind == ClipKind.Image ? string.Empty : clip.SearchText);
        insert.Parameters.AddWithValue("$hash", clip.ContentHash);
        insert.Parameters.AddWithValue("$created", clip.CreatedUtc.ToUnixTimeMilliseconds());
        insert.Parameters.AddWithValue("$used", clip.LastUsedUtc.ToUnixTimeMilliseconds());
        insert.Parameters.AddWithValue("$count", clip.UseCount);
        insert.Parameters.AddWithValue("$origin", (int)clip.Origin);
        insert.Parameters.AddWithValue("$srcName", (object?)clip.SourceAppName ?? DBNull.Value);
        insert.Parameters.AddWithValue("$srcPath", (object?)clip.SourceAppPath ?? DBNull.Value);
        insert.Parameters.AddWithValue("$size", clip.Formats.Sum(f => (long)f.Data.Length));
        insert.Parameters.AddWithValue("$formats", string.Join(FormatNameSeparator, clip.Formats.Select(f => f.Name)));
        insert.Parameters.AddWithValue("$width", (object?)clip.ImageWidth ?? DBNull.Value);
        insert.Parameters.AddWithValue("$height", (object?)clip.ImageHeight ?? DBNull.Value);
        insert.Parameters.Add("$thumb", SqliteType.Blob).Value = (object?)clip.Thumbnail ?? DBNull.Value;
        insert.Parameters.AddWithValue("$paths", clip.PathCount);
        insert.Parameters.AddWithValue("$srcTitle", (object?)clip.SourceTitle ?? DBNull.Value);
        long id = (long)insert.ExecuteScalar()!;
        InsertFormats(connection, id, clip.Formats);
        return id;
    }

    private static bool GiveImportedDetails(SqliteConnection connection, long id, bool titled, PinnedClipRecord clip, Dictionary<string, long> groupIds, DateTimeOffset now)
    {
        bool changed = false;
        using (var pin = Command(connection, "UPDATE clips SET is_pinned = 1, pinned_utc = coalesce(pinned_utc, $pinned) WHERE id = $id AND is_pinned = 0;"))
        {
            pin.Parameters.AddWithValue("$pinned", clip.PinnedUtc.ToUnixTimeMilliseconds());
            pin.Parameters.AddWithValue("$id", id);
            changed |= pin.ExecuteNonQuery() > 0;
        }

        if (!titled && CardTitles.Normalize(clip.Title?.Text) is { } title)
        {
            using var give = Command(connection, "UPDATE clips SET title = $title, title_place = $place, title_hides_source = $hides WHERE id = $id;");
            give.Parameters.AddWithValue("$title", title);
            give.Parameters.AddWithValue("$place", (int)clip.Title!.Place);
            give.Parameters.AddWithValue("$hides", clip.Title.HidesSource ? 1 : 0);
            give.Parameters.AddWithValue("$id", id);
            changed |= give.ExecuteNonQuery() > 0;
        }

        foreach (var name in clip.GroupNames.Distinct(StringComparer.Ordinal))
        {
            if (groupIds.TryGetValue(ValidGroupName(name), out long groupId))
            {
                using var member = Command(connection, "INSERT OR IGNORE INTO clip_groups (clip_id, group_id, added_utc) VALUES ($clip, $group, $now);");
                member.Parameters.AddWithValue("$clip", id);
                member.Parameters.AddWithValue("$group", groupId);
                member.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
                changed |= member.ExecuteNonQuery() > 0;
            }
        }

        return changed;
    }
}
