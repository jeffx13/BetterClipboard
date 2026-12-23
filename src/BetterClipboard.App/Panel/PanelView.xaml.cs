using BetterClipboard.App.Interop;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Integrations;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace BetterClipboard.App.Panel;

/// <summary>What the panel shows: the search box, the tabs and the list.</summary>
public sealed partial class PanelView : UserControl
{
    internal const string PinGlyph = "\uE718";
    internal const string PinnedGlyph = "\uE842";
    internal const string TidyGlyph = "\uEA99";
    internal const string TextGlyph = "\uE8D2";
    private const string PauseSign = "\uE769";

    /// <summary>How long a message stays, and how long a delete can be undone.</summary>
    private static readonly TimeSpan NoteTime = TimeSpan.FromSeconds(8);

    /// <summary>Longer than Ctrl is down for a Ctrl+C, so that the numbers do not flash up then.</summary>
    private static readonly TimeSpan KeysAppear = TimeSpan.FromMilliseconds(200);

    private static readonly string[] TabNames =
        ["All", "Pinned", "Text", "Images", "Links", "Files", "ShareX", "Snipping", "NotepadPlusPlus", "Run", "PowerShell", "Cmd", "ClaudeCode", "Codex", "Everything"];

    private readonly AppController app;
    private readonly PanelWindow window;
    private readonly PointerSelectionGate pointerGate = new();
    private readonly DispatcherQueueTimer messageTimer;
    private readonly DispatcherQueueTimer undoTimer;
    private readonly DispatcherQueueTimer caretTimer;
    private readonly DispatcherQueueTimer keysTimer;
    private readonly DispatcherQueueTimer clock;
    private readonly global::Windows.UI.ViewManagement.UISettings windowsSettings = new();
    private IReadOnlyList<ClipGroup> groups = [];
    private PanelShortcutMap shortcuts;
    private ClipFilter tab;
    private long? group;
    private bool wholeSearchSelected;
    private HotkeyModifiers held;
    private bool showsKeys;
    private int openPopups;
    private Action? emptyAction;
    private int filesToRecycle;
    private ScrollViewer? scroller;
    private (List<PanelItem> InView, double Top, PanelItem? Selected) before = ([], 0, null);

    internal PanelView(AppController app, PanelWindow window)
    {
        this.app = app;
        this.window = window;
        List = new PanelList(app);
        shortcuts = PanelShortcuts.Build(app.Settings.Current.PanelShortcuts);
        InitializeComponent();
        ItemsList.ItemsSource = List.Items;
        messageTimer = DispatcherQueue.CreateTimer();
        messageTimer.Interval = NoteTime;
        messageTimer.IsRepeating = false;
        messageTimer.Tick += (_, _) => UiCallbacks.Run(EndMessage);
        undoTimer = DispatcherQueue.CreateTimer();
        undoTimer.Interval = NoteTime;
        undoTimer.IsRepeating = false;
        undoTimer.Tick += (_, _) => UiCallbacks.Run(() => _ = CommitDeletesAsync());
        caretTimer = DispatcherQueue.CreateTimer();
        caretTimer.Tick += (_, _) => UiCallbacks.Run(() => Caret.Opacity = 1 - Caret.Opacity);
        keysTimer = DispatcherQueue.CreateTimer();
        keysTimer.Interval = KeysAppear;
        keysTimer.IsRepeating = false;
        keysTimer.Tick += (_, _) => UiCallbacks.Run(() => ShowItemKeys(true));
        clock = DispatcherQueue.CreateTimer();
        clock.Interval = TimeSpan.FromSeconds(30);
        clock.Tick += (_, _) => UiCallbacks.Run(List.Refresh);
        ItemsList.SizeChanged += (_, e) =>
        {
            // Wide pictures are as wide as the list.
            if (e.NewSize.Width != e.PreviousSize.Width)
            {
                List.Refresh();
            }
        };
        List.Changing += OnListChanging;
        List.Loaded += OnListLoaded;
        List.SelectionChanged += OnSelectionChanged;
        Loaded += OnLoaded;
        InitializeDragging();
        this.KeepKeyboard();
        app.HistoryChanged += OnHistoryChanged;
        app.GroupsChanged += OnGroupsChanged;
        app.ListChanged += OnOutsideListChanged;
        app.DraftsChanged += OnDraftsChanged;
        ApplySettings();
        _ = LoadGroupsAsync();
    }

