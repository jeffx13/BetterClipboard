using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

/// <summary>Taking pinned and grouped entries, with their groups, to another PC.</summary>
public sealed partial class ClipStore
{
    public PinnedExport ReadPinned()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var groups = connection.Read(
            """
            SELECT name, glyph FROM groups
            WHERE id IN (SELECT group_id FROM clip_groups)
            ORDER BY sort_order, id;
            """,
            row => new PinnedGroupRecord(row.GetString(0), row.GetString(1)));
        var clips = connection.Read(
            $"""
            SELECT id, kind, preview, search_text, content_hash, created_utc, last_used_utc, use_count, iif(is_pinned, coalesce(pinned_utc, last_used_utc), NULL), origin,
                   source_app_name, source_app_path, image_width, image_height, thumbnail, coalesce(path_count, 0), source_title, title
            FROM clips c WHERE NOT {Unprotected} AND {Listed} ORDER BY coalesce(pinned_utc, 0), id;
            """,
            row => (Id: row.GetInt64(0), Record: new PinnedClipRecord(
                (ClipKind)row.GetInt32(1), row.GetString(2), row.GetString(3), row.GetString(4), row.Time(5), row.Time(6), row.GetInt32(7), row.OptionalTime(8), (ClipOrigin)row.GetInt32(9),
                row.Text(10), row.Text(11), row.Number(12), row.Number(13), row.GetValue(14) as byte[], row.GetInt32(15), row.Text(16), CardTitles.Normalize(row.Text(17)), [], [])));
        return new PinnedExport(groups,
        [
            .. clips.Select(clip => clip.Record with
            {
                Formats = GetFormats(connection, clip.Id),
                GroupNames = connection.Read("SELECT g.name FROM clip_groups cg JOIN groups g ON g.id = cg.group_id WHERE cg.clip_id = $id ORDER BY cg.group_id;", row => row.GetString(0), ("$id", clip.Id)),
            }),
        ]);
    }

    /// <summary>Adds what is missing. What is there already gets the pin, the groups and, if it has none, the title; forgotten content stays out.</summary>
    public PinnedImportResult ImportPinned(PinnedExport export, DateTimeOffset now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var groups = connection.Read("SELECT name, min(id) FROM groups GROUP BY name;", row => (Name: row.GetString(0), Id: row.GetInt64(1))).ToDictionary(group => group.Name, group => group.Id);
        foreach (var group in export.Groups.Where(group => !groups.ContainsKey(ValidGroupName(group.Name))))
        {
            string name = ValidGroupName(group.Name);
            groups[name] = (long)connection.Value(
                "INSERT INTO groups (name, glyph, sort_order, created_utc) VALUES ($name, $glyph, (SELECT coalesce(max(sort_order), -1) + 1 FROM groups), $now) RETURNING id;",
                ("$name", name), ("$glyph", ValidGroupGlyph(group.Glyph)), ("$now", now))!;
        }

        int added = 0, updated = 0, forgotten = 0;
        foreach (var clip in export.Clips)
        {
            if (connection.Value("SELECT id FROM clips WHERE content_hash = $hash;", ("$hash", clip.ContentHash)) is long known)
            {
                bool back = connection.Run("DELETE FROM pending_deletes WHERE clip_id = $id;", ("$id", known)) > 0;
                updated += PinLikeExported(connection, known, clip, groups, now) || back ? 1 : 0;
            }
            else if (IsForgotten(connection, ForgetFingerprint.Of(ContentClassifier.Classify(new ClipCapture { Formats = clip.Formats })?.PlainText, clip.ContentHash)))
            {
                forgotten++;
            }
            else
            {
                PinLikeExported(connection, Insert(connection, clip), clip, groups, now);
                added++;
            }
        }

        transaction.Commit();
        return new PinnedImportResult(added, export.Clips.Count - added - updated - forgotten, updated, forgotten);
    }

    private static long Insert(SqliteConnection connection, PinnedClipRecord clip)
    {
        Undelete(connection, clip.ContentHash);
        // The text read in a picture is not searchable until this PC has read it, too.
        long id = (long)connection.Value(
            """
            INSERT INTO clips (kind, preview, search_text, content_hash, created_utc, last_used_utc, use_count, origin, source_app_name, source_app_path,
                               size_bytes, format_names, image_width, image_height, thumbnail, path_count, source_title)
            VALUES ($kind, $preview, $search, $hash, $created, $used, $count, $origin, $appName, $appPath, $size, $formats, $width, $height, $thumb, $paths, $sourceTitle)
            RETURNING id;
            """,
            ("$kind", clip.Kind), ("$preview", clip.Preview), ("$search", clip.Kind == ClipKind.Image ? string.Empty : clip.SearchText), ("$hash", clip.ContentHash),
            ("$created", clip.CreatedUtc), ("$used", clip.LastUsedUtc), ("$count", clip.UseCount), ("$origin", clip.Origin), ("$appName", clip.SourceAppName),
            ("$appPath", clip.SourceAppPath), ("$size", clip.Formats.Sum(format => format.Data.LongLength)),
            ("$formats", string.Join(FormatNameSeparator, clip.Formats.Select(format => format.Name))), ("$width", clip.ImageWidth), ("$height", clip.ImageHeight),
            ("$thumb", clip.Thumbnail), ("$paths", clip.PathCount), ("$sourceTitle", clip.SourceTitle))!;
        InsertFormats(connection, id, clip.Formats);
        return id;
    }

    private static bool PinLikeExported(SqliteConnection connection, long id, PinnedClipRecord clip, Dictionary<string, long> groups, DateTimeOffset now)
    {
        int changes = clip.PinnedUtc is { } pinned
            ? connection.Run("UPDATE clips SET is_pinned = 1, pinned_utc = coalesce(pinned_utc, $pinned) WHERE id = $id AND is_pinned = 0;", ("$id", id), ("$pinned", pinned))
            : 0;
        if (CardTitles.Normalize(clip.Title) is { } title)
        {
            changes += connection.Run("UPDATE clips SET title = $title WHERE id = $id AND title IS NULL;", ("$id", id), ("$title", title));
        }

        foreach (string name in clip.GroupNames.Select(ValidGroupName).Where(groups.ContainsKey))
        {
            changes += connection.Run("INSERT OR IGNORE INTO clip_groups (clip_id, group_id, added_utc) VALUES ($id, $group, $now);", ("$id", id), ("$group", groups[name]), ("$now", now));
        }

        return changes > 0;
    }
}
