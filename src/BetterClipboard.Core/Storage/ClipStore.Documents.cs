using BetterClipboard.Core.Content;
using BetterClipboard.Core.Documents;
using BetterClipboard.Core.Model;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

/// <summary>
/// Documents that another app keeps changing, such as the unsaved tabs of Notepad++. The entry of a document follows its
/// text, but only while nothing else stands for that entry: once a copy, an import, an edit or a second document gave the
/// same text, the next change starts an entry of its own, so that none of them loses its text.
/// </summary>
public sealed partial class ClipStore
{
    public TrackedDocumentOutcome RecordDocument(TrackedDocument document, ClassifiedClip classified, bool isImport)
    {
        string text = classified.PlainText ?? throw new ArgumentException("A document is text.", nameof(classified));
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var known = FindDocument(connection, document.Scope, document.Key);
        TrackedDocumentOutcome outcome;
        if (known?.Hash == classified.ContentHash)
        {
            ClipEntry? renamed = null;
            if (document.Title is { } title && title != known.Title)
            {
                SetSourceTitle(connection, known.ClipId, title);
                Remember(connection, document, known);
                renamed = known.ClipId is { } same ? GetEntry(connection, same) : null;
            }

            outcome = new TrackedDocumentOutcome(TrackedDocumentOutcomeKind.Unchanged, renamed);
        }
        else if (known?.ClipId is { } id && TextOf(connection, id) is { } stored)
        {
            var decision = TrackedDocumentRule.Decide(stored, text, known.Version);
            if (decision.Change == TrackedDocumentChange.Unchanged)
            {
                Remember(connection, document, known with { Hash = classified.ContentHash });
                outcome = new TrackedDocumentOutcome(TrackedDocumentOutcomeKind.Unchanged, GetEntry(connection, id));
            }
            else if (decision.Change == TrackedDocumentChange.UpdateInPlace && IsAlone(connection, document, id, known))
            {
                outcome = Follow(connection, document, classified, id, decision.Next);
            }
            else
            {
                outcome = StartEntry(connection, document, classified, previous: id, isImport);
            }
        }
        else
        {
            outcome = StartEntry(connection, document, classified, previous: null, isImport);
        }

        transaction.Commit();
        return outcome;
    }

    /// <summary>A document goes on under another key, for example a tab that was moved to another window.</summary>
    /// <returns>False when the old key is not known or the new one already is.</returns>
    public bool RenameDocument(string scope, string oldKey, string newKey, string? newTitle)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        if (FindDocument(connection, scope, newKey) is not null || FindDocument(connection, scope, oldKey) is not { } known)
        {
            return false;
        }

        connection.Run("UPDATE tracked_documents SET doc_key = $new, title = coalesce($title, title) WHERE scope = $scope AND doc_key = $old;",
            ("$scope", scope), ("$old", oldKey), ("$new", newKey), ("$title", newTitle));
        if (newTitle is not null)
        {
            SetSourceTitle(connection, known.ClipId, newTitle);
        }