    internal PanelList List { get; }

    internal int LinesPerItem => app.Settings.Current.LinesPerCard;

    internal FontFamily CodeFont => app.CodeFont;

    internal bool PeeksAtPictures => app.Settings.Current.PeekPicturesOnHover;

    internal bool SearchesPictureText => app.Settings.Current.SearchPictureText;

    internal Brush HighlightBrush { get; private set; } = new SolidColorBrush();

    internal bool SearchIsEmpty => SearchBox.Text.Length == 0;

    internal bool HasOpenPopup => openPopups > 0;

    private AppSettings Current => app.Settings.Current;

    internal ClipGroup? FindGroup(long id) => groups.FirstOrDefault(known => known.Id == id);

    internal bool HasUnsavedEdit(PanelItem item) => app.DraftOf(item.DraftKey) is not null;

    internal Task<byte[]?> GetThumbnailAsync(long id) => app.History.GetThumbnailAsync(id);

    /// <summary>The way the panel looks when it opens: the tab to start in, no search, the first item selected.</summary>
    internal async Task ResetAsync()
    {
        clock.Stop();
        var start = Current.AlwaysOpenInAll ? ClipFilter.All : AppSettings.ParseTab(Current.LastTab);
        SearchBox.Text = string.Empty;
        wholeSearchSelected = false;
        group = null;
        tab = IsListed(start) ? start : ClipFilter.All;
        BuildTabs();
        EndMessage();
        ShowTyped();
        if (List.IsCurrent && List.Query == CurrentQuery() && List.Items.Count <= 2 * ListPages.PageSize)
        {
            List.SelectFirst();
            ScrollToSelected(atTop: true);
        }
        else
        {
            await List.ShowAsync(CurrentQuery(), toFirst: true);
        }
    }

    /// <summary>Just before the panel comes on screen.</summary>
    internal void PrepareToOpen()
    {
        app.ApplyTheme(this);
        if (Application.Current.Resources["SystemAccentColor"] is Color accent)
        {
            HighlightBrush = new SolidColorBrush(Color.FromArgb(0x59, accent.R, accent.G, accent.B));
        }

        List.Refresh();
        IgnorePointerUntilItMoves();
        ShowTyped();
        UpdateNote();
    }

    internal void AfterOpening()
    {
        if (!List.IsCurrent)
        {
            _ = List.ShowAsync(CurrentQuery(), toFirst: true);
        }

        // "2 min ago" goes on while a pinned panel stays open.
        clock.Start();
        FocusSearch();
        app.ReadAhead(List.Selected is { Outside: null } item ? item.Entry : null);
        _ = CatchUpAsync();
    }

    internal void ApplySettings()
    {
        shortcuts = PanelShortcuts.Build(Current.PanelShortcuts);
        app.ApplyTheme(this);
        bool pinned = Current.KeepPanelOpen;
        KeepOpenGlyph.Glyph = pinned ? PinnedGlyph : PinGlyph;
        KeepOpenGlyph.Style = GlyphStyle(pinned);
        Label(KeepOpenButton, pinned ? UiText.Translate("Close the panel after pasting again") : UiText.Translate("Keep the panel open after pasting"), PanelShortcuts.KeepOpen);
        Label(SettingsButton, UiText.Translate("Settings"), PanelShortcuts.OpenSettings);
        Label(ClearButton, UiText.Translate("Clear history"), PanelShortcuts.ClearHistory);
        bool paused = Current.IsCapturePaused;
        PauseGlyph.Glyph = paused ? "\uF5B0" : PauseSign;
        PauseGlyph.Style = GlyphStyle(paused);
        Label(PauseButton, paused ? UiText.Translate("Resume recording") : UiText.Translate("Pause recording"), PanelShortcuts.PauseRecording);
        Label(MoreButton, UiText.Translate("More"), PanelShortcuts.More);
        SearchOptionsGlyph.Style = GlyphStyle((Options & ~SearchOptions.Pinyin) != SearchOptions.None);
        Label(PasteSeveralButton, UiText.Translate("Paste"), PanelShortcuts.Paste);
        Label(TidySeveralButton, UiText.Translate("Tidy and paste"), PanelShortcuts.Tidy);
        Label(SeveralMenuButton, UiText.Translate("More actions"), PanelShortcuts.Menu);
        BuildTabs();
        UpdateNote();
        if (List.Query != CurrentQuery())
        {
            _ = List.ShowAsync(CurrentQuery());
        }
        else
        {
            List.Refresh();
        }

    }

