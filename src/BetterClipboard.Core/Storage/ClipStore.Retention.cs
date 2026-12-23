using BetterClipboard.Core.Model;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

public sealed record StoreStats(long Count, long PinnedCount, long TotalBytes, long GroupedCount = 0, long ForgottenCount = 0);

/// <param name="RemovedForSize">How many of them went because the history was too large.</param>
/// <param name="CountedBytes">What counts towards the size limit afterwards; null without that limit.</param>
public sealed record PruneResult(int Removed, int RemovedForSize, long? CountedBytes);

/// <summary>How full the history is. "Counted" is what the limits may delete, "protected" what is pinned or in a group.</summary>
public sealed record RetentionStats(
    long CountedItems,
    long CountedBytes,
    long ProtectedItems,
    long ProtectedBytes,
    long LargestItemBytes,
    long DatabaseBytes);

public sealed partial class ClipStore
{
    private const string Unprotected = "(c.is_pinned = 0 AND NOT EXISTS (SELECT 1 FROM clip_groups cg WHERE cg.clip_id = c.id))";

    /// <summary>All but what the user deleted and can still bring back.</summary>
    private const string Listed = "c.id NOT IN (SELECT clip_id FROM pending_deletes)";

    private const string Due = "FROM pending_deletes WHERE batch = coalesce($batch, batch)";

    /// <summary>When an entry's age begins: at its last use, or when it lost its pin or its last group.</summary>
    private const string Aging = "max(c.last_used_utc, coalesce(c.retain_from_utc, 0))";

    /// <summary>How long an import may not bring back what the user deleted.</summary>
    private static readonly TimeSpan DeletionMemory = TimeSpan.FromDays(30);

    public bool Delete(long id, DateTimeOffset now) => DeleteMany([id], now).Count > 0;

    /// <returns>The entries that were there.</returns>
    public IReadOnlyList<long> DeleteMany(IReadOnlyList<long> ids, DateTimeOffset now)
    {
        var deleted = new List<long>();
        using var connection = Open();
        using (var transaction = connection.BeginTransaction())
        {
            foreach (long id in ids.Distinct())
            {
                if (connection.Value("DELETE FROM clips WHERE id = $id RETURNING content_hash;", ("$id", id)) is string hash)
                {
                    RememberDeleted(connection, hash, now);
                    deleted.Add(id);
                }
            }

            transaction.Commit();
        }

        Shrink(connection, deleted.Count);
        return deleted;
    }

    /// <summary>Deletes everything, or everything that is neither pinned nor in a group.</summary>
    public int Clear(bool everything, DateTimeOffset now)
    {
        using var connection = Open();
        int removed;
        using (var transaction = connection.BeginTransaction())
        {
            removed = connection.Run($"DELETE FROM clips AS c WHERE {(everything ? "1" : Unprotected)};");
            RememberCleared(connection, now.ToUnixTimeMilliseconds());
            transaction.Commit();
        }

        Shrink(connection, removed);
        return removed;
    }

    /// <summary>
    /// Takes entries off every list until <see cref="DeletePending"/> deletes them or <see cref="BringBack"/> brings them back.
    /// One that is used, edited, titled, pinned or put into a group before that stays: the tables see to it.
    /// </summary>
    /// <param name="batch">What is deleted or brought back together.</param>
    public void DeleteLater(IReadOnlyList<long> ids, long batch)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        foreach (long id in ids)
        {
            connection.Run("INSERT OR IGNORE INTO pending_deletes (clip_id, batch) SELECT id, $batch FROM clips WHERE id = $id;", ("$id", id), ("$batch", batch));
        }

