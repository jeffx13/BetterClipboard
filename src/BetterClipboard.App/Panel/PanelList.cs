using System.Collections.ObjectModel;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.App.Panel;

/// <summary>The panel's list: what it shows, which item is selected, and the deletes that can still be undone.</summary>
public sealed class PanelList(AppController app)
{
    /// <summary>Copies often come in bursts; their changes are shown together.</summary>
    private static readonly TimeSpan ChangesSettle = TimeSpan.FromMilliseconds(80);

    /// <summary>A pause this long after a key ends the word, so that not every letter is searched for.</summary>
    private static readonly TimeSpan TypingSettles = TimeSpan.FromMilliseconds(150);

    private readonly CardSelection marks = new();
    private readonly Dictionary<long, (PanelItem Item, ClipFilter Tab)> deleting = [];
    private ListPages? pages;
    private CancellationTokenSource? loading;
    private Task load = Task.CompletedTask;
    private bool waitingForTyping;
    private bool toNewest;
    private bool refreshing;
    private bool loadingMore;
    private int historyVersion;
    private (PanelQuery Query, int Version)? loaded;
    private long nextOutsideId = -1;

    /// <summary>The rows changed; true when they belong to another query, whose first item is selected now.</summary>
    public event Action<bool>? Loaded;

    public event Action? SelectionChanged;

    public ObservableCollection<PanelItem> Items { get; } = [];

    public PanelQuery Query { get; private set; } = new(ClipFilter.All, null, string.Empty, SearchOptions.None, PinnedFirst: true);

    public PanelItem? Selected { get; private set; }

    /// <summary>Finds what to highlight; null without a search.</summary>
    public SearchMatcher? Matcher { get; private set; }

    /// <summary>Why the search cannot run, in the user's language.</summary>
    public string? SearchProblem { get; private set; }

    /// <summary>Whether the rows are those of <see cref="Query"/> as the history is now.</summary>
    public bool IsCurrent => loaded is { } state && state.Query == Query && state.Version == historyVersion && !Query.IsOutside;

    public bool HasSeveralSelected => marks.IsMultiple;

    /// <summary>The items an action works on: all those selected together, or the selected one.</summary>
    public IReadOnlyList<PanelItem> Chosen => marks.IsMultiple ? [.. Items.Where(item => marks.Contains(item.Id))]
        : Selected is { } one ? [one]
        : [];

    public IReadOnlyList<PanelItem> Deleting => [.. deleting.Values.Select(gone => gone.Item)];

    /// <param name="toFirst">Selects the first item even if the query is the one shown already.</param>
    public Task ShowAsync(PanelQuery query, bool afterTyping = false, bool toFirst = false)
    {
        Query = query;
        loading?.Cancel();
        loading = new CancellationTokenSource();
        return load = LoadAsync(query, afterTyping, toFirst, loading.Token);
    }

    /// <summary>Waits until the rows belong to the query, without the pause after typing.</summary>
    public async Task SettleAsync()
    {
        for (int round = 0; round < 5 && loaded?.Query != Query; round++)
        {
            await (waitingForTyping || load.IsCompleted ? ShowAsync(Query) : load);
        }
    }

