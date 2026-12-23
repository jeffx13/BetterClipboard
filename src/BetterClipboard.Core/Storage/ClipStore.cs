using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

/// <param name="Changed">Whether the entry looks different or stands elsewhere now.</param>
public sealed record UpsertResult(ClipEntry Entry, bool IsNew, bool Changed);

/// <summary>
/// The history file: one row per content with its clipboard formats, in SQLite, encrypted when a key is given.
/// Every call opens a pooled connection, so any thread may call; writes that belong together share a transaction.
/// </summary>
public sealed partial class ClipStore : IDisposable
{
    public const int SchemaVersion = 1;
    public const int KeyLength = 32;

    /// <summary>SQLite's answer both to a wrong key and to a file that is no database.</summary>
    private const int NotADatabase = 26;

    private const char FormatNameSeparator = '\u001F';

    private const string EntryColumns =
        """
        c.id, c.kind, c.preview, c.content_hash, c.created_utc, c.last_used_utc, c.use_count, c.is_pinned, c.origin,
        c.source_app_name, c.source_app_path, c.size_bytes, c.format_names, c.image_width, c.image_height,
        c.thumbnail IS NOT NULL, (SELECT group_concat(cg.group_id) FROM clip_groups cg WHERE cg.clip_id = c.id),
        coalesce(c.path_count, 0), c.run_last_utc, c.source_title, c.edited_utc,
        c.file_path, c.file_size, c.file_created_utc, c.file_modified_utc, c.file_format, c.title, c.picture_text
        """;

    private readonly string connectionString;

    static ClipStore() => SQLitePCL.Batteries_V2.Init();

