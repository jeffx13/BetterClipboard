using BetterClipboard.Core.Content;
using BetterClipboard.Core.Prompts;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

/// <summary>
/// The prompt archive: one row for every time the user sent a prompt to Claude Code or Codex, read from the agents' own
/// files, which the agents delete after a while. A prompt becomes an entry of the history only when the user pastes, copies,
/// pins or groups it; the limits of the history do not apply here.
/// </summary>
public sealed partial class ClipStore
{
    private const string PromptColumns = "p.id, p.agent, p.text_hash, p.preview, p.project, p.session_id, p.image_count, p.is_command, length(p.text)";

    /// <summary>Stores what was read from one file of an agent, and how far it was read.</summary>
    /// <param name="writeCheckpoint">False for all but the last part of a large file, so that an interrupted import starts over.</param>
    public PromptIngestResult IngestPrompts(PromptBatch batch, long maxPromptBytes, bool writeCheckpoint, DateTimeOffset now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        int added = 0, merged = 0;
        var notBefore = batch.RewrittenAfterUtc - PromptRules.RewriteMargin;
        foreach (var prompt in batch.SkipPrompts ? [] : batch.Prompts)
        {
            if (prompt.SizeBytes > maxPromptBytes || prompt.SentUtc <= notBefore || IsForgotten(connection, prompt.Fingerprint) || WasDeleted(connection, prompt))
            {
                continue;
            }

            if (connection.Run("UPDATE prompts SET sent_utc = min(sent_utc, $sent) WHERE prompt_key = $key;", ("$sent", prompt.SentUtc), ("$key", prompt.Key)) > 0
                || MergeCodexTwin(connection, prompt))
            {
                merged++;
            }
            else
            {
                Insert(connection, prompt);
                added++;
            }
        }

        if (writeCheckpoint)
        {
            // Skipped prompts count as read: they were left out on purpose.
            var newest = batch.Prompts.Select(prompt => (DateTimeOffset?)prompt.SentUtc).Append(batch.Checkpoint.HighWaterUtc).Max();
            SaveCheckpoint(connection, batch, batch.Checkpoint with { HighWaterUtc = newest }, now);
        }

        transaction.Commit();
        return new PromptIngestResult(added, merged, batch.Prompts.Count - added - merged);
    }

