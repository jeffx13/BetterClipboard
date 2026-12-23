using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

public sealed partial class ClipStore
{
    /// <summary>What the tables of older versions may lack; added empty, before the indexes that need them.</summary>
    private static readonly (string Table, string[] Columns)[] LaterColumns =
    [
        ("clips",
        [
            "retain_from_utc INTEGER", "path_count INTEGER", "run_last_utc INTEGER", "source_title TEXT", "edited_utc INTEGER",
            "file_path TEXT", "file_size INTEGER", "file_created_utc INTEGER", "file_modified_utc INTEGER", "file_format TEXT",
            "title TEXT", "picture_text TEXT",
        ]),
        ("tracked_documents", ["owns_clip INTEGER"]),
    ];

    private static void CreateSchema(SqliteConnection connection)
    {
        foreach (var (table, columns) in LaterColumns)
        {
            var present = connection.Read("SELECT name FROM pragma_table_info($table);", row => row.GetString(0), ("$table", table));
            foreach (string column in columns.Where(column => present.Count > 0 && !present.Contains(column.Split(' ')[0])))
            {
                connection.Run($"ALTER TABLE {table} ADD COLUMN {column};");
            }
        }

        connection.Run(ClipTables);
        connection.Run(PromptTables);
    }

    private static readonly string ClipTables =
        $"""
        CREATE TABLE IF NOT EXISTS meta (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS clips (
            id                INTEGER PRIMARY KEY AUTOINCREMENT,
            kind              INTEGER NOT NULL,
            preview           TEXT    NOT NULL,
            search_text       TEXT    NOT NULL DEFAULT '',
            content_hash      TEXT    NOT NULL UNIQUE,
            created_utc       INTEGER NOT NULL,
            last_used_utc     INTEGER NOT NULL,
            use_count         INTEGER NOT NULL DEFAULT 1,
            is_pinned         INTEGER NOT NULL DEFAULT 0,
            pinned_utc        INTEGER,
            origin            INTEGER NOT NULL DEFAULT 0,
            source_app_name   TEXT,
            source_app_path   TEXT,
            size_bytes        INTEGER NOT NULL DEFAULT 0,
            format_names      TEXT    NOT NULL DEFAULT '',
            image_width       INTEGER,
            image_height      INTEGER,
            thumbnail         BLOB,
            retain_from_utc   INTEGER,
            path_count        INTEGER,
            run_last_utc      INTEGER,
            source_title      TEXT,
            edited_utc        INTEGER,
            file_path         TEXT,
            file_size         INTEGER,
            file_created_utc  INTEGER,
            file_modified_utc INTEGER,
            file_format       TEXT,
            title             TEXT,
            picture_text      TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_clips_recency ON clips (is_pinned DESC, last_used_utc DESC);
        CREATE INDEX IF NOT EXISTS ix_clips_kind ON clips (kind, last_used_utc DESC);
        CREATE INDEX IF NOT EXISTS ix_clips_size ON clips (is_pinned, size_bytes);
        CREATE INDEX IF NOT EXISTS ix_clips_run ON clips (last_used_utc DESC) WHERE run_last_utc IS NOT NULL;
        CREATE INDEX IF NOT EXISTS ix_clips_title ON clips (title) WHERE title IS NOT NULL;
        CREATE INDEX IF NOT EXISTS ix_clips_picture_unread ON clips (last_used_utc DESC) WHERE kind = 4 AND picture_text IS NULL;
        CREATE INDEX IF NOT EXISTS ix_clips_picture_text ON clips (id) WHERE picture_text IS NOT NULL AND picture_text <> '';
        CREATE TABLE IF NOT EXISTS clip_formats (
            clip_id INTEGER NOT NULL REFERENCES clips (id) ON DELETE CASCADE,
            ordinal INTEGER NOT NULL,
            name    TEXT    NOT NULL,
            data    BLOB    NOT NULL,
            PRIMARY KEY (clip_id, ordinal)
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS deleted_hashes (
            content_hash TEXT PRIMARY KEY,
            deleted_utc  INTEGER NOT NULL
        ) WITHOUT ROWID;
        {TextIndex("clips")}
        CREATE TABLE IF NOT EXISTS groups (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            name        TEXT    NOT NULL,
            glyph       TEXT    NOT NULL,
            sort_order  INTEGER NOT NULL,
            created_utc INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS clip_groups (
            clip_id   INTEGER NOT NULL REFERENCES clips (id) ON DELETE CASCADE,
            group_id  INTEGER NOT NULL REFERENCES groups (id) ON DELETE CASCADE,
            added_utc INTEGER NOT NULL,
            PRIMARY KEY (clip_id, group_id)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_clip_groups_group ON clip_groups (group_id, clip_id);
        CREATE TABLE IF NOT EXISTS pending_deletes (
            clip_id     INTEGER PRIMARY KEY REFERENCES clips (id) ON DELETE CASCADE,
            batch       INTEGER NOT NULL,
            cleared_utc INTEGER
        );
        CREATE TRIGGER IF NOT EXISTS pending_deletes_used AFTER UPDATE OF use_count, last_used_utc, edited_utc, is_pinned, title ON clips
            WHEN new.use_count <> old.use_count OR new.last_used_utc <> old.last_used_utc OR new.edited_utc IS NOT old.edited_utc
                OR new.is_pinned <> old.is_pinned OR new.title IS NOT old.title
        BEGIN
            DELETE FROM pending_deletes WHERE clip_id = new.id;
        END;
        CREATE TRIGGER IF NOT EXISTS pending_deletes_grouped AFTER INSERT ON clip_groups BEGIN
            DELETE FROM pending_deletes WHERE clip_id = new.clip_id;
        END;
        CREATE TABLE IF NOT EXISTS forgotten (
            id               INTEGER PRIMARY KEY AUTOINCREMENT,
            fingerprint      TEXT    NOT NULL UNIQUE,
            kind             INTEGER NOT NULL,
            text_length      INTEGER,
            file_count       INTEGER,
            image_width      INTEGER,
            image_height     INTEGER,
            source_app_name  TEXT,
            forgotten_utc    INTEGER NOT NULL,
            blocked_count    INTEGER NOT NULL DEFAULT 0,
            last_blocked_utc INTEGER
        );
        CREATE TABLE IF NOT EXISTS tracked_documents (
            scope        TEXT    NOT NULL,
            doc_key      TEXT    NOT NULL,
            clip_id      INTEGER REFERENCES clips (id) ON DELETE SET NULL,
            content_hash TEXT    NOT NULL,
            lost_chars   INTEGER NOT NULL DEFAULT 0,
            peak_length  INTEGER NOT NULL DEFAULT 0,
            title        TEXT,
            seen_utc     INTEGER NOT NULL,
            owns_clip    INTEGER,
            PRIMARY KEY (scope, doc_key)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_tracked_documents_clip ON tracked_documents (clip_id);
        """;