    /// <summary>Names a button that shows only an icon, for its tip and for screen readers.</summary>
    internal void Label(Button button, string name, string action)
    {
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, WithKeys(name, action));
    }

    private static Style GlyphStyle(bool on) => (Style)Application.Current.Resources[on ? "AccentGlyphStyle" : "PlainGlyphStyle"];

    internal void Release()
    {
        messageTimer.Stop();
        undoTimer.Stop();
        caretTimer.Stop();
        clock.Stop();
        app.HistoryChanged -= OnHistoryChanged;
        app.GroupsChanged -= OnGroupsChanged;
        app.ListChanged -= OnOutsideListChanged;
        app.DraftsChanged -= OnDraftsChanged;
        ItemsList.ItemsSource = null;
    }

    /// <summary>A short message at the bottom.</summary>
    internal void Notify(string text)
    {
        MessageText.Text = text;
        Message.Visibility = Visibility.Visible;
        Announce(text);
        messageTimer.Stop();
        messageTimer.Start();
    }

    internal void Announce(string text) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(SearchBox)?.RaiseNotificationEvent(
            AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, text, "BetterClipboard.Panel");

    /// <summary>How large a picture is drawn: within these bounds, never larger than it is.</summary>
    internal global::Windows.Foundation.Size FitPicture(ClipEntry entry, double width, double height)
    {
        double scale = XamlRoot?.RasterizationScale ?? 1;
        double wide = Math.Max(1, (entry.ImageWidth ?? 160) / scale);
        double high = Math.Max(1, (entry.ImageHeight ?? 90) / scale);
        double fit = Math.Min(1, Math.Min(height / high, width / wide));
        return new(Math.Max(8, wide * fit), Math.Max(8, high * fit));
    }

    internal double WidthInItem(double sidePadding) => Math.Max(40, ItemsList.ActualWidth - ItemsList.Padding.Right - sidePadding);

    /// <summary>About how many characters fit into a line of an item: of Windows' text font, one takes 7 on average.</summary>
    internal int CharactersPerLine(double sidePadding) => (int)(WidthInItem(sidePadding) / 7);

    private SearchOptions Options =>
        (Current.SearchMatchCase ? SearchOptions.MatchCase : 0) | (Current.SearchWholeWord ? SearchOptions.WholeWord : 0)
        | (Current.SearchUseRegex && !Current.SearchFuzzy ? SearchOptions.Regex : 0) | (Current.SearchFuzzy ? SearchOptions.Fuzzy : 0)
        | (Current.SearchPinyin ? SearchOptions.Pinyin : 0);

    private PanelQuery CurrentQuery() => new(tab, group, SearchBox.Text, Options, Current.PinnedOnTop);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        scroller = ItemsList.Descendant<ScrollViewer>();
        if (scroller is not null)
        {
            scroller.ViewChanged += (_, _) =>
            {
                if (scroller.VerticalOffset >= scroller.ScrollableHeight - scroller.ViewportHeight)
                {
                    List.LoadMore();
                }
            };
        }

        // The panel has a clear button of its own, which also shows while another app keeps the keyboard.
        if (SearchBox.Descendant<Button>() is { Name: "DeleteButton" } builtIn)
        {
            builtIn.MaxWidth = 0;
        }

        // The rows may have come before there was a list to scroll.
        ItemsList.UpdateLayout();
        ScrollToSelected(atTop: true);
        FocusSearch();
    }

    private void OnListLoaded(bool anotherQuery)
    {
        IgnorePointerUntilItMoves();
        UpdateEmpty();
        UpdateNote();
        UpdatePlaceholder();
        if (anotherQuery)
        {
            // Rows that are not laid out yet cannot be scrolled to.
            ItemsList.UpdateLayout();
            ScrollToSelected(atTop: true);
        }
        else
        {
            StayInPlace();
        }
    }

    private void OnListChanging()
    {
        before = ([], 0, List.Selected);
        if (ItemsList.ItemsPanelRoot is ItemsStackPanel { FirstVisibleIndex: >= 0 } shown && shown.LastVisibleIndex < List.Items.Count)
        {
            before.InView.AddRange(List.Items.Skip(shown.FirstVisibleIndex).Take(shown.LastVisibleIndex - shown.FirstVisibleIndex + 1));
            before.Top = TopOf(before.InView[0]) ?? 0;
        }
    }

    /// <summary>What was in view keeps its place; where the first of it went away, the next one takes over its place.</summary>
    private void StayInPlace()
    {
        if (scroller is null || before.InView.FirstOrDefault(List.HasStayed) is not { } anchor)
        {
            return;
        }

        ItemsList.UpdateLayout();
        if (TopOf(anchor) is { } top && Math.Abs(top - before.Top) > 0.5)
        {
            scroller.ChangeView(null, scroller.VerticalOffset + top - before.Top, null, disableAnimation: true);
            ItemsList.UpdateLayout();
        }

        if (List.Selected != before.Selected)
        {
            ScrollToSelected(atTop: false);
        }
    }

    private double? TopOf(PanelItem item) =>
        ItemsList.ContainerFromItem(item) is UIElement card ? card.TransformToVisual(ItemsList).TransformPoint(default).Y : null;

    private void OnSelectionChanged()
    {
        ScrollToSelected(atTop: false);
        UpdateNote();
        if (window.IsOpen && List.Selected is { } item)
        {
            app.ReadAhead(item.Outside is null ? item.Entry : null);
            Announce(item.SpokenName);
        }
    }

    private void ScrollToSelected(bool atTop)
    {
        if (List.Selected is { } item && List.Items.Contains(item))
        {
            ItemsList.ScrollIntoView(item, atTop ? ScrollIntoViewAlignment.Leading : ScrollIntoViewAlignment.Default);
        }
    }

    private void OnHistoryChanged(object? sender, ClipChangedEventArgs change)
    {
        int deleted = List.PendingCount;
        List.NoteHistoryChange(change, atNewest: !window.HasKeys && !HasOpenPopup && !List.HasSeveralSelected && ShowsNewest);
        if (!List.CanUndo && deleted > 0)
        {
            EndUndo();
        }
        else if (List.PendingCount != deleted)
        {
            CountDeleted();
        }

        UpdatePlaceholder();
    }

    /// <summary>Whether the list shows the newest item, as it does when the panel opens. The pinned ones are above it.</summary>
    private bool ShowsNewest => ItemsList.ItemsPanelRoot is not ItemsStackPanel shown || shown.FirstVisibleIndex <= List.FirstIndex;

    private void OnOutsideListChanged(object? sender, ClipFilter changed)
    {
        BuildTabs();
        if (List.Query.IsOutside && (changed == tab || changed == ClipFilter.All))
        {
            _ = List.RefreshAsync();
        }
    }

    private void OnGroupsChanged(object? sender, EventArgs e) => _ = LoadGroupsAsync();

    private void OnDraftsChanged(object? sender, EventArgs e) => List.Refresh();

    private async Task LoadGroupsAsync()
    {
        groups = await app.History.GetGroupsAsync();
        if (group is { } shown && FindGroup(shown) is null)
        {
            ShowTab(ClipFilter.All);
        }

        BuildTabs();
        List.Refresh();
    }

    private async Task CatchUpAsync()
    {
        var shown = tab;
        await app.CatchUpAsync(shown);
        if (List.Query.IsOutside && tab == shown)
        {
            await List.RefreshAsync();
        }
    }

    // The tabs

    internal static string TabName(ClipFilter filter) => filter switch
    {
        ClipFilter.All => UiText.Translate("All"),
        ClipFilter.Pinned => UiText.Translate("Pinned"),
        ClipFilter.Text => UiText.Translate("Text"),
        ClipFilter.Images => UiText.Translate("Images"),
        ClipFilter.Links => UiText.Translate("Links"),
        ClipFilter.Files => UiText.Translate("Files"),
        ClipFilter.Snipping => UiText.Translate("Snipping"),
        ClipFilter.Run => UiText.Translate("Run"),
        ClipFilter.PowerShell => "PowerShell",
        ClipFilter.Cmd => "Cmd",
        ClipFilter.ClaudeCode => "Claude",
        ClipFilter.NotepadPlusPlus => "Notepad++",
        _ => filter.ToString(),
    };

    /// <summary>The tabs there are, in the user's order, hidden ones included.</summary>
    private List<ClipFilter> ExistingTabs() =>
        [.. TabArrangement.Arrange(TabNames, Current.TabOrder).Select(AppSettings.ParseTab).Where(app.HasTab)];

    private bool IsHidden(ClipFilter filter) => Current.HiddenTabs.Contains(filter.ToString());

    private bool IsListed(ClipFilter filter) => filter == ClipFilter.All || (app.HasTab(filter) && !IsHidden(filter));

    private void BuildTabs()
    {
        if (group is null && !app.HasTab(tab))
        {
            ShowTab(ClipFilter.All);
            return;
        }

        var wanted = ExistingTabs().Where(filter => !IsHidden(filter) || (group is null && filter == tab)).Select(filter => (Tag: (object)filter, Name: TabName(filter))).ToList();
        if (group is { } shown && FindGroup(shown) is { } open)
        {
            wanted.Add((open.Id, open.Name));
        }

        object current = group is { } id ? id : tab;
        if (!wanted.Select(tab => (tab.Tag, tab.Name)).SequenceEqual(Tabs.Children.Cast<ToggleButton>().Select(button => (button.Tag, (string)button.Content))))
        {
            Tabs.Children.Clear();
            foreach (var (tag, name) in wanted)
            {
                var button = new ToggleButton { Content = name, Tag = tag, Style = (Style)Resources["TabStyle"], MaxWidth = 160 };
                button.Click += Tab_Click;
                button.RightTapped += Tab_RightTapped;
                Tabs.Children.Add(button);
            }
        }

        foreach (var button in Tabs.Children.Cast<ToggleButton>())
        {
            button.IsChecked = button.Tag.Equals(current);
            Tabs.Current = button.IsChecked == true ? button : Tabs.Current;
        }

        Tabs.InvalidateMeasure();
    }

    private void Tab_Click(object sender, RoutedEventArgs e) => ShowTagged(((ToggleButton)sender).Tag);

    private void ShowTagged(object tag)
    {
        if (tag is long id)
        {
            ShowGroup(id);
        }
        else
        {
            ShowTab((ClipFilter)tag);
        }
    }

    private void ShowTab(ClipFilter filter)
    {
        tab = filter;
        group = null;
        window.RememberTab(filter);
        ShowView();
        _ = CatchUpAsync();
    }

    private void ShowGroup(long id)
    {
        group = id;
        tab = ClipFilter.All;
        ShowView();
    }

    private void ShowView()
    {
        BuildTabs();
        UpdatePlaceholder();
        _ = List.ShowAsync(CurrentQuery());
        FocusSearch();
    }

    private void CycleTab(bool forward, bool repeat)
    {
        var visible = Tabs.Children.Where(Tabs.Shows).Cast<ToggleButton>().ToList();
        int index = PanelNavigation.CycleTab(visible.FindIndex(button => button.IsChecked == true), visible.Count, forward, repeat);
        if (index >= 0)
        {
            ShowTagged(visible[index].Tag);
        }
    }

    // The search box

    internal void SetSearch(string text)
    {
        SearchBox.Text = text;
        SearchBox.Select(text.Length, 0);
    }

    internal void FocusSearch()
    {
        if (window.HasKeyboard && openPopups == 0)
        {
            SearchBox.Focus(FocusState.Programmatic);
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        wholeSearchSelected = false;
        steering = false;
        ClearSearchButton.Visibility = SearchIsEmpty ? Visibility.Collapsed : Visibility.Visible;
        window.NoteSearch(SearchIsEmpty);
        ShowTyped();
        if (List.Query != CurrentQuery())
        {
            _ = List.ShowAsync(CurrentQuery(), afterTyping: !SearchIsEmpty);
        }
    }

    private void UpdatePlaceholder() => _ = UpdatePlaceholderAsync();

    private async Task UpdatePlaceholderAsync()
    {
        if (group is { } shown && FindGroup(shown) is { } open)
        {
            SearchBox.PlaceholderText = UiText.Format($"Search in {open.Name}");
        }
        else if (tab != ClipFilter.All)
        {
            SearchBox.PlaceholderText = UiText.Format($"Search in {TabName(tab)}");
        }
        else
        {
            long count = (await app.History.GetStatsAsync()).Count;
            if (tab == ClipFilter.All && group is null)
            {
                SearchBox.PlaceholderText = count == 0 ? UiText.Translate("Search") : UiText.Plural(count, $"Search {count:N0} item", $"Search {count:N0} items");
            }
        }
    }

    /// <summary>Draws the typed text and a caret while another app keeps the keyboard; the text box would show no caret.</summary>
    internal void ShowTyped()
    {
        bool own = window.TakesKeys;
        TypedLayer.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        SearchBox.Opacity = own && !SearchIsEmpty ? 0 : 1;
        caretTimer.Stop();
        if (!own)
        {
            return;
        }

        TypedText.Text = SearchBox.Text;
        TypedBack.Visibility = wholeSearchSelected ? Visibility.Visible : Visibility.Collapsed;
        Caret.Visibility = wholeSearchSelected ? Visibility.Collapsed : Visibility.Visible;
        Caret.Opacity = 1;
        TypedText.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        bool fits = TypedText.DesiredSize.Width + Caret.Width <= Math.Max(TypedLayer.ActualWidth, 100);
        TypedLine.HorizontalAlignment = fits ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        TypedLine.FlowDirection = TypedText.Text.FirstOrDefault(char.IsLetter) is >= '\u0590' and <= '\u08FF' ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        uint blink = windowsSettings.CaretBlinkRate;
        if (blink is > 0 and < 10_000)
        {
            caretTimer.Interval = TimeSpan.FromMilliseconds(blink);
            caretTimer.Start();
        }
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        SetSearch(string.Empty);
        FocusSearch();
    }

    private void SearchOptionsButton_Click(object sender, RoutedEventArgs e) => ShowSearchOptions();

    private void ToggleSearch(Func<AppSettings, AppSettings> change)
    {
        app.Settings.Update(change);
        ApplySettings();
    }

    // The notes at the bottom and the text of an empty list

    private void UpdateNote()
    {
        bool several = List.HasSeveralSelected;
        SeveralNote.Visibility = several ? Visibility.Visible : Visibility.Collapsed;
        PausedNote.Visibility = Current.IsCapturePaused && !several ? Visibility.Visible : Visibility.Collapsed;
        if (several)
        {
            var items = List.Chosen;
            bool pinned = items.All(item => item.Entry.IsPinned);
            SeveralText.Text = UiText.Plural(items.Count, $"{items.Count:N0} item selected", $"{items.Count:N0} items selected");
            DeleteSeveralGlyph.Glyph = DeleteGlyph([.. items]);
            Label(DeleteSeveralButton, DeleteName([.. items]), PanelShortcuts.Delete);
            PinSeveralGlyph.Glyph = pinned ? PinnedGlyph : PinGlyph;
            PinSeveralGlyph.Style = GlyphStyle(pinned);
            Label(PinSeveralButton, pinned ? UiText.Translate("Unpin") : UiText.Translate("Pin"), PanelShortcuts.Pin);
        }
    }

    private void EndMessage()
    {
        messageTimer.Stop();
        Message.Visibility = Visibility.Collapsed;
    }

    /// <summary>Says what was deleted and can be brought back, also while the panel is away.</summary>
    private void OfferUndo()
    {
        CountDeleted();
        UndoNote.Visibility = Visibility.Visible;
        Announce(UndoText.Text);
        undoTimer.Stop();
        undoTimer.Start();
    }

    private void CountDeleted()
    {
        int count = List.PendingCount;
        string text = List.OnlyHides ? UiText.Plural(count, $"Hid {count:N0} item", $"Hid {count:N0} items") : UiText.Plural(count, $"Deleted {count:N0} item", $"Deleted {count:N0} items");
        UndoText.Text = filesToRecycle > 0 ? UiText.Format($"{text}, {ScreenshotFilesText.Go(filesToRecycle)}.") : text;
    }

    private void EndUndo()
    {
        undoTimer.Stop();
        filesToRecycle = 0;
        UndoNote.Visibility = Visibility.Collapsed;
    }

    private async Task CommitDeletesAsync()
    {
        EndUndo();
        if (!await List.CommitDeletesAsync())
        {
            TellNotDeleted();
        }
    }

    private void TellNotDeleted()
    {
        if (!List.CanUndo)
        {
            EndUndo();
        }

        app.Tell(UiText.Translate("The item could not be deleted. Try again."));
        _ = List.RefreshAsync();
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e) => UndoDeletes();

    private void ClearButton_Click(object sender, RoutedEventArgs e) => _ = ClearHistoryAsync();

    private void PauseButton_Click(object sender, RoutedEventArgs e) => app.TogglePause();

    private void PasteSeveralButton_Click(object sender, RoutedEventArgs e) => _ = PasteOnceAsync(index: null, HotkeyModifiers.None);

    private void TidySeveralButton_Click(object sender, RoutedEventArgs e) => TidyChosen(paste: true);

    private void DeleteSeveralButton_Click(object sender, RoutedEventArgs e) => DeleteChosen();

    private void PinSeveralButton_Click(object sender, RoutedEventArgs e) => PinChosen();

    private void SeveralMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (List.Selected is { } item)
        {
            ShowItemMenu(item, SeveralMenuButton, position: null);
        }
    }

    private void UpdateEmpty()
    {
        bool empty = List.Items.Count == 0 && !List.HasMore;
        Empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!empty)
        {
            return;
        }

        var (title, text, button, action) = DescribeEmpty();
        EmptyTitle.Text = title;
        EmptyText.Text = text;
        EmptyText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyButton.Content = button;
        EmptyButton.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        emptyAction = action;
    }

    private (string Title, string Text, string? Button, Action? Action) DescribeEmpty()
    {
        if (List.SearchProblem is { } problem)
        {
            return problem.IsPattern
                ? (problem.Title, problem.Text, UiText.Translate("Search for it as typed"), () => ToggleSearch(s => s with { SearchUseRegex = false }))
                : (problem.Title, problem.Text, null, null);
        }

        if (List.Query.IsSearching)
        {
            return tab == ClipFilter.All && group is null
                ? (UiText.Translate("No matches"), string.Empty, null, null)
                : (UiText.Translate("No matches here"), string.Empty, UiText.Translate("Search in All"), () => ShowTab(ClipFilter.All));
        }

        if (group is not null)
        {
            return (UiText.Translate("Nothing in this group yet"), UiText.Translate("Right-click an item and choose Groups to add it."), null, null);
        }

        return tab switch
        {
            ClipFilter.All => (UiText.Translate("Nothing here yet"), UiText.Translate("What you copy shows up here, also after a restart."), null, null),
            ClipFilter.Pinned => (UiText.Translate("Nothing pinned yet"), UiText.Translate("Pinned items stay for good. Every item has a pin at its right end."), null, null),
            ClipFilter.Everything when app.Everything is { CanStart: true, State: EverythingState.NotRunning } =>
                (UiText.Translate("Everything is not running"), string.Empty, UiText.Translate("Start Everything"), () => _ = app.StartEverythingAsync()),
            ClipFilter.Everything => (UiText.Translate("Nothing opened yet"), UiText.Translate("Files and folders you open from Everything show up here."), null, null),
            ClipFilter.Run => (UiText.Translate("No commands yet"), UiText.Translate("What you run with Win+R shows up here."), null, null),
            ClipFilter.PowerShell or ClipFilter.Cmd => (UiText.Translate("No commands yet"), UiText.Translate("Commands you type show up here."), null, null),
            ClipFilter.ClaudeCode or ClipFilter.Codex => (UiText.Translate("No prompts yet"), UiText.Translate("Prompts you send show up here."), null, null),
            ClipFilter.Snipping or ClipFilter.ShareX => (UiText.Translate("No screenshots yet"), string.Empty, null, null),
            _ => (UiText.Translate("Nothing here yet"), string.Empty, null, null),
        };
    }

    private void EmptyButton_Click(object sender, RoutedEventArgs e) => emptyAction?.Invoke();

    private void ItemsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer.ContentTemplateRoot is not PanelItemView view)
        {
            return;
        }

        if (args.InRecycleQueue)
        {
            view.Clear();
        }
        else if (args.Item is PanelItem item)
        {
            view.Show(this, item);
            AutomationProperties.SetName(args.ItemContainer, item.SpokenName);
        }
    }
}
