using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

/// <summary>Forget forever: only a fingerprint of the content stays, by which new copies of it are kept out.</summary>
public sealed partial class ClipStore
{
    private const string ForgottenColumns =
        "id, kind, text_length, file_count, image_width, image_height, source_app_name, forgotten_utc, blocked_count, last_blocked_utc";

    /// <summary>Deletes the entry, every entry with the same text, and archived prompts of that text.</summary>
    public ForgetResult? Forget(long id, DateTimeOffset now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        if (GetEntry(connection, id) is not { } entry)
        {
            return null;
        }

        var content = ContentClassifier.Classify(new ClipCapture { Formats = GetFormats(connection, id) });
        string fingerprint = ForgetFingerprint.Of(content?.PlainText, entry.ContentHash);
        List<long> removed = [id];
        if (content?.PlainText is { Length: > 0 } text && fingerprint != entry.ContentHash)
        {
            removed.AddRange(FindSameText(connection, text, fingerprint).Where(other => other != id));
        }

        var item = new ForgottenItem(0, entry.Kind, content?.PlainText?.Length, content is { Kind: ClipKind.Files } ? content.FilePaths.Count : null, entry.ImageWidth, entry.ImageHeight, entry.SourceAppName, now, 0, null);
        var result = Forget(connection, fingerprint, item, removed);
        transaction.Commit();
        return result;
    }

    /// <summary>Forgets a file list that need not be an entry.</summary>
    public ForgetResult ForgetFiles(IReadOnlyList<string> paths, string? sourceAppName, DateTimeOffset now)
    {
        string fingerprint = ContentHasher.ForFiles(paths);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var removed = connection.Read("SELECT id FROM clips WHERE content_hash = $hash;", row => row.GetInt64(0), ("$hash", fingerprint));
        var result = Forget(connection, fingerprint, new ForgottenItem(0, ClipKind.Files, null, paths.Count, null, null, sourceAppName, now, 0, null), removed);
        transaction.Commit();
        return result;
    }

    /// <summary>Forgets a text that need not be an entry.</summary>
    public ForgetResult ForgetText(string text, string? sourceAppName, DateTimeOffset now)
    {
        string fingerprint = ForgetFingerprint.ForText(text) ?? throw new ArgumentException("The text is only white space.", nameof(text));
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var removed = FindSameText(connection, text, fingerprint);
        var result = Forget(connection, fingerprint, new ForgottenItem(0, ClipKind.Text, text.Length, null, null, null, sourceAppName, now, 0, null), removed);
        transaction.Commit();
        return result;
    }

    public bool IsForgotten(string fingerprint)
    {
        using var connection = Open();
        return IsForgotten(connection, fingerprint);
    }

    public IReadOnlySet<string> GetForgottenFingerprints()
    {
        using var connection = Open();
        return connection.Read("SELECT fingerprint FROM forgotten;", row => row.GetString(0)).ToHashSet();
    }

    /// <summary>Counts a copy that was kept out.</summary>
    public bool RecordForgottenBlock(string fingerprint, DateTimeOffset now)
    {
        using var connection = Open();
        return connection.Run("UPDATE forgotten SET blocked_count = blocked_count + 1, last_blocked_utc = max(coalesce(last_blocked_utc, 0), $now) WHERE fingerprint = $fingerprint;",
            ("$fingerprint", fingerprint), ("$now", now)) > 0;
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<ForgottenItem> GetForgotten()
    {
        using var connection = Open();
        return connection.Read($"SELECT {ForgottenColumns} FROM forgotten ORDER BY forgotten_utc DESC, id DESC;", ReadForgotten);
    }

    public bool RemoveForgotten(long id)
    {
        using var connection = Open();
        return connection.Run("DELETE FROM forgotten WHERE id = $id;", ("$id", id)) > 0;
    }

    public int ClearForgotten()
    {
        using var connection = Open();
        return connection.Run("DELETE FROM forgotten;");
    }

    private static ForgetResult Forget(SqliteConnection connection, string fingerprint, ForgottenItem item, IReadOnlyList<long> removed)
    {
        connection.Run(
            """
            INSERT OR IGNORE INTO forgotten (fingerprint, kind, text_length, file_count, image_width, image_height, source_app_name, forgotten_utc)
            VALUES ($fingerprint, $kind, $length, $files, $width, $height, $app, $now);
            """,
            ("$fingerprint", fingerprint), ("$kind", item.Kind), ("$length", item.TextLength), ("$files", item.FileCount), ("$width", item.ImageWidth),
            ("$height", item.ImageHeight), ("$app", string.IsNullOrWhiteSpace(item.SourceAppName) ? null : item.SourceAppName), ("$now", item.ForgottenUtc));
        foreach (long id in removed)
        {
            connection.Run("DELETE FROM clips WHERE id = $id;", ("$id", id));
        }

        connection.Run("DELETE FROM prompts WHERE fingerprint = $fingerprint;", ("$fingerprint", fingerprint));
        return new ForgetResult(connection.Read($"SELECT {ForgottenColumns} FROM forgotten WHERE fingerprint = $fingerprint;", ReadForgotten, ("$fingerprint", fingerprint))[0], removed);
    }

    private static bool IsForgotten(SqliteConnection connection, string fingerprint) =>
        connection.Exists("SELECT 1 FROM forgotten WHERE fingerprint = $fingerprint", ("$fingerprint", fingerprint));

    /// <summary>Entries whose text differs at most in line ends and in the white space around it.</summary>
    private static List<long> FindSameText(SqliteConnection connection, string text, string fingerprint)
    {
        string normalized = ForgetFingerprint.NormalizeText(text);
        if (normalized.Length is 0 or > ContentClassifier.SearchMaxChars)
        {
            return [];
        }

        // The start of the first line rules out nearly every row before the slow comparison.
        string start = normalized.Split('\n')[0] is { Length: > 64 } line ? line[..64] : normalized.Split('\n')[0];
        return
        [
            .. connection.Read(
                    $"""
                    SELECT c.id FROM clips c
                    WHERE {Kinds(ClipKind.Text, ClipKind.RichText, ClipKind.Link, ClipKind.Color)} AND instr(c.search_text, $start) > 0
                        AND trim(replace(replace(c.search_text, char(13, 10), char(10)), char(13), char(10)), $spaces) = $text;
                    """,
                    row => row.GetInt64(0),
                    ("$start", start), ("$spaces", ForgetFingerprint.WhitespaceCharacters), ("$text", normalized))
                .Where(id => ContentClassifier.Classify(new ClipCapture { Formats = GetFormats(connection, id) })?.PlainText is { } other && ForgetFingerprint.ForText(other) == fingerprint),
        ];
    }

    private static ForgottenItem ReadForgotten(SqliteDataReader row) => new(
        row.GetInt64(0), (ClipKind)row.GetInt32(1), row.Number(2), row.Number(3), row.Number(4), row.Number(5), row.Text(6), row.Time(7), row.GetInt64(8), row.OptionalTime(9));
}
