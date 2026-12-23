using System.Collections.ObjectModel;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Shells;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.App.Panel;

/// <summary>The panel's list: what it shows, which item is selected, and the deletes that can still be undone.</summary>
public sealed class PanelList(AppController app)
{
    /// <summary>Copies often come in bursts; their changes are shown together.</summary>
    private static readonly TimeSpan ChangesSettle = TimeSpan.FromMilliseconds(80);

    /// <summary>A pause this long after a key ends the word, so that not every letter is searched for.</summary>
    private static readonly TimeSpan TypingSettles = TimeSpan.FromMilliseconds(150);

    private static long lastBatch;

    private readonly CardSelection marks = new();
    private readonly Dictionary<long, (PanelItem Item, ClipFilter Tab)> deleting = [];

    /// <summary>What this list has to leave out itself: the history does not yet, or another app lists it.</summary>
    private readonly HashSet<string> leftOut = [];
    private long batch = ++lastBatch;
    private int cleared;
    private ListPages? pages;
    private CancellationTokenSource? loading;
    private Task load = Task.CompletedTask;
    private bool waitingForTyping;
    private bool toNewest;
    private bool refreshing;
    private Task loadingMore = Task.CompletedTask;
    private int historyVersion;
    private (PanelQuery Query, int Version)? loaded;
    private HashSet<PanelItem> stayed = [];
    private IReadOnlyList<string?> keys = [];
    private long nextOutsideId = -1;

    /// <summary>The rows are about to change.</summary>
    public event Action? Changing;

    /// <summary>The rows changed; true when they belong to another query, whose first item is selected now.</summary>
    public event Action<bool>? Loaded;

    public event Action? SelectionChanged;

    public ObservableCollection<PanelItem> Items { get; } = [];

    public PanelQuery Query { get; private set; } = new(ClipFilter.All, null, string.Empty, SearchOptions.None, PinnedFirst: true);

    public PanelItem? Selected { get; private set; }

    /// <summary>Finds what to highlight; null without a search.</summary>
    public SearchMatcher? Matcher { get; private set; }

    /// <summary>Why the search cannot run, in the user's language.</summary>
    public (string Title, string Text, bool IsPattern)? SearchProblem { get; private set; }

    /// <summary>Whether the rows are those of <see cref="Query"/> as the history is now.</summary>
    public bool IsCurrent => loaded is { } state && state.Query == Query && state.Version == historyVersion && !Query.IsOutside;

    public bool HasSeveralSelected => marks.IsMultiple;

    /// <summary>The items an action works on: all those selected together, or the selected one.</summary>
    public IReadOnlyList<PanelItem> Chosen => marks.IsMultiple ? [.. Items.Where(item => marks.Contains(item.Id))]
        : Selected is { } one ? [one]
        : [];

    /// <summary>Whether more items follow those loaded so far.</summary>
    public bool HasMore => pages is { HasMore: true };

    /// <summary>The place of the newest copy, below the pinned items; a search starts with its best match. -1 for an empty list.</summary>
    public int FirstIndex => Query.IsSearching ? (Items.Count > 0 ? 0 : -1) : PanelNavigation.ArmedRow(Items, item => item.Entry.IsPinned, Query.PinnedFirst);

    /// <summary>How many items are off the list and can still come back.</summary>
    public int PendingCount => cleared + deleting.Count;

    /// <summary>Whether what is off the list only stays away until another app shows it again.</summary>
    public bool OnlyHides => cleared == 0 && !deleting.Values.All(gone => gone.Item.Outside is null or SentPrompt);

    public bool CanUndo => PendingCount > 0;

    /// <summary>Whether the last change left this item in its place. Others are gone or new, or stand elsewhere because they were pinned or used.</summary>
    public bool HasStayed(PanelItem item) => stayed.Contains(item);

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

    public void LoadMore()
    {
        if (loadingMore.IsCompleted)
        {
            loadingMore = LoadMoreAsync(all: false);
        }
    }

    /// <summary>Selects the oldest item, for which the rest of the list is loaded.</summary>
    public async Task SelectLastAsync()
    {
        var query = Query;
        while (!loadingMore.IsCompleted)
        {
            await loadingMore;
        }

        await (loadingMore = LoadMoreAsync(all: true));
        if (query == Query)
        {
            Select(Items.LastOrDefault());
        }
    }