        transaction.Commit();
        return true;
    }

    /// <summary>Stops following documents; their entries stay.</summary>
    /// <param name="keys">Null for all of the scope.</param>
    public int RemoveDocuments(string scope, IReadOnlyCollection<string>? keys)
    {
        using var connection = Open();
        return keys is null
            ? connection.Run("DELETE FROM tracked_documents WHERE scope = $scope;", ("$scope", scope))
            : keys.Sum(key => connection.Run("DELETE FROM tracked_documents WHERE scope = $scope AND doc_key = $key;", ("$scope", scope), ("$key", key)));
    }

    public bool IsTracked(long clipId)
    {
        using var connection = Open();
        return connection.Exists("SELECT 1 FROM tracked_documents WHERE clip_id = $id", ("$id", clipId));
    }

    private static TrackedDocumentOutcome Follow(SqliteConnection connection, TrackedDocument document, ClassifiedClip classified, long id, TrackedDocumentVersion next)
    {
        if (FindOther(connection, classified.ContentHash, id) is { } other)
        {
            DisownEntry(connection, other);
            Remember(connection, document, new Mapping(other, classified.ContentHash, TrackedDocumentVersion.Start(classified.PlainText!), IsAlone: false));
            return new TrackedDocumentOutcome(TrackedDocumentOutcomeKind.Updated, GetEntry(connection, other));
        }

        WriteText(connection, id, document.Capture, classified);
        connection.Run(
            """
            UPDATE clips SET source_title = coalesce($title, source_title),
                source_app_name = coalesce($appName, source_app_name), source_app_path = coalesce($appPath, source_app_path)
            WHERE id = $id;
            """,
            ("$id", id), ("$title", document.Title), ("$appName", document.Capture.Source?.DisplayName), ("$appPath", document.Capture.Source?.ExecutablePath));
        Remember(connection, document, new Mapping(id, classified.ContentHash, next, IsAlone: true));
        return new TrackedDocumentOutcome(TrackedDocumentOutcomeKind.Updated, GetEntry(connection, id));
    }

    private static TrackedDocumentOutcome StartEntry(SqliteConnection connection, TrackedDocument document, ClassifiedClip classified, long? previous, bool isImport)
    {
        var stored = Upsert(connection, document.Capture, classified, image: null, bumpIfExists: !isImport);
        // Deleted content is remembered without an entry, so that it is not offered again.
        Remember(connection, document, new Mapping(stored?.Entry.Id, classified.ContentHash, TrackedDocumentVersion.Start(classified.PlainText!), IsAlone: stored?.IsNew == true));
        var kind = stored is null ? TrackedDocumentOutcomeKind.Suppressed : previous is null ? TrackedDocumentOutcomeKind.Created : TrackedDocumentOutcomeKind.NewCopy;
        return new TrackedDocumentOutcome(kind, stored?.Entry, previous, stored?.IsNew == true);
    }

    private static Mapping? FindDocument(SqliteConnection connection, string scope, string key) => connection.Read(
        "SELECT clip_id, content_hash, lost_chars, peak_length, title, owns_clip FROM tracked_documents WHERE scope = $scope AND doc_key = $key;",
        row => new Mapping(row.IsDBNull(0) ? null : row.GetInt64(0), row.GetString(1), new TrackedDocumentVersion(row.GetInt64(2), row.GetInt64(3)), row.Number(5) == 1, row.Text(4)),
        ("$scope", scope), ("$key", key)).FirstOrDefault();

    private static void Remember(SqliteConnection connection, TrackedDocument document, Mapping mapping) => connection.Run(
        """
        INSERT OR REPLACE INTO tracked_documents (scope, doc_key, clip_id, content_hash, lost_chars, peak_length, title, seen_utc, owns_clip)
        VALUES ($scope, $key, $clip, $hash, $lost, $peak, $title, $seen, $alone);
        """,
        ("$scope", document.Scope), ("$key", document.Key), ("$clip", mapping.ClipId), ("$hash", mapping.Hash), ("$lost", mapping.Version.LostCharacters),
        ("$peak", mapping.Version.PeakLength), ("$title", document.Title), ("$seen", document.Capture.CapturedAtUtc), ("$alone", mapping.IsAlone));

    private static bool IsAlone(SqliteConnection connection, TrackedDocument document, long id, Mapping mapping) =>
        mapping.IsAlone && !connection.Exists("SELECT 1 FROM tracked_documents WHERE clip_id = $id AND NOT (scope = $scope AND doc_key = $key)",
            ("$id", id), ("$scope", document.Scope), ("$key", document.Key));

    /// <summary>Something else stands for the entry now, too.</summary>
    private static void DisownEntry(SqliteConnection connection, long id) =>
        connection.Run("UPDATE tracked_documents SET owns_clip = 0 WHERE clip_id = $id;", ("$id", id));

    private static string? TextOf(SqliteConnection connection, long id) =>
        connection.Value("SELECT data FROM clip_formats WHERE clip_id = $id AND name = $name ORDER BY ordinal LIMIT 1;", ("$id", id), ("$name", ClipFormatNames.UnicodeText)) is byte[] data
            ? UnicodeTextCodec.Decode(data)
            : null;

    private static void SetSourceTitle(SqliteConnection connection, long? id, string title) =>
        connection.Run("UPDATE clips SET source_title = $title WHERE id = $id;", ("$id", id), ("$title", title));

    /// <param name="IsAlone">Whether the document made the entry and nothing else has stood for it since.</param>
    private sealed record Mapping(long? ClipId, string Hash, TrackedDocumentVersion Version, bool IsAlone, string? Title = null);
}
