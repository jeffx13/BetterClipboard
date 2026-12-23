using BetterClipboard.App.Interop;
using BetterClipboard.App.Localization;
using BetterClipboard.App.Panel;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.TextView;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace BetterClipboard.App.Viewer;

/// <summary>Shows one item whole: its text exactly as it was copied, which can be edited, or its picture.</summary>
public sealed partial class ViewerView : UserControl
{
    private const double SizeStep = 0.1;
    private const double TextSize = 14;
    private const double CodeSize = 13;
    private const double CloseButtonWidth = 46;

    /// <summary>Colors and formatting are drawn up to this length; the control for them gets slow beyond it.</summary>
    private const int MaxColoredChars = 100_000;

    /// <summary>What an edit's first save waits for after the last key.</summary>
    private static readonly TimeSpan DraftSettles = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan MessageTime = TimeSpan.FromSeconds(2);

    private readonly AppController app;
    private readonly ViewerWindow window;
    private readonly DispatcherQueueTimer draftTimer;
    private readonly DispatcherQueueTimer messageTimer;
    private PanelShortcutMap shortcuts;
    private CancellationTokenSource loading = new();
    private PanelItem? item;
    private TextViewSource? source;
    private RichEditBox? rich;
    private TextViewRendering? richView;
    private IReadOnlyList<Uri> links = [];
    private string baseText = string.Empty;
    private string baseHash = string.Empty;
    private bool editing;
    private bool mustCopy;
    private bool gone;
    private bool saving;
    private bool fits = true;
    private Size natural;
    private Point? dragged;