    private static readonly string PromptTables =
        $"""
        CREATE TABLE IF NOT EXISTS prompts (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            agent       INTEGER NOT NULL,
            prompt_key  TEXT    NOT NULL UNIQUE,
            source      INTEGER NOT NULL,
            session_id  TEXT,
            project     TEXT,
            sent_utc    INTEGER NOT NULL,
            text        TEXT    NOT NULL,
            search_text TEXT    NOT NULL,
            preview     TEXT    NOT NULL,
            text_hash   TEXT    NOT NULL,
            fingerprint TEXT    NOT NULL,
            image_count INTEGER NOT NULL DEFAULT 0,
            is_command  INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_prompts_text ON prompts (agent, text_hash, sent_utc DESC);
        CREATE INDEX IF NOT EXISTS ix_prompts_sent ON prompts (agent, sent_utc DESC);
        CREATE INDEX IF NOT EXISTS ix_prompts_session ON prompts (agent, session_id, text_hash, sent_utc);
        CREATE INDEX IF NOT EXISTS ix_prompts_fingerprint ON prompts (fingerprint);
        {TextIndex("prompts")}
        CREATE TABLE IF NOT EXISTS prompt_files (
            agent              INTEGER NOT NULL,
            file_key           TEXT    NOT NULL,
            kind               INTEGER NOT NULL,
            path               TEXT    NOT NULL,
            read_offset        INTEGER NOT NULL,
            file_length        INTEGER NOT NULL,
            last_write_utc     INTEGER NOT NULL,
            file_id            TEXT,
            head_hash          TEXT    NOT NULL,
            anchor_hash        TEXT    NOT NULL,
            high_water_utc     INTEGER,
            rewrites           INTEGER NOT NULL DEFAULT 0,
            thread_id          TEXT,
            thread_cwd         TEXT,
            thread_started_utc INTEGER,
            thread_excluded    TEXT,
            updated_utc        INTEGER NOT NULL,
            PRIMARY KEY (agent, file_key)
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS prompt_tombstones (
            agent       INTEGER NOT NULL,
            text_hash   TEXT    NOT NULL,
            deleted_utc INTEGER NOT NULL,
            PRIMARY KEY (agent, text_hash)
        ) WITHOUT ROWID;
        """;

    /// <summary>A full-text index of every three letters in a row: it finds any part of a word, in any language and case.</summary>
    private static string TextIndex(string table) =>
        $"""
        CREATE VIRTUAL TABLE IF NOT EXISTS {table}_fts USING fts5 (
            search_text,
            content = '{table}',
            content_rowid = 'id',
            tokenize = 'trigram'
        );
        CREATE INDEX IF NOT EXISTS ix_{table}_han ON {table} (id) WHERE {HasHan};
        CREATE TRIGGER IF NOT EXISTS {table}_fts_ai AFTER INSERT ON {table} BEGIN
            INSERT INTO {table}_fts (rowid, search_text) VALUES (new.id, new.search_text);
        END;
        CREATE TRIGGER IF NOT EXISTS {table}_fts_ad AFTER DELETE ON {table} BEGIN
            INSERT INTO {table}_fts ({table}_fts, rowid, search_text) VALUES ('delete', old.id, old.search_text);
        END;
        CREATE TRIGGER IF NOT EXISTS {table}_fts_au AFTER UPDATE OF search_text ON {table} BEGIN
            INSERT INTO {table}_fts ({table}_fts, rowid, search_text) VALUES ('delete', old.id, old.search_text);
            INSERT INTO {table}_fts (rowid, search_text) VALUES (new.id, new.search_text);
        END;
        """;
}