        transaction.Commit();
    }

    /// <summary>The same for everything that is neither pinned nor in a group.</summary>
    /// <returns>How many entries went off the lists.</returns>
    public int ClearLater(long batch, DateTimeOffset now)
    {
        using var connection = Open();
        return connection.Run($"INSERT OR IGNORE INTO pending_deletes (clip_id, batch, cleared_utc) SELECT c.id, $batch, $now FROM clips c WHERE {Unprotected};", ("$batch", batch), ("$now", now));
    }

    public void BringBack(long batch)
    {
        using var connection = Open();
        connection.Run("DELETE FROM pending_deletes WHERE batch = $batch;", ("$batch", batch));
    }

    /// <param name="batch">Null for all there are.</param>
    /// <returns>The entries that were deleted.</returns>
    public IReadOnlyList<long> DeletePending(long? batch, DateTimeOffset now)
    {
        using var connection = Open();
        List<long> deleted;
        using (var transaction = connection.BeginTransaction())
        {
            connection.Run($"INSERT OR REPLACE INTO deleted_hashes (content_hash, deleted_utc) SELECT content_hash, $now FROM clips WHERE id IN (SELECT clip_id {Due} AND cleared_utc IS NULL);",
                ("$batch", batch), ("$now", now));
            if (connection.Value($"SELECT max(cleared_utc) {Due};", ("$batch", batch)) is long cleared)
            {
                RememberCleared(connection, cleared);
            }

            deleted = connection.Read($"DELETE FROM clips WHERE id IN (SELECT clip_id {Due}) RETURNING id;", row => row.GetInt64(0), ("$batch", batch));
            transaction.Commit();
        }

        Shrink(connection, deleted.Count);
        return deleted;
    }

    private static void RememberCleared(SqliteConnection connection, long at) =>
        connection.Run("INSERT OR REPLACE INTO meta (key, value) VALUES ('last_clear_utc', $at);", ("$at", at));

    /// <summary>Deletes what the limits leave no room for: first what is too old, then pictures and files, then the oldest rest.</summary>
    /// <param name="onlyCount">Tells what would go and leaves everything as it is.</param>
    public PruneResult Prune(RetentionPolicy policy, DateTimeOffset now, bool onlyCount = false)
    {
        int removed = 0, removedForSize = 0;
        long? counted = null;
        using var connection = Open();
        using (var transaction = connection.BeginTransaction())
        {
            if (policy.MaxAge is { } maxAge && maxAge > TimeSpan.Zero)
            {
                // The first condition follows from the second; it is what finds the old ones without reading all.
                removed = connection.Run($"DELETE FROM clips AS c WHERE {Unprotected} AND c.last_used_utc < $cutoff AND {Aging} < $cutoff;", ("$cutoff", now - maxAge));
            }

            if (policy.MaxTotalBytes > 0)
            {
                counted = (long)connection.Value($"SELECT coalesce(sum(c.size_bytes), 0) FROM clips c WHERE {Unprotected} AND {Listed};")!;
                foreach (var (id, size) in counted > policy.MaxTotalBytes ? InDeletionOrder(connection, policy.MaxTotalBytes) : [])
                {
                    if (counted <= policy.MaxTotalBytes)
                    {
                        break;
                    }

                    removedForSize += connection.Run("DELETE FROM clips WHERE id = $id;", ("$id", id));
                    counted -= size;
                }
            }

            connection.Run("DELETE FROM deleted_hashes WHERE deleted_utc < $cutoff;", ("$cutoff", now - DeletionMemory));
            if (onlyCount)
            {
                transaction.Rollback();
                return new PruneResult(removed + removedForSize, removedForSize, counted);
            }

            transaction.Commit();
        }

        Shrink(connection, removed + removedForSize);
        return new PruneResult(removed + removedForSize, removedForSize, counted);
    }

    /// <summary>
    /// First what is larger than the whole limit: nothing else would make room for it. Then pictures and files, the oldest
    /// first, then the rest. The newest entry comes last, so that a picture just copied does not go before old texts.
    /// </summary>
    private static List<(long Id, long Size)> InDeletionOrder(SqliteConnection connection, long limit) => connection.Read(
        $"""
        SELECT c.id, c.size_bytes FROM clips c WHERE {Unprotected} AND {Listed}
        ORDER BY c.size_bytes > $limit DESC, c.id = (SELECT c.id FROM clips c WHERE {Unprotected} AND {Listed} ORDER BY {Aging} DESC, c.id DESC LIMIT 1),
                 {Kinds(ClipKind.Image, ClipKind.Files)} DESC, {Aging}, c.id;
        """,
        row => (row.GetInt64(0), row.GetInt64(1)),
        ("$limit", limit));

    public StoreStats GetStats()
    {
        using var connection = Open();
        return connection.Read(
            $"""
            SELECT count(*), coalesce(sum(c.is_pinned), 0), coalesce(sum(c.size_bytes), 0),
                   coalesce(sum(EXISTS (SELECT 1 FROM clip_groups cg WHERE cg.clip_id = c.id)), 0), (SELECT count(*) FROM forgotten)
            FROM clips c WHERE {Listed};
            """,
            row => new StoreStats(row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3), row.GetInt64(4)))[0];
    }

    public RetentionStats GetRetentionStats()
    {
        using var connection = Open();
        long fileBytes = (long)connection.Value("PRAGMA page_count;")! * (long)connection.Value("PRAGMA page_size;")!;
        return connection.Read(
            $"""
            SELECT coalesce(sum(u), 0), coalesce(sum(iif(u, size_bytes, 0)), 0), coalesce(sum(NOT u), 0), coalesce(sum(iif(u, 0, size_bytes)), 0),
                   coalesce(max(size_bytes), 0)
            FROM (SELECT c.size_bytes, {Unprotected} AS u FROM clips c WHERE {Listed});
            """,
            row => new RetentionStats(row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3), row.GetInt64(4), fileBytes))[0];
    }

    /// <summary>How many entries a part of <see cref="StoredData"/> has.</summary>
    public long CountStored(IReadOnlyList<StoredSelection> part)
    {
        using var connection = Open();
        return (long)connection.Value($"SELECT count(*) FROM clips c WHERE {AnyOf(part)};")!;
    }

    public int DeleteStored(IReadOnlyList<StoredSelection> parts, DateTimeOffset now)
    {
        using var connection = Open();
        int deleted;
        using (var transaction = connection.BeginTransaction())
        {
            var hashes = connection.Read($"DELETE FROM clips AS c WHERE {AnyOf(parts)} RETURNING content_hash;", row => row.GetString(0));
            foreach (string hash in hashes)
            {
                RememberDeleted(connection, hash, now);
            }

            deleted = hashes.Count;
            transaction.Commit();
        }

        Shrink(connection, deleted);
        return deleted;
    }

    private static string AnyOf(IReadOnlyList<StoredSelection> selections)
    {
        return selections.Count == 0 ? "0" : string.Join(" OR ", selections.Select(selection =>
        {
            string origins = selection.Origins is { } list ? $" AND c.origin {(selection.ExcludeOrigins ? "NOT " : string.Empty)}IN ({string.Join(", ", list.Select(origin => (int)origin))})" : string.Empty;
            return $"({Condition(selection.Filter) ?? "1"}{origins} AND {(selection.Protection == StoredProtection.Unprotected ? string.Empty : "NOT ")}{Unprotected})";
        }));
    }

    private static void RememberDeleted(SqliteConnection connection, string hash, DateTimeOffset now) =>
        connection.Run("INSERT OR REPLACE INTO deleted_hashes (content_hash, deleted_utc) VALUES ($hash, $now);", ("$hash", hash), ("$now", now));

    private static void Undelete(SqliteConnection connection, string hash) =>
        connection.Run("DELETE FROM deleted_hashes WHERE content_hash = $hash;", ("$hash", hash));

    /// <summary>Whether the user deleted this content, or cleared the history after it was copied.</summary>
    private static bool WasDeleted(SqliteConnection connection, string hash, long when) => connection.Exists(
        """
        SELECT 1 WHERE EXISTS (SELECT 1 FROM deleted_hashes WHERE content_hash = $hash)
            OR $when <= (SELECT CAST(value AS INTEGER) FROM meta WHERE key = 'last_clear_utc')
        """,
        ("$hash", hash), ("$when", when));

    /// <summary>Gives freed space back to the disk; not possible inside a transaction.</summary>
    private static void Shrink(SqliteConnection connection, int removed)
    {
        if (removed > 0)
        {
            connection.Run("PRAGMA incremental_vacuum;");
        }
    }
}