    public ClipStore(string databasePath, byte[]? encryptionKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        if (encryptionKey is not null && encryptionKey.Length != KeyLength)
        {
            throw new ArgumentException($"The encryption key must be {KeyLength} bytes.", nameof(encryptionKey));
        }

        DatabasePath = Path.GetFullPath(databasePath);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            DefaultTimeout = 30, // seconds a write waits for another connection's
            Password = encryptionKey is null ? null : Convert.ToHexStringLower(encryptionKey),
        }.ToString();
    }

    public string DatabasePath { get; }

    /// <summary>Opens or creates the file.</summary>
    /// <exception cref="HistoryUnreadableException">The key does not fit, or the file is no database.</exception>
    public void Initialize()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        try
        {
            using var connection = Open();
            // The first only takes effect before there is a table, the second only outside a transaction.
            connection.Run("PRAGMA auto_vacuum = INCREMENTAL;");
            connection.Run("PRAGMA journal_mode = WAL;");
            using var transaction = connection.BeginTransaction();
            if (connection.Value("PRAGMA user_version;") is long version and > SchemaVersion)
            {
                throw new InvalidOperationException($"The history file (version {version}) was written by a newer BetterClipboard.");
            }

            CreateSchema(connection);
            connection.Run($"PRAGMA user_version = {SchemaVersion};");
            transaction.Commit();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == NotADatabase)
        {
            Dispose(); // or the file could not be moved away
            throw new HistoryUnreadableException($"The history file '{DatabasePath}' cannot be opened with this key, or is no database.", ex);
        }
    }

    /// <summary>Closes the file, which also folds SQLite's side files into it. Using the store again opens it again.</summary>
    public void Dispose()
    {
        using var pooled = new SqliteConnection(connectionString);
        SqliteConnection.ClearPool(pooled);
    }

    /// <summary>Stores a capture, or finds the entry that already holds its content.</summary>
    /// <param name="bumpIfExists">Whether an entry with this content moves to the top (a new copy) or stays where it is (an import).</param>
    /// <returns>Null when an import brings back what the user deleted.</returns>
    public UpsertResult? Upsert(ClipCapture capture, ClassifiedClip classified, ImageAnalysis? image, bool bumpIfExists)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var result = Upsert(connection, capture, classified, image, bumpIfExists);
        transaction.Commit();
        return result;
    }

    private static UpsertResult? Upsert(SqliteConnection connection, ClipCapture capture, ClassifiedClip classified, ImageAnalysis? image, bool bumpIfExists)
    {
        long when = capture.CapturedAtUtc.ToUnixTimeMilliseconds();
        string hash = classified.ContentHash;
        long? runAt = capture.Origin is ClipOrigin.RunDialog or ClipOrigin.RunDialogHistory ? when : null;
        var known = connection.Read("SELECT id FROM clips WHERE content_hash = $hash;", row => (long?)row.GetInt64(0), ("$hash", hash)).FirstOrDefault();

        if (capture.Origin is ClipOrigin.WindowsHistory or ClipOrigin.WindowsPinned or ClipOrigin.RunDialogHistory
            or ClipOrigin.ShareX or ClipOrigin.WindowsScreenshot or ClipOrigin.NotepadPlusPlusTab)
        {
            if (known is null && WasDeleted(connection, hash, when))
            {
                return null;
            }
        }
        else
        {
            Undelete(connection, hash);
        }

        if (known is { } shared)
        {
            // It stands for this capture too now: a tracked document must not rewrite it any more.
            DisownEntry(connection, shared);
        }

        (string, object?)[] values =
        [
            ("$id", known), ("$hash", hash), ("$when", when), ("$run", runAt), ("$pinned", capture.Pin), ("$origin", capture.Origin),
            ("$kind", classified.Kind), ("$search", classified.SearchText), ("$paths", classified.PathCount),
            ("$preview", classified.Kind == ClipKind.Image ? ContentClassifier.DescribeImage(image?.Width, image?.Height) : classified.Preview),
            ("$appName", capture.Source?.DisplayName), ("$appPath", capture.Source?.ExecutablePath), ("$sourceTitle", capture.SourceTitle),
            ("$size", capture.TotalBytes), ("$formats", FormatNamesOf(capture)),
            ("$width", image?.Width), ("$height", image?.Height), ("$thumb", image?.ThumbnailPng),
            .. FileValues(capture.File),
        ];
        if (known is not { } id)
        {
            id = (long)connection.Value(
                """
                INSERT INTO clips (kind, preview, search_text, content_hash, created_utc, last_used_utc, is_pinned, pinned_utc, origin,
                                   source_app_name, source_app_path, size_bytes, format_names, image_width, image_height, thumbnail,
                                   path_count, run_last_utc, source_title, file_path, file_size, file_created_utc, file_modified_utc, file_format)
                VALUES ($kind, $preview, $search, $hash, $when, $when, $pinned, iif($pinned, $when, NULL), $origin,
                        $appName, $appPath, $size, $formats, $width, $height, $thumb,
                        $paths, $run, $sourceTitle, $filePath, $fileSize, $fileCreated, $fileModified, $fileFormat)
                RETURNING id;
                """,
                values)!;
            InsertFormats(connection, id, capture.Formats);
            return new UpsertResult(GetEntry(connection, id)!, IsNew: true, Changed: true);
        }

        bool changed = false;
        if (bumpIfExists)
        {
            // The newest copy decides what is pasted. A picture keeps the text read in it, and a file replaces the old one whole.
            connection.Run(
                """
                UPDATE clips SET
                    kind = $kind, preview = $preview, path_count = $paths, size_bytes = $size, format_names = $formats,
                    search_text = CASE WHEN $kind = 4 AND kind = 4 THEN search_text ELSE $search END,
                    last_used_utc = max(last_used_utc, $when), use_count = use_count + 1,
                    is_pinned = max(is_pinned, $pinned), pinned_utc = iif($pinned, coalesce(pinned_utc, $when), pinned_utc),
                    source_app_name = coalesce($appName, source_app_name), source_app_path = coalesce($appPath, source_app_path),
                    source_title = coalesce($sourceTitle, source_title),
                    image_width = coalesce($width, image_width), image_height = coalesce($height, image_height),
                    thumbnail = coalesce($thumb, thumbnail),
                    run_last_utc = coalesce(max(coalesce(run_last_utc, 0), $run), run_last_utc)
                WHERE id = $id;
                """,
                values);
            if (capture.File is not null)
            {
                WriteFile(connection, id, capture.File);
            }

            ReplaceFormats(connection, id, capture.Formats);
            changed = true;
        }
        else
        {
            changed |= capture.Pin && connection.Run("UPDATE clips SET is_pinned = 1, pinned_utc = coalesce(pinned_utc, $when) WHERE id = $id AND is_pinned = 0;", values) > 0;
            changed |= runAt is not null && connection.Run("UPDATE clips SET run_last_utc = $run WHERE id = $id AND coalesce(run_last_utc, 0) < $run;", values) > 0;
            changed |= capture.File is not null && WriteFile(connection, id, capture.File, onlyIfMissing: true);
        }

        return new UpsertResult(GetEntry(connection, id)!, IsNew: false, changed);
    }

    public ClipEntry? GetEntry(long id)
    {
        using var connection = Open();
        return GetEntry(connection, id);
    }

    public IReadOnlyList<ClipFormatData> GetFormats(long id)
    {
        using var connection = Open();
        return GetFormats(connection, id);
    }

    /// <summary>The first of <paramref name="names"/> the entry has, without reading its other formats.</summary>
    public ClipFormatData? GetFirstFormat(long id, IReadOnlyList<string> names)
    {
        using var connection = Open();
        var stored = connection.Read("SELECT ordinal, name FROM clip_formats WHERE clip_id = $id ORDER BY ordinal;",
            row => (Ordinal: row.GetInt64(0), Name: row.GetString(1)), ("$id", id));
        return names.SelectMany(name => stored.Where(format => format.Name == name))
            .Select(format => connection.Value("SELECT data FROM clip_formats WHERE clip_id = $id AND ordinal = $ordinal;", ("$id", id), ("$ordinal", format.Ordinal)) is byte[] data
                ? new ClipFormatData(format.Name, data)
                : null)
            .FirstOrDefault();
    }

    public byte[]? GetThumbnail(long id)
    {
        using var connection = Open();
        return connection.Value("SELECT thumbnail FROM clips WHERE id = $id;", ("$id", id)) as byte[];
    }

    public bool SetPinned(long id, bool pinned, DateTimeOffset now)
    {
        using var connection = Open();
        return connection.Run(
            """
            UPDATE clips SET
                is_pinned = $pinned,
                pinned_utc = iif($pinned, coalesce(pinned_utc, $now), NULL),
                retain_from_utc = iif(is_pinned AND NOT $pinned, $now, retain_from_utc)
            WHERE id = $id;
            DELETE FROM pending_deletes WHERE clip_id = $id;
            """,
            ("$pinned", pinned), ("$now", now), ("$id", id)) > 0;
    }

    /// <summary>Counts a use and moves the entry to the top. One that stays in its place still counts as young for the age limit.</summary>
    public bool Touch(long id, DateTimeOffset now, bool toTop = true)
    {
        using var connection = Open();
        string moment = toTop ? "last_used_utc = max(last_used_utc, $now)" : "retain_from_utc = $now";
        return connection.Run($"UPDATE clips SET {moment}, use_count = use_count + 1 WHERE id = $id;", ("$now", now), ("$id", id)) > 0;
    }

    /// <summary>Gives the entry a title of the user's, or takes it away.</summary>
    public ClipEntry? SetTitle(long id, string? title)
    {
        using var connection = Open();
        return connection.Run("UPDATE clips SET title = $title WHERE id = $id;", ("$title", CardTitles.Normalize(title)), ("$id", id)) > 0 ? GetEntry(connection, id) : null;
    }

    /// <summary>A small value some part of the app remembers, under a name of its own.</summary>
    public string? GetStateValue(string name)
    {
        string key = StateKey(name);
        using var connection = Open();
        return connection.Value("SELECT value FROM meta WHERE key = $key;", ("$key", key)) as string;
    }

    public void SetStateValue(string name, string value)
    {
        string key = StateKey(name);
        using var connection = Open();
        connection.Run("INSERT OR REPLACE INTO meta (key, value) VALUES ($key, $value);", ("$key", key), ("$value", value));
    }

    private static string StateKey(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return "state." + name;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            // Off by default, and per connection. Temporary files would not be encrypted, so there are none.
            connection.Run("PRAGMA foreign_keys = ON; PRAGMA synchronous = NORMAL; PRAGMA temp_store = MEMORY;");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static string FormatNamesOf(ClipCapture capture) => string.Join(FormatNameSeparator, capture.Formats.Select(format => format.Name));

    private static void ReplaceFormats(SqliteConnection connection, long id, IReadOnlyList<ClipFormatData> formats)
    {
        connection.Run("DELETE FROM clip_formats WHERE clip_id = $id;", ("$id", id));
        InsertFormats(connection, id, formats);
    }

    private static void InsertFormats(SqliteConnection connection, long id, IReadOnlyList<ClipFormatData> formats)
    {
        for (int i = 0; i < formats.Count; i++)
        {
            connection.Run("INSERT INTO clip_formats (clip_id, ordinal, name, data) VALUES ($id, $ordinal, $name, $data);",
                ("$id", id), ("$ordinal", i), ("$name", formats[i].Name), ("$data", formats[i].Data));
        }
    }

    private static List<ClipFormatData> GetFormats(SqliteConnection connection, long id) =>
        connection.Read("SELECT name, data FROM clip_formats WHERE clip_id = $id ORDER BY ordinal;", row => new ClipFormatData(row.GetString(0), (byte[])row.GetValue(1)), ("$id", id));

    private static ClipEntry? GetEntry(SqliteConnection connection, long id) =>
        connection.Read($"SELECT {EntryColumns} FROM clips c WHERE c.id = $id;", ReadEntry, ("$id", id)).FirstOrDefault();

    private static ClipEntry ReadEntry(SqliteDataReader row) => ReadEntry(row, null);

    private static ClipEntry ReadEntry(SqliteDataReader row, double? searchQuality) => new()
    {
        Id = row.GetInt64(0),
        Kind = (ClipKind)row.GetInt32(1),
        Preview = row.GetString(2),
        ContentHash = row.GetString(3),
        CreatedUtc = row.Time(4),
        LastUsedUtc = row.Time(5),
        UseCount = row.GetInt32(6),
        IsPinned = row.GetBoolean(7),
        Origin = (ClipOrigin)row.GetInt32(8),
        SourceAppName = row.Text(9),
        SourceAppPath = row.Text(10),
        SizeBytes = row.GetInt64(11),
        FormatNames = row.GetString(12).Split(FormatNameSeparator, StringSplitOptions.RemoveEmptyEntries),
        ImageWidth = row.Number(13),
        ImageHeight = row.Number(14),
        HasThumbnail = row.GetBoolean(15),
        GroupIds = [.. (row.Text(16) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).Order()],
        PathCount = row.GetInt32(17),
        LastRunUtc = row.OptionalTime(18),
        SourceTitle = row.Text(19),
        EditedUtc = row.OptionalTime(20),
        File = row.Text(21) is { } path ? new SourceFile(path, row.IsDBNull(22) ? null : row.GetInt64(22), row.OptionalTime(23), row.OptionalTime(24), row.Text(25)) : null,
        Title = CardTitles.Normalize(row.Text(26)),
        PictureText = row.Text(27),
        SearchQuality = searchQuality,
    };
}
