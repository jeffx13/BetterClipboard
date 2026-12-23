using System.Runtime.ExceptionServices;
using BetterClipboard.Core.Integrations;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.NotepadPlusPlus;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Search;
using BetterClipboard.Core.Shells;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Storage;

public sealed partial class ClipStore
{
    /// <summary>Whether a text may have Chinese words; written the same way in the index, so that SQLite uses it.</summary>
    private const string HasHan = "search_text GLOB '*[\u2E80-\uFAFF]*'";

    private SearchMemo clipMemo = new(string.Empty);
    private SearchMemo promptMemo = new(string.Empty);

    /// <summary>One page of entries. A search looks in the text and in the title.</summary>
    /// <exception cref="SearchPatternException">The typed pattern is not valid.</exception>
    /// <exception cref="SearchTooSlowException">The typed pattern takes too long.</exception>
    public IReadOnlyList<ClipEntry> Query(ClipQuery query, CancellationToken cancellationToken = default)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var conditions = Scope(query, command);
        var search = Search(query, command, conditions, cancellationToken);
        string order = query.LargestFirst ? "c.size_bytes DESC, c.last_used_utc DESC"
            : search is { IsRanked: true } ? $"{TextSearch.Rank("c.id", "c.is_pinned", "c.last_used_utc")} DESC, c.last_used_utc DESC"
            : query.PinnedFirst ? "c.is_pinned DESC, c.last_used_utc DESC"
            : "c.last_used_utc DESC";
        command.CommandText =
            $"SELECT {EntryColumns} FROM clips c{Where(conditions)} ORDER BY {order}, c.id DESC LIMIT $limit OFFSET $offset;";
        return TextSearch.Run(search, () => command.Read(row => ReadEntry(row, search is { IsRanked: true } ? search.QualityOf(row.GetInt64(0)) : null)));
    }

    /// <summary>How many entries a query finds, whatever its page.</summary>
    /// <exception cref="SearchPatternException">The typed pattern is not valid.</exception>
    /// <exception cref="SearchTooSlowException">The typed pattern takes too long.</exception>
    public int Count(ClipQuery query, CancellationToken cancellationToken = default)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var conditions = Scope(query, command);
        var search = Search(query, command, conditions, cancellationToken);
        command.CommandText = $"SELECT count(*) FROM clips c{Where(conditions)};";
        return TextSearch.Run(search, () => command.Read(row => row.GetInt32(0))[0]);
    }

    private TextSearch? Search(ClipQuery query, SqliteCommand command, List<string> conditions, CancellationToken cancellationToken)
    {
        // The text read in a picture comes later than the picture, whose hash stays the same.
        const string stamp = "c.content_hash || iif(c.kind = 4, length(c.search_text), '')";
        var search = TextSearch.Start(command.Connection!, query.SearchText, query.SearchOptions, query.SearchAlternates, ref clipMemo, query.PinnedFirst, cancellationToken);
        search?.AddTo(command, conditions, "clips", "c.id", stamp, "c.search_text", "c.title");
        return search;
    }

    /// <summary>Which of <paramref name="filters"/> have an entry.</summary>
    public IReadOnlySet<ClipFilter> FindFilled(params IReadOnlyList<ClipFilter> filters)
    {
        using var connection = Open();
        return filters.Where(filter => connection.Exists($"SELECT 1 FROM clips c WHERE {Condition(filter) ?? "1"}")).ToHashSet();
    }

    /// <summary>The titles and searchable texts of what a query without a search finds, last used first.</summary>
    public IReadOnlyList<(long Id, string? Title, string Text)> GetSearchTexts(ClipQuery query)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var conditions = Scope(query, command);
        conditions.Add("(c.search_text <> '' OR c.title IS NOT NULL)");
        command.CommandText = $"SELECT c.id, c.title, c.search_text FROM clips c{Where(conditions)} ORDER BY c.last_used_utc DESC, c.id DESC LIMIT $limit OFFSET $offset;";
        return command.Read(row => (row.GetInt64(0), row.IsDBNull(1) ? null : row.GetString(1), row.GetString(2)));
    }

    private static List<string> Scope(ClipQuery query, SqliteCommand command)
    {
        var conditions = new List<string>();
        if (Condition(query.Filter) is { } filter)
        {
            conditions.Add(filter);
        }

        if (query.UsedSince is { } since)
        {
            conditions.Add("c.last_used_utc >= $since");
            command.Add(("$since", since));
        }

        if (query.GroupId is { } group)
        {
            conditions.Add("EXISTS (SELECT 1 FROM clip_groups cg WHERE cg.clip_id = c.id AND cg.group_id = $group)");
            command.Add(("$group", group));
        }

        if (query.Except is { } cleared)
        {
            conditions.Add($"NOT {IsAmong(command.Connection!, cleared)}");
        }

        command.Add(("$limit", Math.Max(1, query.Limit)), ("$offset", Math.Max(0, query.Offset)));
        return conditions;
    }

    private static string Where(List<string> conditions) => conditions.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", conditions);

    /// <summary>What a tab shows. An app's tab has what the app's integration recorded and what was copied in the app.</summary>
    private static string? Condition(ClipFilter filter) => filter switch
    {
        ClipFilter.Pinned => "c.is_pinned = 1",
        ClipFilter.Text => Kinds(ClipKind.Text, ClipKind.RichText, ClipKind.Color),
        ClipFilter.Images => Kinds(ClipKind.Image),
        ClipFilter.Links => Kinds(ClipKind.Link),
        ClipFilter.Files => $"({Kinds(ClipKind.Files)} OR c.path_count > 0)",
        ClipFilter.Run => "c.run_last_utc IS NOT NULL",
        ClipFilter.ShareX => From([ClipOrigin.ShareX], "ShareX.exe", "ShareX"),
        ClipFilter.Everything => From([ClipOrigin.Everything], "Everything.exe", "Everything"),
        ClipFilter.PowerShell => From([ClipOrigin.PowerShell], null, ShellSources.PowerShellName),
        ClipFilter.Cmd => From([ClipOrigin.Cmd], null, ShellSources.CmdName),
        ClipFilter.ClaudeCode => From([ClipOrigin.ClaudeCode], null, PromptAgents.ClaudeCodeName),
        ClipFilter.Codex => From([ClipOrigin.Codex], null, PromptAgents.CodexName),
        ClipFilter.Snipping => From([ClipOrigin.WindowsScreenshot], WindowsScreenshots.SnippingToolExecutableName, WindowsScreenshots.SnippingToolName, WindowsScreenshots.WinPrtScnName),
        ClipFilter.NotepadPlusPlus => From([ClipOrigin.NotepadPlusPlusTab, ClipOrigin.NotepadPlusPlusFile], NotepadPlusPlusSources.ExecutableName, NotepadPlusPlusSources.DisplayName),
        _ => null,
    };

    private static string Kinds(params ReadOnlySpan<ClipKind> kinds) => $"c.kind IN ({string.Join(", ", kinds.ToArray().Select(kind => (int)kind))})";

    private static string From(ClipOrigin[] origins, string? executable, params ReadOnlySpan<string> names) =>
        $"(c.origin IN ({string.Join(", ", origins.Select(origin => (int)origin))})"
        + (executable is null ? string.Empty : $" OR c.source_app_path LIKE '%\\{executable}'")
        + $" OR coalesce(c.source_app_name, '') IN ({string.Join(", ", names.ToArray().Select(name => $"'{name}'"))}))";

    /// <summary>The typed search as conditions of one statement: the index narrows the rows, the matcher grades what is left.</summary>
    private sealed class TextSearch
    {
        private readonly SearchMatcher matcher;
        private readonly string? indexed;
        private readonly SearchMemo memo;
        private Exception? failure;

        private TextSearch(SqliteConnection connection, SearchMatcher matcher, string? indexed, SearchMemo memo, bool pinnedFirst, CancellationToken cancel)
        {
            (this.matcher, this.indexed, this.memo) = (matcher, indexed, memo);
            var ranking = new SearchRanking(pinnedFirst);
            connection.CreateFunction("bc_known", (long id, string stamp, string title) => Guard(() =>
            {
                cancel.ThrowIfCancellationRequested();
                return memo.Known(id, SearchMemo.StampOf(stamp, title));
            }));
            connection.CreateFunction("bc_quality", (long id, string stamp, string title, string text) => Guard(() =>
                memo.Keep(id, SearchMemo.StampOf(stamp, title), matcher.Quality(title, text, cancel))));
            connection.CreateFunction("bc_rank", (long id, long pinned, long time) =>
                ranking.Key(memo.QualityOf(id) ?? 0, pinned != 0, DateTimeOffset.FromUnixTimeMilliseconds(time)));
        }

        public bool IsRanked => matcher.IsRanked;

        /// <param name="memo">What the last search found out about each row: the next pages of a search do not read the texts again.</param>
        public static TextSearch? Start(
            SqliteConnection connection, string? text, SearchOptions options, IReadOnlyList<string>? alternates, ref SearchMemo memo, bool pinnedFirst, CancellationToken cancel)
        {
            if (SearchMatcher.Create(text, options, alternates) is not { } matcher)
            {
                return null;
            }

            string key = $"{(int)options}\u0001{text}\u0001{string.Join('\u0001', alternates ?? [])}";
            var known = Volatile.Read(ref memo);
            if (known.Search != key)
            {
                Volatile.Write(ref memo, known = new SearchMemo(key));
            }

            return new TextSearch(connection, matcher, SearchIndex.ExpressionFor(text!, options), known, pinnedFirst, cancel);
        }

        /// <summary>Runs the statement, and throws what a function of ours threw: SQLite would hand on only its message.</summary>
        public static T Run<T>(TextSearch? search, Func<T> read)
        {
            try
            {
                return read();
            }
            catch (SqliteException) when (search?.failure is not null)
            {
                ExceptionDispatchInfo.Throw(search.failure);
                throw;
            }
        }

        public static string Rank(string id, string pinned, string time) => $"bc_rank({id}, {pinned}, {time})";

        public double? QualityOf(long id) => memo.QualityOf(id);

        /// <param name="stamp">What changes when the row's text does.</param>
        public void AddTo(SqliteCommand command, List<string> conditions, string table, string id, string stamp, string text, string? title)
        {
            // Only the rows that may match are read and compared.
            string? candidates = indexed is not null ? $"SELECT rowid FROM {table}_fts WHERE {table}_fts MATCH $indexed" + (matcher.HasPinyinTerms ? $" UNION ALL SELECT id FROM {table} WHERE {HasHan}" : string.Empty)
                : matcher.HasChineseTerms ? $"SELECT id FROM {table} WHERE {HasHan}"
                : null;
            if (candidates is not null)
            {
                conditions.Add($"{id} IN ({candidates}{(title is null ? string.Empty : $" UNION ALL SELECT id FROM {table} WHERE title IS NOT NULL")})");
                command.Add(("$indexed", indexed));
            }

            string row = $"{id}, coalesce({stamp}, ''), coalesce({title ?? "''"}, '')";
            conditions.Add($"coalesce(bc_known({row}), bc_quality({row}, {text})) > 0");
        }

        private T Guard<T>(Func<T> work)
        {
            try
            {
                return work();
            }
            catch (Exception ex)
            {
                failure = ex;
                throw;
            }
        }
    }
}
