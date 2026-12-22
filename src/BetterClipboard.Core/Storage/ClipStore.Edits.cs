using BetterClipboard.Core.Content;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Model;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

internal sealed record EditWrite(ClipEditOutcome Outcome, bool IsNew, bool GroupsChanged);

public sealed partial class ClipStore
{
    /// <summary>Gives an entry the text the user typed. If another entry has that text, it takes over the edited one's pin, groups, title and place.</summary>
    /// <returns>Null when the entry is gone.</returns>
    internal EditWrite? ReplaceContent(long id, ClipCapture capture, ClassifiedClip classified)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        if (GetEntry(connection, id) is not { } old)
        {
            return null;
        }

        if (old.ContentHash == classified.ContentHash)
        {
            return new EditWrite(new ClipEditOutcome(ClipEditOutcomeKind.Unchanged, old), IsNew: false, GroupsChanged: false);
        }

        EditWrite write;
        if (FindOther(connection, classified.ContentHash, id) is { } other)
        {
            connection.Run(
                """
                UPDATE clips SET
                    is_pinned = max(clips.is_pinned, old.is_pinned),
                    pinned_utc = iif(old.is_pinned, coalesce(clips.pinned_utc, old.pinned_utc, $now), clips.pinned_utc),
                    last_used_utc = max(clips.last_used_utc, old.last_used_utc),
                    edited_utc = max(coalesce(clips.edited_utc, 0), $now)
                FROM (SELECT is_pinned, pinned_utc, last_used_utc FROM clips WHERE id = $id) AS old
                WHERE clips.id = $other;
                """,
                ("$id", id), ("$other", other), ("$now", capture.CapturedAtUtc));
            bool groups = CopyGroups(connection, id, other);
            CopyTitle(connection, id, other);
            DisownEntry(connection, other);
            connection.Run("DELETE FROM clips WHERE id = $id;", ("$id", id));
            write = new EditWrite(new ClipEditOutcome(ClipEditOutcomeKind.Merged, GetEntry(connection, other), RemovedId: id), IsNew: false, groups);
        }
        else
        {
            WriteText(connection, id, capture, classified);
            DisownEntry(connection, id);
            Undelete(connection, classified.ContentHash);
            write = new EditWrite(new ClipEditOutcome(ClipEditOutcomeKind.InPlace, GetEntry(connection, id)), IsNew: false, GroupsChanged: false);
        }

        // Windows' own history may still offer the old text.
        RememberDeleted(connection, old.ContentHash, capture.CapturedAtUtc);
        transaction.Commit();
        return write;
    }

    /// <summary>Stores the text the user typed as an entry of its own, pinned, grouped and titled like the edited one.</summary>
    internal EditWrite InsertEditedCopy(ClipCapture capture, ClassifiedClip classified, long? originalId)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var stored = Upsert(connection, capture, classified, image: null, bumpIfExists: true)!;
        long copy = stored.Entry.Id;
        connection.Run("UPDATE clips SET edited_utc = max(coalesce(edited_utc, 0), $now) WHERE id = $id;", ("$id", copy), ("$now", capture.CapturedAtUtc));
        bool groups = false;
        if (originalId is { } original && original != copy)
        {
            connection.Run("UPDATE clips SET is_pinned = 1, pinned_utc = coalesce(pinned_utc, $now) WHERE id = $copy AND (SELECT is_pinned FROM clips WHERE id = $original);",
                ("$copy", copy), ("$original", original), ("$now", capture.CapturedAtUtc));
            CopyTitle(connection, original, copy);
            groups = CopyGroups(connection, original, copy);
        }

        var entry = GetEntry(connection, copy);
        transaction.Commit();
        return new EditWrite(new ClipEditOutcome(ClipEditOutcomeKind.Copied, entry), stored.IsNew, groups);
    }

    private static void WriteText(SqliteConnection connection, long id, ClipCapture capture, ClassifiedClip classified)
    {
        connection.Run(
            """
            UPDATE clips SET
                kind = $kind, preview = $preview, search_text = $search, content_hash = $hash, path_count = $paths,
                size_bytes = $size, format_names = $formats, edited_utc = max(coalesce(edited_utc, 0), $now),
                image_width = NULL, image_height = NULL, thumbnail = NULL
            WHERE id = $id;
            """,
            ("$id", id), ("$kind", classified.Kind), ("$preview", classified.Preview), ("$search", classified.SearchText), ("$hash", classified.ContentHash),
            ("$paths", classified.PathCount), ("$size", capture.TotalBytes), ("$formats", FormatNamesOf(capture)), ("$now", capture.CapturedAtUtc));
        ReplaceFormats(connection, id, capture.Formats);
    }

    private static long? FindOther(SqliteConnection connection, string hash, long id) =>
        connection.Value("SELECT id FROM clips WHERE content_hash = $hash AND id <> $id;", ("$hash", hash), ("$id", id)) as long?;

    private static bool CopyGroups(SqliteConnection connection, long from, long to) => connection.Run(
        "INSERT OR IGNORE INTO clip_groups (clip_id, group_id, added_utc) SELECT $to, group_id, added_utc FROM clip_groups WHERE clip_id = $from;", ("$from", from), ("$to", to)) > 0;

    /// <summary>A title the target has stays: the user gave it on purpose.</summary>
    private static void CopyTitle(SqliteConnection connection, long from, long to) =>
        connection.Run("UPDATE clips SET title = (SELECT title FROM clips WHERE id = $from) WHERE id = $to AND title IS NULL;", ("$from", from), ("$to", to));
}