    private async Task LoadMoreAsync(bool all)
    {
        if (pages is not { HasMore: true } more || loading is not { } current || !load.IsCompleted)
        {
            return;
        }

        try
        {
            var rows = new List<ListRow>();
            do
            {
                rows.AddRange(await more.NextAsync(current.Token, all ? ListPages.LargePageSize : ListPages.PageSize));
            }
            while (all && more.HasMore && !current.IsCancellationRequested);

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
    }

    /// <param name="atNewest">Nobody is choosing an item now and the list stands at its newest one: a new copy is selected then.</param>
    public void NoteHistoryChange(ClipChangedEventArgs change, bool atNewest)
    {
        historyVersion++;
        if (change is { EntryId: { } id, Entry: { } now } && deleting.TryGetValue(id, out var gone) && gone.Item.Entry is var then
            && (now.UseCount > then.UseCount || now.IsPinned != then.IsPinned || now.EditedUtc != then.EditedUtc || now.Title != then.Title || now.GroupIds.Count > then.GroupIds.Count))
        {
            // The history keeps it after all.
            deleting.Remove(id);
            leftOut.ExceptWith(KeysOf(gone));
        }

        var item = Items.FirstOrDefault(known => known.Id == change.EntryId);
        toNewest |= atNewest && (change.Kind is ClipChangeKind.Added or ClipChangeKind.Reset || change.Entry?.LastUsedUtc > (item?.Entry.LastUsedUtc ?? DateTimeOffset.MinValue));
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

    /// <summary>Loads the rows of the same query again. The list stays where it is.</summary>
    public Task RefreshAsync() => ShowAsync(Query);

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
        int index = FirstIndex;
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

    /// <summary>Selects the next item below or above another one that fits. More of the list is loaded for it.</summary>
    /// <returns>That item; null when none follows.</returns>
    public async Task<PanelItem?> StepAsync(PanelItem from, int direction, Func<PanelItem, bool> fits)
    {
        int known;
        do
        {
            known = Items.Count;
            if (Following(from, direction).FirstOrDefault(fits) is { } next)
            {
                Select(next);
                return next;
            }

            if (direction > 0)
            {
                LoadMore();
                await loadingMore;
            }
        }
        while (Items.Count > known);
        return null;
    }

    public bool CanStep(PanelItem from, int direction, Func<PanelItem, bool> fits) =>
        Following(from, direction).Any(fits) || (direction > 0 && HasMore);

    /// <summary>Those below an item from the top, or above it from the bottom. Where the item is gone, the selected one has taken its place.</summary>
    private IEnumerable<PanelItem> Following(PanelItem from, int direction)
    {
        int at = Items.IndexOf(from);
        int below = at >= 0 ? at + 1 : Selected is { } selected ? Items.IndexOf(selected) : 0;
        return direction > 0 ? Items.Skip(below) : Items.Take(at >= 0 ? at : below).Reverse();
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
    /// <returns>Whether that worked.</returns>
    public async Task<bool> DeleteAsync(IReadOnlyList<PanelItem> items)
    {
        foreach (var item in items)
        {
            deleting[item.Id] = (item, Query.Tab);
            leftOut.UnionWith(KeysOf(deleting[item.Id]));
        }

        Remove(items);
        var entries = items.Where(item => item.Outside is null).ToList();
        if (entries.Count == 0)
        {
            return true;
        }

        try
        {
            await app.History.DeleteLaterAsync([.. entries.Select(item => item.Id)], batch);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Deleting items failed.", ex);
            foreach (var item in entries)
            {
                if (deleting.Remove(item.Id, out var kept))
                {
                    leftOut.ExceptWith(KeysOf(kept));
                }
            }

            return false;
        }
        finally
        {
            // From now on the history leaves them out.
            leftOut.ExceptWith(entries.Select(item => item.DraftKey));
            historyVersion++;
            _ = RefreshSoonAsync();
        }
    }

    /// <summary>Takes everything off the list, in every tab, but what is pinned or in a group. It is deleted together with what <see cref="DeleteAsync"/> took off.</summary>
    public async Task ClearAsync()
    {
        long current = batch;
        int count = await app.History.ClearLaterAsync(current);
        cleared += current == batch ? count : 0;
        await ShowAsync(Query, toFirst: true);
    }

    public void UndoDeletes()
    {
        bool all = cleared > 0;
        var (undone, items) = EndBatch();
        var back = items.Select(gone => gone.Item.Id).ToHashSet();
        _ = RestoreAsync();

        async Task RestoreAsync()
        {
            await BringBackAsync(undone, items);
            await ShowAsync(Query, toFirst: all);
            Select(Items.FirstOrDefault(item => back.Contains(item.Id)) ?? Selected);
        }
    }

    /// <returns>Whether that worked. What could not be deleted is on the list again.</returns>
    public async Task<bool> CommitDeletesAsync()
    {
        if (!CanUndo)
        {
            return true;
        }

        var (due, items) = EndBatch();
        try
        {
            foreach (var (item, tab) in items)
            {
                await (item.Outside is { } outside ? outside.HideAsync(app.History) : app.HideTwinAsync(item.Entry, tab));
            }

            await app.History.DeletePendingAsync(due);
            leftOut.ExceptWith(items.SelectMany(KeysOf));
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Deleting items failed.", ex);
            await BringBackAsync(due, items);
            return false;
        }
    }

    /// <summary>What is deleted from now on is deleted or brought back on its own.</summary>
    private (long Batch, List<(PanelItem Item, ClipFilter Tab)> Items) EndBatch()
    {
        var ended = (batch, deleting.Values.ToList());
        batch = ++lastBatch;
        deleting.Clear();
        cleared = 0;
        return ended;
    }

    private async Task BringBackAsync(long undone, List<(PanelItem Item, ClipFilter Tab)> items)
    {
        try
        {
            await app.History.BringBackAsync(undone);
        }
        catch (Exception ex)
        {
            AppLog.Error("Bringing back deleted items failed.", ex);
            app.Tell(UiText.Format($"The history could not be written: {ex.Message}"));
        }

        leftOut.ExceptWith(items.SelectMany(KeysOf));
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
            int wanted = same && !toFirst ? Items.Count : 0;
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
                    rows.AddRange(await next.NextAsync(cancel, Math.Clamp(wanted - rows.Count, ListPages.PageSize, ListPages.LargePageSize)));
                    cancel.ThrowIfCancellationRequested();
                }
                while (next.HasMore && rows.Count < wanted);
            }
            while (version != historyVersion);

            bool fresh = toFirst || !same || Selected is null;
            Replace(next, query, version, rows, problem: null);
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
            ShowProblem(query, UiText.Translate("This is not a regular expression"), ex.Reason, isPattern: true);
        }
        catch (SearchTooSlowException)
        {
            ShowProblem(query, UiText.Translate("This regular expression is too slow"), isPattern: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Loading the list failed.", ex);
            ShowProblem(query, UiText.Translate("The list could not be read. Try again."));
        }
    }

    private void ShowProblem(PanelQuery query, string title, string text = "", bool isPattern = false)
    {
        Replace(null, query, historyVersion, [], (title, text, isPattern));
        Select(null);
        Loaded?.Invoke(true);
    }

    private void Replace(ListPages? next, PanelQuery query, int version, IReadOnlyList<ListRow> rows, (string Title, string Text, bool IsPattern)? problem)
    {
        pages = next;
        loaded = (query, version);
        SearchProblem = problem;
        Matcher = problem is null && query.IsSearching ? SearchMatcher.Create(query.Search, query.Options) : null;
        Changing?.Invoke();
        var before = Items.Select(item => (Item: item, Order: Order(item))).ToList();
        CollectionPatch.Apply(Items, ToItems(rows));
        stayed = FindStayed(before);
        var selected = Selected;
        if (selected is not null && !Items.Contains(selected))
        {
            Selected = Items.FirstOrDefault(item => item.Id == selected.Id);
        }

        marks.Prune(Ids());
        if (selected is not null && !marks.IsMultiple && !stayed.Contains(selected))
        {
            int place = before.FindIndex(row => row.Item == selected);
            var neighbor = before.Skip(place + 1).Concat(before.Take(place).Reverse()).Select(row => row.Item).FirstOrDefault(stayed.Contains);
            Select(neighbor ?? Selected ?? Items.FirstOrDefault());
        }
        else if (Selected is null && marks.IsMultiple)
        {
            SetSelected(Chosen[^1]);
        }

        Decorate();
        foreach (var item in Items)
        {
            item.Refresh();
        }
    }

    private static (bool, DateTimeOffset) Order(PanelItem item) => (item.Entry.IsPinned, item.Entry.LastUsedUtc);

    /// <summary>An item moved when it was pinned or used and other items are above it now than before.</summary>
    private HashSet<PanelItem> FindStayed(List<(PanelItem Item, (bool, DateTimeOffset) Order)> before)
    {
        var current = Items.ToHashSet();
        var untouched = before.Where(row => current.Contains(row.Item) && Order(row.Item) == row.Order).Select(row => row.Item).ToHashSet();
        var then = CountAbove(before.Select(row => row.Item));
        return [.. CountAbove(Items).Where(now => then.TryGetValue(now.Key, out int above) && above == now.Value).Select(now => now.Key)];

        Dictionary<PanelItem, int> CountAbove(IEnumerable<PanelItem> items)
        {
            int count = 0;
            return items.ToDictionary(item => item, item => untouched.Contains(item) ? count++ : count);
        }
    }

    /// <summary>Items already on the list stay the same objects, so that their pictures need not be read again.</summary>
    private List<PanelItem> ToItems(IReadOnlyList<ListRow> rows)
    {
        var known = Items.ToDictionary(item => item.DraftKey);
        var items = new List<PanelItem>(rows.Count);
        foreach (var row in rows)
        {
            if (known.TryGetValue(row.Item?.DraftKey ?? EditDrafts.EntryKey(row.Entry!.Id), out var item) && item.Kind == (row.Entry ?? row.Item!.Entry).Kind)
            {
                item.Update(row);
            }
            else
            {
                item = new PanelItem(row.Entry?.Id ?? nextOutsideId--, row);
            }

            if (!leftOut.Contains(item.DraftKey))
            {
                items.Add(item);
            }
        }

        return items;
    }

    /// <summary>What a deleted item could come back as before it is gone: itself, or in the tab of another app the same item of that app's list.</summary>
    private static IEnumerable<string> KeysOf((PanelItem Item, ClipFilter Tab) gone)
    {
        string hash = gone.Item.Entry.ContentHash;
        string? twin = gone.Tab switch
        {
            ClipFilter.PowerShell => EditDrafts.CommandKey(ShellKind.PowerShell, hash),
            ClipFilter.Cmd => EditDrafts.CommandKey(ShellKind.Cmd, hash),
            ClipFilter.ClaudeCode => EditDrafts.PromptKey(PromptAgent.ClaudeCode, hash),
            ClipFilter.Codex => EditDrafts.PromptKey(PromptAgent.Codex, hash),
            ClipFilter.Everything => EditDrafts.PickKey(hash),
            _ => null,
        };
        return twin is null ? [gone.Item.DraftKey] : [gone.Item.DraftKey, twin];
    }

    private void Remove(IReadOnlyList<PanelItem> gone)
    {
        Changing?.Invoke();
        int first = gone.Min(Items.IndexOf);
        bool selectionGoes = Selected is { } selected && gone.Contains(selected);
        foreach (var item in gone)
        {
            Items.Remove(item);
        }

        stayed = [.. Items];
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
        if (Items.Count < ListPages.PageSize)
        {
            LoadMore();
        }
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

        bool toFirst = toNewest;
        toNewest = false;
        if (!waitingForTyping && loaded is { } state && state.Version != historyVersion)
        {
            await ShowAsync(Query, toFirst: toFirst);
        }
    }

    private void SetSelected(PanelItem? item)
    {
        Selected = item;
        Decorate();
        SelectionChanged?.Invoke();
    }

    /// <summary>Shows on the items the keys that paste them, from the first one on.</summary>
    internal void ShowKeys(IReadOnlyList<string?> shown)
    {
        keys = shown;
        Decorate();
    }

    /// <summary>Day headings, selection, keys and the lines between items depend on the neighbours, so they are set together.</summary>
    private void Decorate()
    {
        bool byTime = !Query.IsOutside && !(Query.IsSearching && (Query.Options & (SearchOptions.Fuzzy | SearchOptions.Pinyin)) != 0);
        var starts = byTime
            ? DayHeadings.FirstOfSections([.. Items.Select(item => (item.Entry.IsPinned, item.Entry.LastUsedUtc))], Query.PinnedFirst, DateTimeOffset.Now)
            : new DaySection?[Items.Count];
        int first = FirstIndex;
        for (int i = 0; i < Items.Count; i++)
        {
            bool last = i == Items.Count - 1;
            Items[i].Set(
                starts[i] is { } section ? DayHeadings.Text(section) : null,
                selected: Items[i] == Selected && !marks.IsMultiple,
                marked: marks.IsMultiple && marks.Contains(Items[i].Id),
                line: !last && starts[i + 1] is null && !Highlighted(i) && !Highlighted(i + 1),
                key: i >= first && i - first < keys.Count ? keys[i - first] : null);
        }

        bool Highlighted(int index) => marks.IsMultiple ? marks.Contains(Items[index].Id) : Items[index] == Selected;
    }

    private List<long> Ids() => [.. Items.Select(item => item.Id)];
}
