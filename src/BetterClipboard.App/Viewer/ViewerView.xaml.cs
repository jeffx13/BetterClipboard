using BetterClipboard.App.Interop;
using BetterClipboard.App.Localization;
using BetterClipboard.App.Panel;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;
using BetterClipboard.Core.TextView;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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

    private readonly AppController app;
    private readonly ViewerWindow window;
    private readonly DispatcherQueueTimer draftTimer;
    private CancellationTokenSource loading = new();
    private PanelItem? item;
    private TextViewSource? source;
    private RichEditBox? rich;
    private TextViewRendering? richView;
    private string baseText = string.Empty;
    private string baseHash = string.Empty;
    private bool editing;
    private bool mustCopy;
    private bool gone;
    private bool saving;
    private bool fits = true;
    private Point? dragged;

    internal ViewerView(AppController app, ViewerWindow window)
    {
        this.app = app;
        this.window = window;
        InitializeComponent();
        draftTimer = DispatcherQueue.CreateTimer();
        draftTimer.Interval = DraftSettles;
        draftTimer.IsRepeating = false;
        draftTimer.Tick += (_, _) => UiCallbacks.Run(KeepDraft);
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
        app.HistoryChanged += OnHistoryChanged;
        this.KeepKeyboard();
    }

    /// <summary>The part of the header that moves the window.</summary>
    internal UIElement TitleArea => DragArea;

    internal bool IsPicture => item?.Kind == ClipKind.Image;

    private bool IsDirty => editing && !Box.IsReadOnly && !ClipEdits.SameText(Box.Text, baseText);

    private bool IsFiles => item?.Kind == ClipKind.Files;

    private string ShownText => baseText.Length > ClipEdits.MaxChars ? baseText[..ClipEdits.MaxChars] : baseText;

    internal async Task LoadAsync(PanelItem shown, bool edit, SearchMatcher? search)
    {
        await loading.CancelAsync();
        loading = new CancellationTokenSource();
        var cancel = loading.Token;
        item = shown;
        editing = gone = saving = mustCopy = false;
        source = null;
        baseText = string.Empty;
        baseHash = shown.Entry.ContentHash;
        Notice.IsOpen = false;
        Picture.Source = null;

        // Windows draws the close button on the right in every language, and a mirrored layout has its left there.
        Header.Padding = FlowDirection == FlowDirection.RightToLeft ? new Thickness(CloseButtonWidth, 0, 0, 0) : new Thickness(0, 0, CloseButtonWidth, 0);
        Caption.Text = shown.Caption;
        Heading.Text = shown.Entry.Title ?? (IsPicture ? UiText.Translate("Picture") : UiText.Translate("Text"));
        FormattedButton.IsChecked = false;
        FormattedButton.Visibility = Visibility.Collapsed;
        HideRich();
        if (IsPicture)
        {
            await ShowPictureAsync(shown, cancel);
        }
        else
        {
            await ShowTextAsync(shown, edit, search, cancel);
        }
    }

    /// <summary>The size at which everything shows, no wider than <paramref name="widest"/>.</summary>
    internal Size Measure(double narrowest, double widest, double highest)
    {
        const double Chrome = 32 + 30 + 12 + 14;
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
        double notice = 0;
        if (Notice.IsOpen)
        {
            Notice.Measure(new Size(textWidth, double.PositiveInfinity));
            notice = Notice.DesiredSize.Height + 8;
        }

        return new(textWidth, probe.DesiredSize.Height + Box.FontSize + Chrome + notice);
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
        editing = false;
    }

    internal void Release()
    {
        Leave();
        app.HistoryChanged -= OnHistoryChanged;
    }

    // Text

    private async Task ShowTextAsync(PanelItem shown, bool edit, SearchMatcher? search, CancellationToken cancel)
    {
        PictureScroller.Visibility = Visibility.Collapsed;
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
            Tell(InfoBarSeverity.Informational, UiText.Format($"Only the first {ClipEdits.MaxChars:N0} characters are shown. Pasting and copying use all of them."));
        }

        if (edit && EditButton.Visibility == Visibility.Visible)
        {
            await StartEditingAsync(cancel);
        }
        else
        {
            UpdateFooter();
            if (search?.MatchSpans(Box.Text) is [var first, ..])
            {
                Box.Select(first.Start, first.Length);
            }

            _ = LookForFormatAsync(cancel);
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
    private async Task LookForFormatAsync(CancellationToken cancel)
    {
        try
        {
            string text = ShownText;
            var (found, view) = await Task.Run(
                () =>
                {
                    var prepared = TextViewSource.Create(text, cancel);
                    return (prepared, TextViewRendering.Create(prepared, formatted: false, cancel));
                },
                cancel);
            if (cancel.IsCancellationRequested || editing)
            {
                return;
            }

            source = found;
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
            string rtf = await Task.Run(() => view.ToRtf(palette, style, cancel), cancel);
            if (!cancel.IsCancellationRequested && !editing && scale == app.Settings.Current.TextViewerTextSize)
            {
                ShowRich(rtf, view);
            }
        }
        else
        {
            HideRich();
            if (!ClipEdits.SameText(Box.Text, view.Text))
            {
                Box.Text = view.Text;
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
        var shown = rich;

        // The control forgets colors set before it is in the window.
        rich.Loaded += (_, _) =>
        {
            Fill(shown, rtf);
            if (!view.IsDocument && ClipEdits.SameText(Box.Text, view.Text))
            {
                shown.Document.Selection.SetRange(Box.SelectionStart, Box.SelectionStart + Box.SelectionLength);
                shown.Document.Selection.ScrollIntoView(PointOptions.None);
            }

            Box.Opacity = 0;
            Box.IsHitTestVisible = false;
            if (Box.FocusState != FocusState.Unfocused)
            {
                shown.Focus(FocusState.Programmatic);
            }
        };
        RichHost.Children.Add(rich);
    }

    private static void Fill(RichEditBox box, string rtf)
    {
        box.IsReadOnly = false;
        box.Document.UndoLimit = 0;
        box.Document.SetText(TextSetOptions.FormatRtf, rtf);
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

    private void FormattedButton_Click(object sender, RoutedEventArgs e) => _ = ShowFormattedAsync(FormattedButton.IsChecked == true);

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
                _ = ShowFormattedAsync(FormattedButton.IsChecked == true);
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

        mustCopy = shown.Outside is not null || await app.History.MustSaveEditAsCopyAsync(shown.Entry);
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

        UpdateFooter();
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
        baseText = text;
        baseHash = hash;
        Box.Text = text;
        HideRich();
        UpdateFooter();
    }

    private void AskAboutOutsideChange(string text, string hash) => Tell(
        InfoBarSeverity.Warning,
        UiText.Translate("This item changed outside the editor. Reload discards your changes and shows its new text."),
        (UiText.Translate("Reload"), () => Use(text, hash)),
        (UiText.Translate("Keep editing"), () => (baseText, baseHash) = (text, hash)));

    // Pictures

    private async Task ShowPictureAsync(PanelItem shown, CancellationToken cancel)
    {
        Box.Visibility = EditButton.Visibility = SaveButton.Visibility = SaveCopyButton.Visibility = Visibility.Collapsed;
        PictureScroller.Visibility = Visibility.Visible;
        double scale = XamlRoot?.RasterizationScale ?? 1;
        Picture.Width = (shown.Entry.ImageWidth ?? 640) / scale;
        Picture.Height = (shown.Entry.ImageHeight ?? 400) / scale;
        var parts = new List<string> { UiText.Measure($"{shown.Entry.ImageWidth:N0} × {shown.Entry.ImageHeight:N0}"), ByteSizeText.Format(shown.Entry.SizeBytes) };
        if (shown.Entry.File is { } file)
        {
            parts.Add(file.Path);
        }

        Footer.Text = UiText.JoinLine(" · ", parts);
        AutomationProperties.SetName(PictureScroller, shown.SpokenName);
        var bitmap = await PanelView.ReadBitmapAsync(await app.GetPictureAsync(shown.Id, CancellationToken.None));
        if (!cancel.IsCancellationRequested)
        {
            Picture.Source = bitmap;
            ShowProblem(bitmap is null ? UiText.Translate("The picture could not be shown.") : null);
            FitPicture();
        }
    }

    internal void FitPicture()
    {
        if (IsPicture && PictureScroller.ActualWidth > 0)
        {
            fits = true;
            double fit = Math.Min(1, Math.Min(PictureScroller.ActualWidth / Picture.Width, PictureScroller.ActualHeight / Picture.Height));
            PictureScroller.ChangeView(0, 0, (float)fit, disableAnimation: true);
        }
    }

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

    private void UpdateFooter()
    {
        if (IsPicture)
        {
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
            Add(UiText.Translate("Larger"), "Ctrl+Plus", () => ZoomPicture(1.25));
            Add(UiText.Translate("Smaller"), "Ctrl+Minus", () => ZoomPicture(0.8));
            Add(UiText.Translate("Fit to the window"), "Ctrl+0", FitPicture);
        }
        else
        {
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
        const VirtualKey Plus = (VirtualKey)187;
        const VirtualKey Minus = (VirtualKey)189;

        // AltGr counts as Ctrl+Alt and types characters: AltGr+S is a letter in Polish.
        bool control = IsDown(VirtualKey.Control) && !IsDown(VirtualKey.Menu);
        e.Handled = true;
        switch (e.Key)
        {
            case VirtualKey.Escape:
                window.CloseByUser();
                break;
            case VirtualKey.F3 when !editing:
                window.CloseByUser();
                break;
            case VirtualKey.F2 when EditButton.Visibility == Visibility.Visible:
                _ = StartEditingAsync(loading.Token);
                break;
            case VirtualKey.S when control && editing:
                _ = SaveAsync(asCopy: mustCopy || IsDown(VirtualKey.Shift));
                break;
            case Plus or VirtualKey.Add when control:
                Larger(1);
                break;
            case Minus or VirtualKey.Subtract when control:
                Larger(-1);
                break;
            case VirtualKey.Number0 or VirtualKey.NumberPad0 when control:
                Larger(0);
                break;
            case VirtualKey.Tab when editing && !control && !IsDown(VirtualKey.Shift) && ReferenceEquals(e.OriginalSource, Box):
                Box.SelectedText = "\t";
                Box.Select(Box.SelectionStart + Box.SelectionLength, 0);
                break;
            default:
                e.Handled = false;
                break;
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

    private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}
