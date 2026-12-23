using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Storage;

public sealed partial class ClipStore
{
    public IReadOnlyList<ClipGroup> GetGroups()
    {
        using var connection = Open();
        return connection.Read(
            """
            SELECT g.id, g.name, g.glyph, (SELECT count(*) FROM clip_groups cg WHERE cg.group_id = g.id AND cg.clip_id NOT IN (SELECT clip_id FROM pending_deletes))
            FROM groups g ORDER BY g.sort_order, g.id;
            """,
            row => new ClipGroup(row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetInt64(3)));
    }

    /// <summary>Adds a group after the others.</summary>
    public ClipGroup CreateGroup(string name, string glyph, DateTimeOffset now)
    {
        (name, glyph) = (ValidGroupName(name), ValidGroupGlyph(glyph));
        using var connection = Open();
        return connection.Read(
            """
            INSERT INTO groups (name, glyph, sort_order, created_utc)
            VALUES ($name, $glyph, (SELECT coalesce(max(sort_order), -1) + 1 FROM groups), $now)
            RETURNING id;
            """,
            row => new ClipGroup(row.GetInt64(0), name, glyph, 0),
            ("$name", name), ("$glyph", glyph), ("$now", now))[0];
    }

    /// <summary>Null leaves the name or the icon as it is.</summary>
    public bool UpdateGroup(long id, string? name, string? glyph)
    {
        using var connection = Open();
        return connection.Run("UPDATE groups SET name = coalesce($name, name), glyph = coalesce($glyph, glyph) WHERE id = $id;",
            ("$name", name is null ? null : ValidGroupName(name)), ("$glyph", glyph is null ? null : ValidGroupGlyph(glyph)), ("$id", id)) > 0;
    }

    /// <summary>Deletes a group. Its entries stay; those in no other group start to age now.</summary>
    /// <returns>How many entries it had.</returns>
    public int DeleteGroup(long id, DateTimeOffset now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        connection.Run(
            """
            UPDATE clips SET retain_from_utc = $now
            WHERE id IN (SELECT clip_id FROM clip_groups WHERE group_id = $id)
                AND NOT EXISTS (SELECT 1 FROM clip_groups WHERE clip_id = clips.id AND group_id <> $id);
            """,
            ("$id", id), ("$now", now));
        int members = connection.Run("DELETE FROM clip_groups WHERE group_id = $id;", ("$id", id));
        connection.Run("DELETE FROM groups WHERE id = $id;", ("$id", id));
        transaction.Commit();
        return members;
    }

    /// <returns>False when nothing changed: it is in the group already, or either is gone.</returns>
    public bool AddToGroup(long clipId, long groupId, DateTimeOffset now)
    {
        using var connection = Open();
        return connection.Run(
            """
            INSERT OR IGNORE INTO clip_groups (clip_id, group_id, added_utc)
            SELECT c.id, g.id, $now FROM clips c, groups g WHERE c.id = $clip AND g.id = $group;
            DELETE FROM pending_deletes WHERE clip_id = $clip;
            """,
            ("$clip", clipId), ("$group", groupId), ("$now", now)) > 0;
    }

    /// <summary>Takes an entry out of a group. In no group any more, it starts to age now.</summary>
    public bool RemoveFromGroup(long clipId, long groupId, DateTimeOffset now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        bool removed = connection.Run("DELETE FROM clip_groups WHERE clip_id = $clip AND group_id = $group;", ("$clip", clipId), ("$group", groupId)) > 0;
        if (removed)
        {
            connection.Run("UPDATE clips SET retain_from_utc = $now WHERE id = $clip AND NOT EXISTS (SELECT 1 FROM clip_groups WHERE clip_id = $clip);", ("$clip", clipId), ("$now", now));
        }

        transaction.Commit();
        return removed;
    }

    private static string ValidGroupName(string name)
    {
        // Characters that turn the writing direction would mix up the text around the name.
        string valid = string.Concat((name ?? string.Empty).Where(c => c is not ((>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')))).Trim();
        return valid.Length is > 0 and <= ClipGroup.MaxNameLength ? valid : throw new ArgumentException($"A group name has 1 to {ClipGroup.MaxNameLength} characters.", nameof(name));
    }

    private static string ValidGroupGlyph(string glyph) =>
        ClipGroup.IsValidGlyph(glyph) ? glyph : throw new ArgumentException("A group icon is one character of Windows' icon font.", nameof(glyph));
}
