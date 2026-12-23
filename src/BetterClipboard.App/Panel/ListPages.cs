using BetterClipboard.Core.Everything;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Search;
using BetterClipboard.Core.Shells;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Input;

namespace BetterClipboard.App.Panel;

/// <summary>What the panel shows: a tab or a group, and the search in it.</summary>
public sealed record PanelQuery(ClipFilter Tab, long? Group, string Search, SearchOptions Options, bool PinnedFirst)
{
    /// <summary>The list of another app, which holds more than the history does.</summary>
    public bool IsOutside => Group is null && Tab is ClipFilter.Everything or ClipFilter.PowerShell or ClipFilter.Cmd or ClipFilter.ClaudeCode or ClipFilter.Codex;

    public bool IsSearching => !string.IsNullOrWhiteSpace(Search);
}

/// <param name="Entry">The entry of the history; null when only <paramref name="Item"/> is known.</param>
/// <param name="Time">When it was used last, if another app knows better than the history.</param>
internal readonly record struct ListRow(ClipEntry? Entry, OutsideItem? Item, DateTimeOffset? Time);

/// <summary>Reads what a query lists, a page at a time.</summary>
/// <param name="cleared">Left out, as if it were deleted already.</param>
internal sealed class ListPages(AppController app, PanelQuery query, ClearedEntries? cleared)
{
    public const int PageSize = 60;

    /// <summary>For a list that is read to its end.</summary>
    public const int LargePageSize = 1000;

    private readonly IReadOnlyList<string>? alternates = AlternatesOf(query);
    private readonly SearchMatcher? matcher = SearchMatcher.Create(query.Search, query.Options, AlternatesOf(query));
    private IReadOnlyList<ListRow>? rows;
    private MergedTabOrder<PromptSummary>? prompts;
    private int offset;

    public bool HasMore { get; private set; } = true;

    public async Task<IReadOnlyList<ListRow>> NextAsync(CancellationToken cancel, int size = PageSize)
    {
        if (query is { IsOutside: true, Tab: ClipFilter.ClaudeCode or ClipFilter.Codex })
        {
            return await NextPromptsAsync(cancel, size);
        }

        if (query.IsOutside)
        {
            rows ??= query.Tab == ClipFilter.Everything ? await OpenedFilesAsync(cancel) : await CommandsAsync(cancel);
            var page = rows.Skip(offset).Take(size).ToList();
            offset += page.Count;
            HasMore = offset < rows.Count;
            return page;
        }

        var entries = await app.History.QueryAsync(EntryQuery with { Offset = offset, Limit = size, PinnedFirst = query.PinnedFirst }, cancel);
        offset += entries.Count;
        HasMore = entries.Count == size;
        return [.. entries.Select(entry => new ListRow(entry, null, null))];
    }

    private SearchRanking? Ranking => matcher is { IsRanked: true } ? new SearchRanking(query.PinnedFirst) : null;

    /// <summary>The search as it reads on the PC's other keyboard layouts.</summary>
    private static IReadOnlyList<string>? AlternatesOf(PanelQuery query) =>
        query.Options.HasFlag(SearchOptions.Fuzzy) && query.IsSearching ? KeyboardLayouts.SearchAlternates(query.Search) : null;

    private ClipQuery EntryQuery => new()
    {
        SearchText = query.Search,
        SearchOptions = query.Options,
        SearchAlternates = alternates,
        Filter = query.Tab,
        PinnedFirst = false,
        GroupId = query.Group,
        Except = cleared,
    };

    /// <summary>Every kept entry of the tab: they are sorted in among the other app's items by time.</summary>
    private async Task<List<ClipEntry>> KeptAsync(ClipQuery entries, CancellationToken cancel)
    {
        var kept = new List<ClipEntry>();
        while (true)
        {
            var page = await app.History.QueryAsync(entries with { Offset = kept.Count, Limit = LargePageSize }, cancel);
            kept.AddRange(page);
            if (page.Count < LargePageSize)
            {
                return [.. kept.DistinctBy(entry => entry.Id)];
            }
        }
    }

    private async Task<IReadOnlyList<ListRow>> OpenedFilesAsync(CancellationToken cancel)
    {
        if (app.Everything is not { } everything)
        {
            return [];
        }

        // Everything searches with its own rules, so the search switches have no say in this tab.
        var keeping = KeptAsync(new ClipQuery { SearchText = query.Search, Filter = query.Tab, PinnedFirst = false, Except = cleared }, cancel);
        var picks = await everything.GetPicksAsync(query.Search, cancel);
        var hidden = EverythingTab.ParseHidden(await app.History.GetStateValueAsync(EverythingTab.HiddenStateName));
        var forgotten = await app.History.GetForgottenFingerprintsAsync();
        return [.. EverythingTab.Merge(await keeping, picks, hidden, forgotten, query.PinnedFirst)
            .Select(row => new ListRow(row.Entry, row.Item is { } pick ? OpenedFile.From(pick, everything.ExecutablePath) : null, row.Time))];
    }

    private async Task<IReadOnlyList<ListRow>> CommandsAsync(CancellationToken cancel)
    {
        var shell = query.Tab == ClipFilter.Cmd ? ShellKind.Cmd : ShellKind.PowerShell;
        var keeping = KeptAsync(EntryQuery, cancel);
        var typed = await app.GetCommandsAsync(shell, cancel);
        var newest = shell == ShellKind.PowerShell ? app.PowerShell?.LastNewestCommandUtc : null;
        var found = await Task.Run(() => Matching(typed, cancel), cancel);
        var hidden = ShellTab.ParseHidden(await app.History.GetStateValueAsync(ShellTab.HiddenStateName(shell)));
        var forgotten = await app.History.GetForgottenFingerprintsAsync();
        var qualities = found.ToDictionary(item => item.Command, item => item.Quality, (IEqualityComparer<ShellCommand>)ReferenceEqualityComparer.Instance);
        return [.. ShellTab.Merge(
                await keeping, [.. found.Select(item => item.Command)], hidden, forgotten, query.PinnedFirst, newest, Ranking, command => qualities[command])
            .Select(row => new ListRow(row.Entry, row.Item is { } command ? TypedCommand.From(command) : null, row.Time))];
    }

    private List<(ShellCommand Command, double Quality)> Matching(IReadOnlyList<ShellCommand> typed, CancellationToken cancel) =>
        [.. typed.Select(command => (Command: command, Quality: matcher?.Quality(command.ClipboardText, cancel) ?? 1)).Where(found => found.Quality > 0)];

    private async Task<IReadOnlyList<ListRow>> NextPromptsAsync(CancellationToken cancel, int size)
    {
        if (prompts is null)
        {
            prompts = new MergedTabOrder<PromptSummary>(
                await KeptAsync(EntryQuery, cancel), query.PinnedFirst, prompt => prompt.TextHash, prompt => prompt.LastSentUtc, Ranking, prompt => prompt.SearchQuality ?? 0);
        }

        var page = await app.History.QueryPromptsAsync(
            new PromptQuery
            {
                Agent = query.Tab == ClipFilter.Codex ? PromptAgent.Codex : PromptAgent.ClaudeCode,
                SearchText = query.Search,
                SearchOptions = query.Options,
                SearchAlternates = alternates,
                Offset = offset,
                Limit = size,
            },
            includeText: false,
            cancel);
        offset += page.Count;
        HasMore = page.Count == size;
        return [.. prompts.Next(page, last: !HasMore)
            .Select(row => new ListRow(row.Entry, row.Item is { } prompt ? SentPrompt.From(prompt) : null, row.Time))];
    }
}