    /// <summary>One page of the archive, the last sent first; each text once, or every sending of it.</summary>
    public IReadOnlyList<PromptSummary> QueryPrompts(PromptQuery query, bool includeText, CancellationToken cancellationToken = default)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var (conditions, search) = Scope(query, command, cancellationToken);
        string Rank(string id, string sent) => search is { IsRanked: true } ? TextSearch.Rank(id, "0", sent) : "NULL";
        string text = includeText ? "p.text" : "NULL";
        // The texts are grouped and cut to a page before anything else is read of them.
        command.CommandText = query.Distinct
            ? $"""
               SELECT {PromptColumns}, {text}, g.last_sent, g.first_sent, g.sends
               FROM (SELECT p.agent, p.text_hash, max(p.sent_utc) AS last_sent, min(p.sent_utc) AS first_sent, count(*) AS sends, max(p.id) AS last_id, {Rank("max(p.id)", "max(p.sent_utc)")} AS rank
                     FROM prompts p{Where(conditions)}
                     GROUP BY p.agent, p.text_hash
                     ORDER BY rank DESC, last_sent DESC, last_id DESC
                     LIMIT $limit OFFSET $offset) g
               JOIN prompts p ON p.id = (SELECT id FROM prompts WHERE agent = g.agent AND text_hash = g.text_hash ORDER BY sent_utc DESC, id DESC LIMIT 1)
               ORDER BY g.rank DESC, g.last_sent DESC, g.last_id DESC;
               """
            : $"""
               SELECT {PromptColumns}, {text}, p.sent_utc, p.sent_utc, 1
               FROM prompts p{Where(conditions)}
               ORDER BY {Rank("p.id", "p.sent_utc")} DESC, p.sent_utc DESC, p.id DESC
               LIMIT $limit OFFSET $offset;
               """;
        command.Add(("$limit", Math.Max(1, query.Limit)), ("$offset", Math.Max(0, query.Offset)));
        return TextSearch.Run(search, () => command.Read(row =>
        {
            var prompt = ReadPrompt(row);
            return search is { IsRanked: true } ? prompt with { SearchQuality = search.QualityOf(prompt.Id) } : prompt;
        }));
    }

    /// <summary>How many prompts a query finds, whatever its page.</summary>
    public int CountPrompts(PromptQuery query, CancellationToken cancellationToken = default)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var (conditions, search) = Scope(query, command, cancellationToken);
        command.CommandText = query.Distinct
            ? $"SELECT count(*) FROM (SELECT 1 FROM prompts p{Where(conditions)} GROUP BY p.agent, p.text_hash);"
            : $"SELECT count(*) FROM prompts p{Where(conditions)};";
        return TextSearch.Run(search, () => command.Read(row => row.GetInt32(0))[0]);
    }

    private (List<string> Conditions, TextSearch? Search) Scope(PromptQuery query, SqliteCommand command, CancellationToken cancellationToken)
    {
        var conditions = new List<string>();
        if (query.Agent is { } agent)
        {
            conditions.Add("p.agent = $agent");
            command.Add(("$agent", agent));
        }

        if (query.SentSince is { } since)
        {
            conditions.Add("p.sent_utc >= $since");
            command.Add(("$since", since));
        }

        var search = TextSearch.Start(command.Connection!, query.SearchText, query.SearchOptions, query.SearchAlternates, ref promptMemo, pinnedFirst: false, cancellationToken);
        search?.AddTo(command, conditions, "prompts", "p.id", "p.text_hash", "p.search_text", title: null);
        return (conditions, search);
    }

    public PromptSummary? GetPrompt(long id)
    {
        using var connection = Open();
        return connection.Read($"SELECT {PromptColumns}, p.text, p.sent_utc, p.sent_utc, 1 FROM prompts p WHERE p.id = $id;", ReadPrompt, ("$id", id)).FirstOrDefault();
    }

    /// <param name="agent">Null for both.</param>
    public PromptStats GetPromptStats(PromptAgent? agent)
    {
        using var connection = Open();
        return connection.Read(
            """
            SELECT count(*), count(DISTINCT text_hash), (SELECT count(*) FROM prompt_files WHERE agent = coalesce($agent, agent))
            FROM prompts WHERE agent = coalesce($agent, agent);
            """,
            row => new PromptStats(row.GetInt64(0), row.GetInt64(1), row.GetInt64(2)),
            ("$agent", agent))[0];
    }

    /// <summary>The files of an agent and how far each was read.</summary>
    public IReadOnlyList<PromptFile> GetPromptFiles(PromptAgent agent)
    {
        using var connection = Open();
        return connection.Read(
            """
            SELECT kind, file_key, path, read_offset, file_length, last_write_utc, file_id, head_hash, anchor_hash, high_water_utc, rewrites,
                   thread_id, thread_started_utc, thread_cwd, thread_excluded
            FROM prompt_files WHERE agent = $agent;
            """,
            row => new PromptFile(
                agent, (PromptSourceKind)row.GetInt32(0), row.GetString(1), row.GetString(2),
                new TailCheckpoint
                {
                    Offset = row.GetInt64(3),
                    Length = row.GetInt64(4),
                    LastWriteUtc = new DateTimeOffset(row.GetInt64(5), TimeSpan.Zero),
                    FileId = row.Text(6),
                    HeadHash = row.GetString(7),
                    AnchorHash = row.GetString(8),
                    HighWaterUtc = row.OptionalTime(9),
                    Rewrites = row.GetInt32(10),
                },
                row.Text(11) is { } thread ? new CodexThread(thread, row.OptionalTime(12), row.Text(13), row.Text(14)) : null),
            ("$agent", agent));
    }

    /// <summary>Deletes every sending of a text. Reading the files again does not bring it back; sending it again does.</summary>
    public int DeletePrompts(PromptAgent agent, string textHash, DateTimeOffset now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        int deleted = connection.Run("DELETE FROM prompts WHERE agent = $agent AND text_hash = $hash;", ("$agent", agent), ("$hash", textHash));
        connection.Run(
            """
            INSERT INTO prompt_tombstones (agent, text_hash, deleted_utc) VALUES ($agent, $hash, $now)
            ON CONFLICT DO UPDATE SET deleted_utc = max(deleted_utc, excluded.deleted_utc);
            """,
            ("$agent", agent), ("$hash", textHash), ("$now", now));
        transaction.Commit();
        return deleted;
    }

    /// <summary>Empties an agent's archive. Its files count as unread then: switching the list on again reads them anew.</summary>
    public int ClearPrompts(PromptAgent agent)
    {
        using var connection = Open();
        int deleted;
        using (var transaction = connection.BeginTransaction())
        {
            deleted = connection.Run("DELETE FROM prompts WHERE agent = $agent;", ("$agent", agent));
            connection.Run("DELETE FROM prompt_files WHERE agent = $agent;", ("$agent", agent));
            connection.Run("DELETE FROM prompt_tombstones WHERE agent = $agent;", ("$agent", agent));
            connection.Run("DELETE FROM meta WHERE key = $key;", ("$key", StateKey(PromptArchiveState.ImportedStateName(agent))));
            transaction.Commit();
        }

        Shrink(connection, deleted);
        return deleted;
    }

    private static bool WasDeleted(SqliteConnection connection, AgentPrompt prompt) => connection.Exists(
        "SELECT 1 FROM prompt_tombstones WHERE agent = $agent AND text_hash = $hash AND deleted_utc >= $sent", ("$agent", prompt.Agent), ("$hash", prompt.TextHash), ("$sent", prompt.SentUtc));

    /// <summary>
    /// Codex writes a prompt twice, in its history and in the session's file. Whichever is read first, one row stays: with
    /// the key of the session's record and the earlier of the two times.
    /// </summary>
    private static bool MergeCodexTwin(SqliteConnection connection, AgentPrompt prompt)
    {
        if (prompt.SessionId is null || prompt.Source is not (PromptSourceKind.CodexHistory or PromptSourceKind.CodexRollout))
        {
            return false;
        }

        bool fromSession = prompt.Source == PromptSourceKind.CodexRollout;
        var twin = connection.Value(
            $"""
            SELECT id FROM prompts
            WHERE agent = $agent AND session_id = $session AND text_hash = $hash AND sent_utc BETWEEN $from AND $to{(fromSession ? " AND source = $history" : string.Empty)}
            ORDER BY abs(sent_utc - $sent) LIMIT 1;
            """,
            ("$agent", prompt.Agent), ("$session", prompt.SessionId), ("$hash", prompt.TextHash), ("$sent", prompt.SentUtc),
            ("$from", prompt.SentUtc - PromptRules.CodexMergeWindow), ("$to", prompt.SentUtc + PromptRules.CodexMergeWindow), ("$history", PromptSourceKind.CodexHistory));
        return twin is not null && connection.Run(
            $"""
            UPDATE prompts SET sent_utc = min(sent_utc, $sent)
                {(fromSession ? ", prompt_key = $key, source = $source, project = coalesce($project, project), image_count = max(image_count, $images)" : string.Empty)}
            WHERE id = $id;
            """,
            ("$id", twin), ("$sent", prompt.SentUtc), ("$key", prompt.Key), ("$source", prompt.Source), ("$project", prompt.Project), ("$images", prompt.ImageCount)) > 0;
    }

    private static void Insert(SqliteConnection connection, AgentPrompt prompt) => connection.Run(
        """
        INSERT INTO prompts (agent, prompt_key, source, session_id, project, sent_utc, text, search_text, preview, text_hash, fingerprint, image_count, is_command)
        VALUES ($agent, $key, $source, $session, $project, $sent, $text, $search, $preview, $hash, $fingerprint, $images, $command);
        """,
        ("$agent", prompt.Agent), ("$key", prompt.Key), ("$source", prompt.Source), ("$session", prompt.SessionId), ("$project", prompt.Project), ("$sent", prompt.SentUtc),
        ("$text", prompt.Text), ("$search", prompt.Text[..Math.Min(prompt.Text.Length, ContentClassifier.SearchMaxChars)]), ("$preview", ContentClassifier.BuildTextPreview(prompt.Text)),
        ("$hash", prompt.TextHash), ("$fingerprint", prompt.Fingerprint), ("$images", prompt.ImageCount), ("$command", prompt.IsCommand));

    private static void SaveCheckpoint(SqliteConnection connection, PromptBatch batch, TailCheckpoint checkpoint, DateTimeOffset now) => connection.Run(
        """
        INSERT INTO prompt_files (agent, file_key, kind, path, read_offset, file_length, last_write_utc, file_id, head_hash, anchor_hash,
                                  high_water_utc, rewrites, thread_id, thread_cwd, thread_started_utc, thread_excluded, updated_utc)
        VALUES ($agent, $key, $kind, $path, $offset, $length, $write, $fileId, $head, $anchor, $high, $rewrites, $threadId, $threadCwd, $threadStarted, $threadExcluded, $now)
        ON CONFLICT DO UPDATE SET
            kind = excluded.kind, path = excluded.path, read_offset = excluded.read_offset, file_length = excluded.file_length,
            last_write_utc = excluded.last_write_utc, file_id = excluded.file_id, head_hash = excluded.head_hash,
            anchor_hash = excluded.anchor_hash, high_water_utc = excluded.high_water_utc, rewrites = excluded.rewrites,
            thread_id = coalesce(excluded.thread_id, thread_id), thread_cwd = coalesce(excluded.thread_cwd, thread_cwd),
            thread_started_utc = coalesce(excluded.thread_started_utc, thread_started_utc),
            thread_excluded = iif(excluded.thread_id IS NULL, thread_excluded, excluded.thread_excluded),
            updated_utc = excluded.updated_utc;
        """,
        ("$agent", batch.Agent), ("$key", batch.FileKey), ("$kind", batch.Kind), ("$path", batch.Path), ("$offset", checkpoint.Offset), ("$length", checkpoint.Length),
        ("$write", checkpoint.LastWriteUtc.UtcTicks), ("$fileId", checkpoint.FileId), ("$head", checkpoint.HeadHash), ("$anchor", checkpoint.AnchorHash),
        ("$high", checkpoint.HighWaterUtc), ("$rewrites", checkpoint.Rewrites), ("$threadId", batch.Thread?.Id), ("$threadCwd", batch.Thread?.Cwd),
        ("$threadStarted", batch.Thread?.StartedUtc), ("$threadExcluded", batch.Thread?.ExcludedAs), ("$now", now));

    private static PromptSummary ReadPrompt(SqliteDataReader row) => new()
    {
        Id = row.GetInt64(0),
        Agent = (PromptAgent)row.GetInt32(1),
        TextHash = row.GetString(2),
        Preview = row.GetString(3),
        Project = row.Text(4),
        SessionId = row.Text(5),
        ImageCount = row.GetInt32(6),
        IsCommand = row.GetBoolean(7),
        TextLength = row.GetInt32(8),
        Text = row.Text(9),
        LastSentUtc = row.Time(10),
        FirstSentUtc = row.Time(11),
        Sends = row.GetInt32(12),
    };
}