    internal ViewerView(AppController app, ViewerWindow window)
    {
        this.app = app;
        this.window = window;
        shortcuts = PanelShortcuts.Build(app.Settings.Current.PanelShortcuts);
        InitializeComponent();
        draftTimer = DispatcherQueue.CreateTimer();
        draftTimer.Interval = DraftSettles;
        draftTimer.IsRepeating = false;
        draftTimer.Tick += (_, _) => UiCallbacks.Run(KeepDraft);
        messageTimer = DispatcherQueue.CreateTimer();
        messageTimer.Interval = MessageTime;
        messageTimer.IsRepeating = false;
        messageTimer.Tick += (_, _) => UiCallbacks.Run(UpdateFooter);
        Label(PreviousHitButton, UiText.Translate("Previous hit"), "Shift+Enter");
        Label(NextHitButton, UiText.Translate("Next hit"), "Enter");
        Label(CloseFindButton, UiText.Translate("Close"), "Esc");
        Box.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(Text_PointerWheelChanged), handledEventsToo: true);
        PictureScroller.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(Picture_PointerWheelChanged), handledEventsToo: true);
        PictureScroller.PointerPressed += Picture_PointerPressed;
        PictureScroller.PointerMoved += Picture_PointerMoved;
        PictureScroller.PointerReleased += (_, _) => dragged = null;
        PictureScroller.SizeChanged += (_, _) =>
        {
            if (fits)
            {
                FitPicture();
            }
        };
        ActualThemeChanged += (_, _) => DrawAgain();
        app.HistoryChanged += OnHistoryChanged;
        this.KeepKeyboard();
    }

    /// <summary>The part of the header that moves the window.</summary>
    internal UIElement TitleArea => DragArea;

    internal bool IsPicture => item?.Kind == ClipKind.Image;

    internal PanelItem? Item => item;

    private bool IsDirty => editing && !Box.IsReadOnly && !ClipEdits.SameText(Box.Text, baseText);

    private bool IsFiles => item?.Kind == ClipKind.Files;

    private string ShownText => baseText.Length > ClipEdits.MaxChars ? baseText[..ClipEdits.MaxChars] : baseText;

    /// <summary>Shows an item. What was shown before stays until its content is read, so that nothing flickers from one item to the next.</summary>
    /// <param name="searched">What the panel searched for; it is looked for in the text, too.</param>
    internal async Task LoadAsync(PanelItem shown, bool edit, PanelQuery searched)
    {
        await loading.CancelAsync();
        loading = new CancellationTokenSource();
        var cancel = loading.Token;
        item = shown;
        editing = gone = saving = mustCopy = false;
        baseText = string.Empty;
        baseHash = shown.Entry.ContentHash;
        if (IsPicture)
        {
            await ShowPictureAsync(shown, cancel);
        }
        else
        {
            await ShowTextAsync(shown, edit, searched, cancel);
        }
    }

    private void ShowHeader(PanelItem shown)
    {
        // Windows draws the close button on the right in every language, and a mirrored layout has its left there.
        Header.Padding = FlowDirection == FlowDirection.RightToLeft ? new Thickness(CloseButtonWidth, 0, 0, 0) : new Thickness(0, 0, CloseButtonWidth, 0);
        Caption.Text = shown.Caption;
        Heading.Text = shown.Entry.Title ?? shown.KindName;
        Notice.IsOpen = false;
        source = null;
        FormattedButton.IsChecked = false;
        FormattedButton.Visibility = Visibility.Collapsed;
        HideRich();
        UpdateSteps();
    }

    /// <summary>The size at which everything shows, no wider than <paramref name="widest"/>.</summary>
    internal Size Measure(double narrowest, double widest, double highest)
    {
        // Header, footer, padding, the gaps between five rows, the window's edge.
        const double Chrome = 32 + 30 + 12 + (4 * 4) + 2;
        if (IsPicture)
        {
            double scale = XamlRoot?.RasterizationScale ?? 1;
            double width = (item!.Entry.ImageWidth ?? 640) / scale;
            double height = (item.Entry.ImageHeight ?? 400) / scale;
            double fit = Math.Min(1, Math.Min(widest / width, (highest - Chrome) / height));
            return new(Math.Max(narrowest, width * fit), (height * fit) + Chrome);
        }

        // The start of a long text tells the size: more than that never fits.
        const int Enough = 6000;
        var probe = new TextBlock
        {
            Text = Box.Text.Length > Enough ? Box.Text[..Enough] : Box.Text,
            FontFamily = Box.FontFamily,
            FontSize = Box.FontSize,
            TextWrapping = Box.TextWrapping,
        };
        double sides = Box.Padding.Left + Box.Padding.Right + 14;
        probe.Measure(new Size(widest - sides, double.PositiveInfinity));
        double textWidth = Math.Clamp(probe.DesiredSize.Width + sides, narrowest, widest);
        double bars = 0;
        foreach (var bar in (FrameworkElement[])[Notice, FindBar])
        {
            if (bar == Notice ? Notice.IsOpen : IsFinding)
            {
                bar.Measure(new Size(textWidth, double.PositiveInfinity));
                bars += bar.DesiredSize.Height + 8;
            }
        }

        return new(textWidth, probe.DesiredSize.Height + Box.FontSize + Chrome + bars);
    }

    internal void FocusContent()
    {
        Control target = IsPicture ? PictureScroller : rich is { IsLoaded: true } ? rich : Box;
        target.Focus(FocusState.Programmatic);
    }

    internal void ApplySettings()
    {
        app.ApplyTheme(this);
        ApplyFont();
        shortcuts = PanelShortcuts.Build(app.Settings.Current.PanelShortcuts);
    }

    /// <summary>The view is left: what was typed and not saved is kept for the next time.</summary>
    internal void Leave()
    {
        loading.Cancel();
        if (gone && IsDirty)
        {
            _ = SaveAsync(asCopy: true);
        }
        else
        {
            KeepDraft();
        }

        draftTimer.Stop();
        messageTimer.Stop();
        editing = false;
    }

    internal void Release()
    {
        Leave();
        app.HistoryChanged -= OnHistoryChanged;
    }

    // Text

    private async Task ShowTextAsync(PanelItem shown, bool edit, PanelQuery searched, CancellationToken cancel)
    {
        string? text;
        try
        {
            text = shown.Outside is { } outside ? await app.GetTextAsync(outside) : await app.GetTextAsync(shown.Entry, cancel);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Reading the text of entry {shown.Id} failed: {ex.Message}");
            text = null;
        }

        if (cancel.IsCancellationRequested)
        {
            return;
        }

        ShowHeader(shown);
        PictureScroller.Visibility = Visibility.Collapsed;
        Picture.Source = null;
        var draft = app.DraftOf(shown.DraftKey);
        ShowProblem(text is null && draft is null ? UiText.Translate("This text could not be loaded.") : null);
        Box.Visibility = Problem.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        baseText = text ?? string.Empty;
        bool cut = baseText.Length > ClipEdits.MaxChars;
        Box.TextWrapping = app.Settings.Current.TextViewerWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        ApplyFont();
        Box.IsReadOnly = true;
        Box.Text = ShownText;
        EditButton.Visibility = !cut && text is not null && ClipEdits.CanEdit(shown.Entry) ? Visibility.Visible : Visibility.Collapsed;
        if (cut)
        {
            Tell(InfoBarSeverity.Informational, UiText.Format($"Only the first {ClipEdits.MaxChars:N0} characters are shown, and the text is too long to edit here. Pasting and copying use all of it."));
        }

        if (edit && EditButton.Visibility == Visibility.Visible)
        {
            await StartEditingAsync(cancel);
        }
        else
        {
            UpdateFooter();
        }

        if (!cancel.IsCancellationRequested)
        {
            await CarrySearchAsync(searched);
        }

        if (!editing && !cancel.IsCancellationRequested)
        {
            _ = LookForFormatAsync(formatted: false, cancel);
        }
    }

    private void ApplyFont()
    {
        bool code = IsFiles || item?.IsCode == true;
        double scale = app.Settings.Current.TextViewerTextSize;
        Box.FontFamily = code ? new FontFamily(app.CodeFontName) : FontFamily.XamlAutoFontFamily;
        Box.FontSize = (code ? CodeSize : TextSize) * scale;
        Box.SetCodeDirection(code);
    }

    /// <summary>Finds out in the background whether the text has colors or a formatted look to offer.</summary>
    /// <param name="formatted">Shows the formatted look at once if there is one.</param>
    private async Task LookForFormatAsync(bool formatted, CancellationToken cancel)
    {
        try
        {
            string text = ShownText;
            var (found, view) = await Task.Run(
                () =>
                {
                    var prepared = TextViewSource.Create(text, cancel);
                    return (prepared, TextViewRendering.Create(prepared, formatted, cancel));
                },
                cancel);
            if (cancel.IsCancellationRequested || editing)
            {
                return;
            }

            source = found;
            FormattedButton.IsChecked = formatted && found.HasFormattedLook;
            FormattedButton.Visibility = found.HasFormattedLook ? Visibility.Visible : Visibility.Collapsed;
            await ShowRenderingAsync(view, cancel);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Looking for the format of a text failed: {ex.Message}");
        }
    }

    private async Task ShowRenderingAsync(TextViewRendering view, CancellationToken cancel)
    {
        if ((view.IsDocument || view.Tokens.Count > 0) && view.Text.Length <= MaxColoredChars)
        {
            double scale = app.Settings.Current.TextViewerTextSize;
            var style = new TextViewStyle("Segoe UI Variable Text", app.CodeFontName, TextSize * scale, CodeSize * scale)
            {
                TextWidth = Math.Max(200, ActualWidth - Box.Padding.Left - Box.Padding.Right - 14),
                CodeAdvanceEm = CodeAdvance(),
            };
            var palette = ActualTheme == ElementTheme.Light ? SyntaxPalette.Light : SyntaxPalette.Dark;
            var addresses = new List<Uri>();
            string rtf = await Task.Run(() => view.ToRtf(palette, style, addresses, cancel), cancel);
            if (!cancel.IsCancellationRequested && !editing && scale == app.Settings.Current.TextViewerTextSize)
            {
                links = addresses;
                ShowRich(rtf, view);
            }
        }
        else
        {
            HideRich();
            if (!ClipEdits.SameText(Box.Text, view.Text))
            {
                Box.Text = view.Text;
                FindAgain();
            }
        }
    }

    /// <summary>The width of a letter of the code font, in parts of its size: tables in the formatted look need it.</summary>
    private double CodeAdvance()
    {
        const double Size = 100;
        var probe = new TextBlock { Text = "0000000000", FontFamily = app.CodeFont, FontSize = Size };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width / 10 / Size;
    }

    /// <summary>Shows the text in colors or as a document, over the plain box.</summary>
    private void ShowRich(string rtf, TextViewRendering view)
    {
        if (rich is { IsLoaded: true } again && view.Text == richView?.Text && view.IsDocument == richView.IsDocument)
        {
            again.KeepPlace(() => Fill(again, rtf));
            return;
        }

        HideRich();
        richView = view;
        rich = new RichEditBox
        {
            BorderThickness = new Thickness(0),
            Padding = Box.Padding,
            MinHeight = 0,
            IsSpellCheckEnabled = false,
            ClipboardCopyFormat = RichEditClipboardFormat.PlainText,
            DisabledFormattingAccelerators = DisabledFormattingAccelerators.All,
            SelectionHighlightColorWhenNotFocused = Box.SelectionHighlightColorWhenNotFocused,
            TextWrapping = app.Settings.Current.TextViewerWrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        foreach (string key in (string[])["TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused"])
        {
            rich.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }

        rich.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        ScrollViewer.SetVerticalScrollBarVisibility(rich, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(rich, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(rich, UiText.Translate("Text"));
        rich.SetCodeDirection(!view.IsDocument);
        rich.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(Text_PointerWheelChanged), handledEventsToo: true);
        rich.AddHandler(PointerMovedEvent, new PointerEventHandler(Rich_PointerMoved), handledEventsToo: true);
        rich.AddHandler(TappedEvent, new TappedEventHandler(Rich_Tapped), handledEventsToo: true);
        var shown = rich;

        // The control forgets colors set before it is in the window.
        rich.Loaded += (_, _) =>
        {
            Fill(shown, rtf);
            if (!view.IsDocument && ClipEdits.SameText(Box.Text, view.Text))
            {
                shown.SelectAndShow(Box.SelectionStart, Box.SelectionLength);
            }

            Box.Opacity = 0;
            Box.IsHitTestVisible = false;
            if (Box.FocusState != FocusState.Unfocused)
            {
                shown.Focus(FocusState.Programmatic);
            }

            FindAgain();
        };
        RichHost.Children.Add(rich);
    }

    private static void Fill(RichEditBox box, string rtf)
    {
        box.IsReadOnly = false;
        box.Document.UndoLimit = 0;

        // The box gives the last paragraph none of its indents and tab stops, so that is an empty one, which goes again.
        box.Document.SetText(TextSetOptions.FormatRtf, rtf.Insert(rtf.Length - 1, @"\par"));
        int end = box.Document.GetRange(0, int.MaxValue).EndPosition;
        box.Document.GetRange(end - 2, end - 1).Text = string.Empty;
        box.IsReadOnly = true;
    }

    private void HideRich()
    {
        if (rich is { FocusState: not FocusState.Unfocused })
        {
            Box.Focus(FocusState.Programmatic);
        }

        RichHost.Children.Clear();
        rich = null;
        Box.Opacity = 1;
        Box.IsHitTestVisible = true;
    }

    // Links

    /// <summary>The scrolled text inside the box: letters are found by their place in it.</summary>
    private UIElement? RichContent => rich?.Descendant<ScrollViewer>()?.Content as UIElement;

    /// <summary>The address of the link at a place in the formatted text.</summary>
    private Uri? LinkAt(Point point)
    {
        if (links.Count == 0 || rich is not { IsLoaded: true })
        {
            return null;
        }

        // The place found is one between two letters: the letter there is the one before it or the one after it.
        int near = rich.Document.GetRangeFromPoint(point, PointOptions.ClientCoordinates).StartPosition;
        for (int start = Math.Max(0, near - 1); start <= near; start++)
        {
            var letter = rich.Document.GetRange(start, start + 1);
            letter.GetRect(PointOptions.ClientCoordinates, out var bounds, out _);
            if (bounds.Contains(point) && RtfWriter.LinkOf(letter.CharacterFormat.Kerning) is >= 0 and var number && number < links.Count)
            {
                return links[number];
            }
        }

        return null;
    }

    private void Rich_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (RichContent is { } content && LinkAt(e.GetCurrentPoint(content).Position) is { } link)
        {
            Say(UiText.Format($"Ctrl+click opens {link.AbsoluteUri}"));
        }
    }

    private void Rich_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (IsDown(VirtualKey.Control) && RichContent is { } content && LinkAt(e.GetPosition(content)) is { } link)
        {
            _ = OpenAsync(link);
        }
    }

    private async Task OpenAsync(Uri link)
    {
        if (await AppController.OpenAsync(link.AbsoluteUri) is { } problem)
        {
            Say(problem);
        }
    }

    private void FormattedButton_Click(object sender, RoutedEventArgs e) => _ = ShowFormattedAsync(FormattedButton.IsChecked == true);

    /// <summary>The colors are part of the text, so another theme or size needs it written anew.</summary>
    private void DrawAgain()
    {
        if (rich is not null)
        {
            _ = ShowFormattedAsync(FormattedButton.IsChecked == true);
        }
    }

    private async Task ShowFormattedAsync(bool formatted)
    {
        if (source is not { } text)
        {
            return;
        }

        var cancel = loading.Token;
        try
        {
            var view = await Task.Run(() => TextViewRendering.Create(text, formatted, cancel), cancel);
            await ShowRenderingAsync(view, cancel);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ChangeTextSize(double step)
    {
        double now = app.Settings.Current.TextViewerTextSize;
        double next = step == 0 ? 1 : Math.Round(Math.Clamp(now + step, AppSettings.MinTextScale, AppSettings.MaxTextScale), 2);
        if (next != now)
        {
            app.Settings.Update(s => s with { TextViewerTextSize = next });
            if (rich is null)
            {
                Box.KeepPlace(ApplyFont);
            }
            else
            {
                ApplyFont();
                DrawAgain();
            }
        }
    }

    private void SetWrap(bool wrap)
    {
        app.Settings.Update(s => s with { TextViewerWrap = wrap });
        Box.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        if (rich is not null)
        {
            rich.TextWrapping = Box.TextWrapping;
        }
    }

    private void Text_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (IsDown(VirtualKey.Control))
        {
            ChangeTextSize(e.GetCurrentPoint(Box).Properties.MouseWheelDelta > 0 ? SizeStep : -SizeStep);
            e.Handled = true;
        }
    }

    // Editing

    private void EditButton_Click(object sender, RoutedEventArgs e) => _ = StartEditingAsync(loading.Token);

    private async Task StartEditingAsync(CancellationToken cancel)
    {
        if (item is not { } shown || editing)
        {
            return;
        }

        mustCopy = gone || shown.Outside is not null || await app.History.MustSaveEditAsCopyAsync(shown.Entry);
        if (cancel.IsCancellationRequested)
        {
            return;
        }

        editing = true;
        HideRich();
        FormattedButton.Visibility = EditButton.Visibility = Visibility.Collapsed;
        Heading.Text = UiText.Translate("Edit");
        var draft = app.DraftOf(shown.DraftKey);
        bool restore = draft is not null && !ClipEdits.SameText(draft.Text, baseText);
        Box.Text = restore ? draft!.Text : baseText;
        Box.IsReadOnly = false;
        Box.Select(Math.Clamp(restore ? draft!.Caret ?? draft.Text.Length : 0, 0, Box.Text.Length), 0);
        SaveButton.Visibility = Visibility.Visible;
        SaveCopyButton.Visibility = mustCopy ? Visibility.Collapsed : Visibility.Visible;
        if (restore && draft!.BaseHash != baseHash)
        {
            AskAboutOutsideChange(baseText, baseHash);
        }
        else if (restore)
        {
            Tell(InfoBarSeverity.Informational, UiText.Translate("Your unsaved changes are back."), (UiText.Translate("Discard changes"), Discard));
        }

        UpdateSteps();
        UpdateFooter();
        FindAgain();
        FocusContent();
    }

    private void Box_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (editing)
        {
            UpdateFooter();
            window.GrowToFit();
            draftTimer.Stop();
            draftTimer.Start();
            FindAgain(typed: true);
        }
    }

    private void Discard()
    {
        Box.Text = baseText;
        KeepDraft();
        FocusContent();
    }

    private void KeepDraft()
    {
        if (!editing || saving || gone || item is not { } shown)
        {
            return;
        }

        if (IsDirty)
        {
            app.KeepDraft(new EditDraft(shown.DraftKey, Box.Text, baseHash, DateTimeOffset.UtcNow, Box.SelectionStart));
        }
        else
        {
            app.DropDraft(shown.DraftKey);
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e) => _ = SaveAsync(mustCopy);

    private void SaveCopyButton_Click(object sender, RoutedEventArgs e) => _ = SaveAsync(asCopy: true);

    private async Task SaveAsync(bool asCopy)
    {
        if (item is not { } shown || saving || !IsDirty)
        {
            return;
        }

        IReadOnlyList<ClipFormatData> formats;
        if (IsFiles)
        {
            var paths = ClipEdits.ParsePaths(Box.Text);
            if (paths.BadLine is { } line || paths.Paths.Count == 0)
            {
                Tell(InfoBarSeverity.Error, paths.BadLine is { } bad
                    ? UiText.Format($"Line {bad:N0} is not a full path, such as C:\\Folder\\File.txt.")
                    : UiText.Translate("Add at least one path, one per line."));
                return;
            }

            formats = ClipEdits.FileFormats(paths.Paths);
        }
        else
        {
            formats = ClipEdits.TextFormats(ClipEdits.WithLineEnding(Box.Text, ClipEdits.LineEndingOf(baseText)));
        }

        // Nothing typed is lost if saving fails after the window was closed.
        KeepDraft();
        saving = true;
        UpdateFooter();
        try
        {
            var capture = new ClipCapture
            {
                Formats = formats,
                CapturedAtUtc = DateTimeOffset.UtcNow,
                Origin = ClipOrigin.Edited,
                Source = SourceOf(shown),
                SourceTitle = shown.Outside is null ? shown.Entry.SourceTitle : null,
            };
            var outcome = await app.History.SaveEditAsync(new ClipEditRequest(capture, shown.Outside is null && !gone ? shown.Id : null, asCopy || mustCopy || gone));
            if (!outcome.Saved)
            {
                Tell(InfoBarSeverity.Error, WhyNotSaved(outcome.Kind));
                return;
            }

            app.DropDraft(shown.DraftKey);
            if (shown == item)
            {
                editing = false;
                window.CloseByUser(outcome.Entry?.Id);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Saving an edit failed.", ex);
            Tell(InfoBarSeverity.Error, UiText.Translate("Saving failed. Your changes are still here."));
        }
        finally
        {
            saving = false;
            UpdateFooter();
        }
    }

    private static SourceAppInfo? SourceOf(PanelItem shown) =>
        shown.Outside is { } outside ? outside.Source
        : shown.Entry.SourceAppName is not { Length: > 0 } name ? null
        : new SourceAppInfo(string.IsNullOrWhiteSpace(shown.Entry.SourceAppPath) ? name : Path.GetFileNameWithoutExtension(shown.Entry.SourceAppPath), shown.Entry.SourceAppPath, name);

    private static string WhyNotSaved(ClipEditOutcomeKind kind) => kind switch
    {
        ClipEditOutcomeKind.Forgotten => UiText.Translate("Not saved: this text is forgotten forever (Settings › Privacy)."),
        ClipEditOutcomeKind.Empty => UiText.Translate("Not saved: it holds nothing but white space."),
        _ => UiText.Translate("Not saved: this content cannot be stored."),
    };

    private void OnHistoryChanged(object? sender, ClipChangedEventArgs change)
    {
        if (window.IsOpen && !saving && !gone && item is { Outside: null } shown
            && (change.Kind == ClipChangeKind.Reset || (change.EntryId == shown.Id && change.Kind is ClipChangeKind.Removed or ClipChangeKind.Updated)))
        {
            _ = CompareWithHistoryAsync(shown);
        }
    }

    /// <summary>The item can change or go while it is open. What the user typed always wins over what comes from outside.</summary>
    private async Task CompareWithHistoryAsync(PanelItem shown)
    {
        var entry = await app.History.GetEntryAsync(shown.Id);
        if (shown != item || !window.IsOpen || saving || gone)
        {
            return;
        }

        if (entry is null)
        {
            gone = mustCopy = true;
            SaveCopyButton.Visibility = Visibility.Collapsed;
            Tell(InfoBarSeverity.Warning, editing
                ? UiText.Translate("This item was deleted. Saving keeps your text as a new one.")
                : UiText.Translate("This item was deleted."));
            UpdateFooter();
        }
        else if (entry.ContentHash != baseHash && !IsPicture && await app.GetTextAsync(entry) is { } text && shown == item)
        {
            if (!editing || !IsDirty)
            {
                Use(text, entry.ContentHash);
            }
            else if (!ClipEdits.SameText(Box.Text, text))
            {
                AskAboutOutsideChange(text, entry.ContentHash);
            }
        }
    }

    private void Use(string text, string hash)
    {
        bool formatted = FormattedButton.IsChecked == true;
        baseText = text;
        baseHash = hash;
        source = null;
        Box.Text = editing ? text : ShownText;
        HideRich();
        UpdateFooter();
        if (!editing)
        {
            _ = LookForFormatAsync(formatted, loading.Token);
        }
    }

    private void AskAboutOutsideChange(string text, string hash) => Tell(
        InfoBarSeverity.Warning,
        UiText.Translate("This item changed outside the editor. Reload discards your changes and shows its new text."),
        (UiText.Translate("Reload"), () => Use(text, hash)),
        (UiText.Translate("Keep editing"), () => (baseText, baseHash) = (text, hash)));

    // Pictures

    private async Task ShowPictureAsync(PanelItem shown, CancellationToken cancel)
    {
        var bitmap = await PanelView.ReadBitmapAsync(await app.GetPictureAsync(shown.Id, CancellationToken.None));
        var ground = await PanelView.ReadGroundAsync(await app.History.GetThumbnailAsync(shown.Id));
        if (cancel.IsCancellationRequested)
        {
            return;
        }

        ShowHeader(shown);
        Box.Visibility = FindBar.Visibility = EditButton.Visibility = SaveButton.Visibility = SaveCopyButton.Visibility = Visibility.Collapsed;
        PictureScroller.Visibility = Visibility.Visible;
        double scale = XamlRoot?.RasterizationScale ?? 1;
        natural = new((shown.Entry.ImageWidth ?? 640) / scale, (shown.Entry.ImageHeight ?? 400) / scale);
        Picture.Source = bitmap;
        Ground.Background = ground;
        AutomationProperties.SetName(PictureScroller, shown.SpokenName);
        ShowProblem(bitmap is null ? UiText.Translate("The picture could not be shown.") : null);
        UpdateFooter();
        FitPicture();
    }

    internal void FitPicture()
    {
        if (IsPicture && PictureScroller.ActualWidth > 0)
        {
            fits = true;
            double fit = Math.Min(1, Math.Min(PictureScroller.ActualWidth / natural.Width, PictureScroller.ActualHeight / natural.Height));

            // The control zooms out to a tenth at most, so a very long picture is drawn smaller itself.
            double drawn = Math.Min(1, fit / PictureScroller.MinZoomFactor);
            Picture.Width = natural.Width * drawn;
            Picture.Height = natural.Height * drawn;

            // A new size of the picture takes back a zoom that was asked for before it was laid out.
            DispatcherQueue.TryEnqueueGuarded(() => PictureScroller.ChangeView(0, 0, (float)(fit / drawn), disableAnimation: true));
        }
    }

    private async Task CopyPictureAsync(PanelItem shown) => Say(await app.CopyAsync(shown.Entry) ?? UiText.Translate("Copied"));

    private void ZoomPicture(double factor, Point? around = null)
    {
        fits = false;
        var center = around ?? new Point(PictureScroller.ViewportWidth / 2, PictureScroller.ViewportHeight / 2);
        double from = PictureScroller.ZoomFactor;
        double to = Math.Clamp(from * factor, PictureScroller.MinZoomFactor, PictureScroller.MaxZoomFactor);
        PictureScroller.ChangeView(
            ((PictureScroller.HorizontalOffset + center.X) * to / from) - center.X,
            ((PictureScroller.VerticalOffset + center.Y) * to / from) - center.Y,
            (float)to,
            disableAnimation: true);
    }

    private void Picture_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(PictureScroller);
        ZoomPicture(Math.Pow(1.0015, point.Properties.MouseWheelDelta), point.Position);
        e.Handled = true;
    }

    private void Picture_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
        {
            dragged = e.GetCurrentPoint(this).Position;
            PictureScroller.CapturePointer(e.Pointer);
        }
    }

    private void Picture_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (dragged is { } from)
        {
            var now = e.GetCurrentPoint(this).Position;
            dragged = now;
            PictureScroller.ChangeView(PictureScroller.HorizontalOffset + from.X - now.X, PictureScroller.VerticalOffset + from.Y - now.Y, null, disableAnimation: true);
        }
    }

    // Around the content

    private void ShowProblem(string? problem)
    {
        Problem.Text = problem ?? string.Empty;
        Problem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Tell(InfoBarSeverity severity, string text, params (string Name, Action Act)[] choices)
    {
        Notice.Severity = severity;
        Notice.Message = text;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        foreach (var (name, act) in choices)
        {
            var button = new Button { Content = name };
            button.Click += (_, _) =>
            {
                Notice.IsOpen = false;
                act();
                FocusContent();
            };
            buttons.Children.Add(button);
        }

        if (choices.Length == 1)
        {
            var only = buttons.Children[0];
            buttons.Children.Clear();
            Notice.ActionButton = (Button)only;
        }
        else
        {
            Notice.ActionButton = null;
        }

        Notice.Content = choices.Length > 1 ? buttons : null;
        Notice.IsOpen = true;
        window.GrowToFit();
    }

    /// <summary>Shows a short message in the footer for a moment.</summary>
    private void Say(string text)
    {
        if (Footer.Text != text)
        {
            Footer.Text = text;
            FrameworkElementAutomationPeer.CreatePeerForElement(Footer).RaiseNotificationEvent(
                AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, text, "BetterClipboard.Viewer");
        }

        messageTimer.Stop();
        messageTimer.Start();
    }

    /// <summary>Names a button that shows only an icon, for its tip and for screen readers.</summary>
    private static void Label(Button button, string name, string keys)
    {
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, UiText.Format($"{name} ({keys})"));
    }

    /// <summary>Whether another item can be shown from here. An editor stays with its text.</summary>
    internal void UpdateSteps()
    {
        PreviousButton.IsEnabled = !editing && window.CanStep(-1);
        NextButton.IsEnabled = !editing && window.CanStep(1);
        bool mirrored = FlowDirection == FlowDirection.RightToLeft;
        Label(PreviousButton, UiText.Translate("Previous item"), !IsPicture ? "Ctrl+PageUp" : mirrored ? "Right" : "Left");
        Label(NextButton, UiText.Translate("Next item"), !IsPicture ? "Ctrl+PageDown" : mirrored ? "Left" : "Right");
    }

    private void PreviousButton_Click(object sender, RoutedEventArgs e) => _ = window.StepAsync(-1);

    private void NextButton_Click(object sender, RoutedEventArgs e) => _ = window.StepAsync(1);

    private void UpdateFooter()
    {
        messageTimer.Stop();
        if (IsPicture)
        {
            var entry = item!.Entry;
            string size = UiText.Measure($"{entry.ImageWidth:N0} × {entry.ImageHeight:N0}");
            Footer.Text = UiText.JoinLine(" · ", entry.File is { } file ? [size, ByteSizeText.Format(entry.SizeBytes), file.Path] : [size, ByteSizeText.Format(entry.SizeBytes)]);
            return;
        }

        bool dirty = IsDirty;
        SaveButton.Content = mustCopy ? UiText.Translate("Save as copy") : UiText.Translate("Save");
        SaveButton.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        SaveCopyButton.Visibility = editing && !mustCopy ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.IsEnabled = SaveCopyButton.IsEnabled = dirty && !saving;
        int characters = editing ? Box.Text.Length : baseText.Length;
        int lines = 1 + (editing ? Box.Text.AsSpan().Count('\r') : baseText.AsSpan().Count('\n'));
        var parts = new List<string>
        {
            UiText.Plural(lines, $"{lines:N0} line", $"{lines:N0} lines"),
            UiText.Plural(characters, $"{characters:N0} character", $"{characters:N0} characters"),
        };
        if (editing && IsFiles)
        {
            parts.Add(UiText.Translate("One full path per line."));
        }
        else if (editing && item?.Kind == ClipKind.RichText)
        {
            parts.Add(UiText.Translate("Saving keeps the text only, without its formatting."));
        }

        Footer.Text = UiText.JoinLine(" · ", parts);
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        if (IsPicture)
        {
            Add(UiText.Translate("Copy"), "Ctrl+C", () => _ = CopyPictureAsync(item!));
            Add(UiText.Translate("Larger"), "Ctrl+Plus", () => ZoomPicture(1.25));
            Add(UiText.Translate("Smaller"), "Ctrl+Minus", () => ZoomPicture(0.8));
            Add(UiText.Translate("Fit to the window"), "Ctrl+0", FitPicture);
        }
        else
        {
            Add(UiText.Translate("Find"), "Ctrl+F", OpenFind);
            var wrap = new ToggleMenuFlyoutItem { Text = UiText.Translate("Wrap long lines"), IsChecked = app.Settings.Current.TextViewerWrap };
            wrap.Click += (_, _) => SetWrap(wrap.IsChecked);
            menu.Items.Add(wrap);
            Add(UiText.Translate("Larger text"), "Ctrl+Plus", () => ChangeTextSize(SizeStep));
            Add(UiText.Translate("Smaller text"), "Ctrl+Minus", () => ChangeTextSize(-SizeStep));
            Add(UiText.Translate("Normal size"), "Ctrl+0", () => ChangeTextSize(0));
        }

        menu.ShowAt(MoreButton);

        void Add(string name, string keys, Action act)
        {
            var choice = new MenuFlyoutItem { Text = name, KeyboardAcceleratorTextOverride = keys };
            choice.Click += (_, _) => act();
            menu.Items.Add(choice);
        }
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var held = (IsDown(VirtualKey.Control) ? HotkeyModifiers.Control : 0) | (IsDown(VirtualKey.Menu) ? HotkeyModifiers.Alt : 0)
            | (IsDown(VirtualKey.Shift) ? HotkeyModifiers.Shift : 0);
        e.Handled = OnKey(e.Key, held, e.OriginalSource);
    }

    /// <returns>Whether the key is used up.</returns>
    internal bool OnKey(VirtualKey key, HotkeyModifiers held, object? source)
    {
        const VirtualKey Plus = (VirtualKey)187;
        const VirtualKey Minus = (VirtualKey)189;

        // AltGr counts as Ctrl+Alt and types characters: AltGr+S is a letter in Polish.
        bool control = held.HasFlag(HotkeyModifiers.Control) && !held.HasFlag(HotkeyModifiers.Alt);
        bool shift = held.HasFlag(HotkeyModifiers.Shift);
        bool inFind = ReferenceEquals(source, FindBox);
        switch (key)
        {
            case VirtualKey.Escape when inFind:
                CloseFind();
                return true;
            case VirtualKey.Escape:
                window.CloseByUser();
                return true;
            case VirtualKey.Enter when IsFinding && (inFind || !editing) && source is not Button:
            case VirtualKey.G when control && IsFinding:
                _ = FindAsync(shift ? -1 : 1);
                return true;
            case VirtualKey.F when control && !IsPicture:
                OpenFind();
                return true;
            case VirtualKey.S when control && editing:
                _ = SaveAsync(asCopy: mustCopy || shift);
                return true;
            case VirtualKey.C when control && IsPicture:
                _ = CopyPictureAsync(item!);
                return true;
            case VirtualKey.PageUp or VirtualKey.PageDown when control && !editing:
                _ = window.StepAsync(key == VirtualKey.PageUp ? -1 : 1);
                return true;

            // The arrows move a picture that is larger than the window.
            case VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or VirtualKey.PageDown
                when IsPicture && fits && held == HotkeyModifiers.None:
                bool mirrored = FlowDirection == FlowDirection.RightToLeft;
                bool back = key is VirtualKey.Up or VirtualKey.PageUp || key == (mirrored ? VirtualKey.Right : VirtualKey.Left);
                _ = window.StepAsync(back ? -1 : 1);
                return true;
            case Plus or VirtualKey.Add when control:
                Larger(1);
                return true;
            case Minus or VirtualKey.Subtract when control:
                Larger(-1);
                return true;
            case VirtualKey.Number0 or VirtualKey.NumberPad0 when control:
                Larger(0);
                return true;
            case VirtualKey.Tab when editing && held == HotkeyModifiers.None && ReferenceEquals(source, Box):
                Box.SelectedText = "\t";
                Box.Select(Box.SelectionStart + Box.SelectionLength, 0);
                return true;
            default:
                return OnPanelKey((uint)key, held, typing: editing || inFind);
        }

        void Larger(int direction)
        {
            if (!IsPicture)
            {
                ChangeTextSize(direction * SizeStep);
            }
            else if (direction == 0)
            {
                FitPicture();
            }
            else
            {
                ZoomPicture(direction > 0 ? 1.25 : 0.8);
            }
        }
    }

    /// <summary>The panel's keys, as the user set them, that mean something here, too.</summary>
    private bool OnPanelKey(uint key, HotkeyModifiers held, bool typing)
    {
        if (typing && (held & (HotkeyModifiers.Control | HotkeyModifiers.Alt)) == 0 && HotkeyGesture.KindOf(key) != HotkeyKeyKind.Standalone)
        {
            return false;
        }

        switch (shortcuts.Find(held, key))
        {
            case PanelShortcuts.View when !editing:
            case PanelShortcuts.Close:
                window.CloseByUser();
                return true;
            case PanelShortcuts.Edit when EditButton.Visibility == Visibility.Visible:
                _ = StartEditingAsync(loading.Token);
                return true;
            case PanelShortcuts.FocusSearch when !IsPicture:
                OpenFind();
                return true;
            case PanelShortcuts.CopyOnly when IsPicture:
                _ = CopyPictureAsync(item!);
                return true;
            default:
                return false;
        }
    }

    private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}