    public async Task LoadMoreAsync()
    {
        if (loadingMore || pages is not { HasMore: true } more || loading is not { } current || !load.IsCompleted)
        {
            return;
        }

        loadingMore = true;
        try
        {
            var rows = await more.NextAsync(current.Token);
            if (ReferenceEquals(more, pages) && !current.IsCancellationRequested)
            {
                var known = Items.Select(item => item.Id).ToHashSet();
                foreach (var item in ToItems(rows).Where(item => known.Add(item.Id)))
                {
                    Items.Add(item);
                }

                Decorate();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn($"Loading more items failed: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            loadingMore = false;
        }
    }

    /// <param name="toNewest">Nobody is choosing an item now, so the newest one is selected again.</param>
    public void NoteHistoryChange(ClipChangedEventArgs change, bool toNewest)
    {
        historyVersion++;
        this.toNewest = toNewest;
        if (change is { EntryId: { } id, Entry: { } now } && deleting.TryGetValue(id, out var gone)
            && (now.LastUsedUtc > gone.Item.Entry.LastUsedUtc || now.IsPinned != gone.Item.Entry.IsPinned))
        {
            // Copied or pinned again after all: it stays.
            deleting.Remove(id);
        }

        var item = Items.FirstOrDefault(known => known.Id == change.EntryId);
        if (change.Kind == ClipChangeKind.Removed && item is not null)
        {
            Remove([item]);
        }
        else if (change is { Kind: ClipChangeKind.Updated, Entry: { } entry } && item is not null
            && item.Entry.IsPinned == entry.IsPinned && item.Entry.Kind == entry.Kind && item.Entry.LastUsedUtc == entry.LastUsedUtc
            && (Query.Group is not { } group || entry.GroupIds.Contains(group)))
        {
            item.Update(new ListRow(entry, null, null));
        }

        _ = RefreshSoonAsync();
    }

    /// <summary>Loads the rows of the same query again and keeps the selection.</summary>
    public async Task RefreshAsync()
    {
        long? selected = Selected?.Id;
        int index = Selected is null ? -1 : Items.IndexOf(Selected);
        await ShowAsync(Query);
        if (index >= 0 && Items.Count > 0)
        {
            Select(Items.FirstOrDefault(item => item.Id == selected) ?? Items[Math.Min(index, Items.Count - 1)]);
        }
    }

    /// <summary>Selects the item an edit was saved in, which may be a new one.</summary>
    public async Task SelectSavedAsync(long id)
    {
        await ShowAsync(Query);
        Select(Items.FirstOrDefault(item => item.Id == id) ?? Selected);
    }

    public void Select(PanelItem? item)
    {
        marks.Reset(item?.Id);
        SetSelected(item);
    }

    public void SelectFirst()
    {
        int index = Query.IsSearching ? (Items.Count > 0 ? 0 : -1) : PanelNavigation.ArmedRow(Items, item => item.Entry.IsPinned, Query.PinnedFirst);
        Select(index < 0 ? null : Items[index]);
    }

    public void Move(int delta)
    {
        if (Items.Count > 0)
        {
            int from = Selected is null ? -1 : Items.IndexOf(Selected);
            Select(Items[Math.Clamp(from + delta, 0, Items.Count - 1)]);
        }
    }

    /// <summary>Selects from where the selection began to an item further on.</summary>
    public void Extend(int delta)
    {
        if (Items.Count > 0)
        {
            int from = Selected is null ? 0 : Items.IndexOf(Selected);
            ExtendTo(Items[Math.Clamp(from + delta, 0, Items.Count - 1)]);
        }
    }

    public void ExtendTo(PanelItem item)
    {
        marks.ExtendTo(Ids(), Selected?.Id, item.Id);
        SetSelected(item);
    }

    public void Toggle(PanelItem item)
    {
        long resting = marks.Toggle(Ids(), Selected?.Id, item.Id);
        SetSelected(Items.FirstOrDefault(known => known.Id == resting) ?? item);
    }

    /// <summary>Takes items off the list; they are deleted once <see cref="CommitDeletesAsync"/> runs, unless undone.</summary>
    public void Delete(IReadOnlyList<PanelItem> items)
    {
        foreach (var item in items)
        {
            deleting[item.Id] = (item, Query.Tab);
        }

        Remove(items);
    }

    public void UndoDeletes()
    {
        var back = deleting.Keys.ToHashSet();
        deleting.Clear();
        _ = RestoreAsync();

        async Task RestoreAsync()
        {
            await ShowAsync(Query);
            Select(Items.FirstOrDefault(item => back.Contains(item.Id)) ?? Selected);
        }
    }

    /// <returns>Whether that worked.</returns>
    public async Task<bool> CommitDeletesAsync()
    {
        if (deleting.Count == 0)
        {
            return true;
        }

        var items = deleting.Values.ToList();
        try
        {
            foreach (var (item, tab) in items)
            {
                await (item.Outside is { } outside ? outside.HideAsync(app.History) : app.HideTwinAsync(item.Entry, tab));
            }

            long[] ids = [.. items.Select(gone => gone.Item).Where(item => item.Outside is null && deleting.ContainsKey(item.Id)).Select(item => item.Id)];
            if (ids.Length > 0)
            {
                await app.History.DeleteAsync(ids);
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Deleting items failed.", ex);
            return false;
        }
        finally
        {
            foreach (var (item, _) in items)
            {
                deleting.Remove(item.Id);
            }
        }
    }

    /// <summary>Takes an item off the list without deleting it.</summary>
    public void Drop(PanelItem item) => Remove([item]);

    /// <summary>
    /// Every item of the query that may be deleted: all but the pinned and the grouped ones. They are read anew, as the rows
    /// shown may be behind the history. Null when the query changed meanwhile.
    /// </summary>
    public async Task<IReadOnlyList<PanelItem>?> AllDeletableAsync()
    {
        var query = Query;
        var every = new ListPages(app, query);
        var rows = new List<ListRow>();
        while (every.HasMore)
        {
            rows.AddRange(await every.NextAsync(CancellationToken.None));
        }

        return query == Query ? [.. ToItems(rows).Where(item => !item.Entry.IsPinned && !item.Entry.IsGrouped)] : null;
    }

    /// <summary>Redraws what depends on the clock or on settings.</summary>
    public void Refresh()
    {
        Decorate();
        foreach (var item in Items)
        {
            item.Refresh();
        }
    }

    private async Task LoadAsync(PanelQuery query, bool afterTyping, bool toFirst, CancellationToken cancel)
    {
        waitingForTyping = afterTyping;
        try
        {
            if (afterTyping)
            {
                await Task.Delay(TypingSettles, cancel);
                waitingForTyping = false;
            }

            bool same = loaded?.Query == query;
            int wanted = same ? Items.Count : 0;
            int version;
            ListPages next;
            var rows = new List<ListRow>();
            do
            {
                version = historyVersion;
                next = new ListPages(app, query);
                rows.Clear();
                do
                {
                    rows.AddRange(await next.NextAsync(cancel));
                    cancel.ThrowIfCancellationRequested();
                }
                while (next.HasMore && rows.Count < wanted);
            }
            while (version != historyVersion);

            Replace(next, query, version, rows, problem: null);
            bool fresh = toFirst || !same || Selected is null;
            if (fresh)
            {
                SelectFirst();
            }

            Loaded?.Invoke(fresh);
        }
        catch (OperationCanceledException)
        {
        }
        catch (SearchPatternException ex)
        {
            ShowProblem(query, UiText.Format($"{ex.Reason} Turn off .* (Alt+E) to search for these characters as they are."));
        }
        catch (SearchTooSlowException)
        {
            ShowProblem(query, UiText.Translate("This regular expression is too slow"));
        }
        catch (Exception ex)
        {
            AppLog.Error("Loading the list failed.", ex);
            ShowProblem(query, UiText.Translate("The list could not be read. Try again."));
        }
    }

    private void ShowProblem(PanelQuery query, string problem)
    {
        Replace(null, query, historyVersion, [], problem);
        Select(null);
        Loaded?.Invoke(true);
    }

    private void Replace(ListPages? next, PanelQuery query, int version, IReadOnlyList<ListRow> rows, string? problem)
    {
        pages = next;
        loaded = (query, version);
        SearchProblem = problem;
        Matcher = problem is null && query.IsSearching ? SearchMatcher.Create(query.Search, query.Options) : null;
        CollectionPatch.Apply(Items, ToItems(rows));
        if (Selected is { } gone && !Items.Contains(gone))
        {
            Selected = Items.FirstOrDefault(item => item.Id == gone.Id);
        }

        marks.Prune(Ids());
        Decorate();
        foreach (var item in Items)
        {
            item.Refresh();
        }
    }

    /// <summary>Items already on the list stay the same objects, so that their pictures need not be read again.</summary>
    private List<PanelItem> ToItems(IReadOnlyList<ListRow> rows)
    {
        var known = Items.ToDictionary(item => item.Outside?.DraftKey ?? $"{item.Id}");
        var items = new List<PanelItem>(rows.Count);
        foreach (var row in rows)
        {
            if (known.TryGetValue(row.Item?.DraftKey ?? $"{row.Entry!.Id}", out var item) && item.Kind == (row.Entry ?? row.Item!.Entry).Kind)
            {
                item.Update(row);
            }
            else
            {
                item = new PanelItem(row.Entry?.Id ?? nextOutsideId--, row);
            }

            if (!deleting.ContainsKey(item.Id) && !IsBeingHidden(item))
            {
                items.Add(item);
            }
        }

        return items;
    }

    private bool IsBeingHidden(PanelItem item) =>
        item.Outside is not null && deleting.Values.Any(gone => gone.Item.Outside is not null && gone.Item.DraftKey == item.DraftKey);

    private void Remove(IReadOnlyList<PanelItem> gone)
    {
        int first = gone.Min(Items.IndexOf);
        bool selectionGoes = Selected is { } selected && gone.Contains(selected);
        foreach (var item in gone)
        {
            Items.Remove(item);
        }

        marks.Prune(Ids());
        if (selectionGoes)
        {
            Select(Items.Count == 0 ? null : Items[Math.Clamp(first, 0, Items.Count - 1)]);
        }
        else
        {
            Decorate();
        }

        Loaded?.Invoke(false);
    }

    private async Task RefreshSoonAsync()
    {
        if (refreshing)
        {
            return;
        }

        refreshing = true;
        try
        {
            await Task.Delay(ChangesSettle);
        }
        finally
        {
            refreshing = false;
        }

        if (!waitingForTyping && loaded is { } state && state.Version != historyVersion)
        {
            await (toNewest ? ShowAsync(Query, toFirst: true) : RefreshAsync());
        }
    }

    private void SetSelected(PanelItem? item)
    {
        Selected = item;
        Decorate();
        SelectionChanged?.Invoke();
    }

    /// <summary>Day headings, selection and the lines between items depend on the neighbours, so they are set together.</summary>
    private void Decorate()
    {
        bool byTime = !Query.IsOutside && !(Query.IsSearching && (Query.Options & (SearchOptions.Fuzzy | SearchOptions.Pinyin)) != 0);
        var starts = byTime
            ? DayHeadings.FirstOfSections([.. Items.Select(item => (item.Entry.IsPinned, item.Entry.LastUsedUtc))], Query.PinnedFirst, DateTimeOffset.Now)
            : new DaySection?[Items.Count];
        for (int i = 0; i < Items.Count; i++)
        {
            bool last = i == Items.Count - 1;
            Items[i].Set(
                starts[i] is { } section ? DayHeadings.Text(section) : null,
                selected: Items[i] == Selected && !marks.IsMultiple,
                marked: marks.IsMultiple && marks.Contains(Items[i].Id),
                line: !last && starts[i + 1] is null && !Highlighted(i) && !Highlighted(i + 1));
        }

        bool Highlighted(int index) => marks.IsMultiple ? marks.Contains(Items[index].Id) : Items[index] == Selected;
    }

    private List<long> Ids() => [.. Items.Select(item => item.Id)];
}
