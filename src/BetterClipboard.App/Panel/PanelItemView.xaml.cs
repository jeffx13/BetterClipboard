using BetterClipboard.App.Localization;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Storage;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BetterClipboard.App.Panel;

/// <summary>Draws one item of the panel's list. The list reuses these views as it scrolls.</summary>
public sealed partial class PanelItemView : UserControl
{
    private const double PictureHeight = 110;
    private const double SidePadding = 24;
    private const string UnsavedEditGlyph = "\uE70F";

    private PanelView? panel;
    private PanelItem? item;
    private long pictureOf;

    public PanelItemView() => InitializeComponent();

    internal void Show(PanelView owner, PanelItem shown)
    {
        panel = owner;
        if (item != shown)
        {
            Clear();
            item = shown;
            item.Changed += Refresh;
        }

        Refresh();
    }

    internal void Clear()
    {
        if (item is not null)
        {
            item.Changed -= Refresh;
            item = null;
        }

        pictureOf = 0;
        Picture.Source = null;
        ToolTipService.SetToolTip(PictureFrame, null);
    }

    private static Visibility When(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private void Refresh()
    {
        if (panel is null || item is not { } shown)
        {
            return;
        }

        Heading.Text = shown.Heading ?? string.Empty;
        Heading.Visibility = When(shown.Heading is not null);
        SelectedBack.Visibility = When(shown.IsSelected);
        MarkedBack.Visibility = When(shown.IsMarked);
        Line.Opacity = shown.HasLine ? 1 : 0;
        ItemTitle.Text = shown.Entry.Title ?? string.Empty;
        ItemTitle.Visibility = When(shown.Entry.Title is not null);
        Highlight(ItemTitle);
        ShowText(shown);
        ShowColor(shown);
        ShowPicture(shown);
        Caption.Text = shown.Caption;
        ShowMarks(shown);
        ShowStrip(shown);
        KeyCap.Visibility = When(shown.Key is not null);
        KeyText.Text = shown.Key ?? string.Empty;
        (PinButton.Opacity, PinButton.IsHitTestVisible) = shown.Key is null ? (1, true) : (0, false);
        AutomationProperties.SetName(Body, shown.SpokenName);
    }

    private void ShowText(PanelItem shown)
    {
        bool text = shown.Kind is not (ClipKind.Image or ClipKind.Color);
        ItemText.Visibility = When(text);
        if (!text)
        {
            return;
        }

        int lines = panel!.LinesPerItem;
        bool code = shown.IsCode;
        ItemText.MaxLines = lines;
        ItemText.Text = panel.List.Matcher is { } search && !HitsTitle(shown, search)
            ? CardPreview.For(shown.Text, lines, search, panel.CharactersPerLine(SidePadding))
            : CardPreview.For(shown.Text, lines);
        ItemText.FontFamily = code ? panel.CodeFont : FontFamily.XamlAutoFontFamily;
        ItemText.FontSize = code ? 12.5 : 14;

        // Code fonts are heavier than Windows' text font: at the same weight code looks bold beside it.
        ItemText.FontWeight = code ? FontWeights.SemiLight : FontWeights.Normal;
        ItemText.LineHeight = code ? 18 : 0;
        ItemText.SetCodeDirection(code);
        Highlight(ItemText);
    }

    private static bool HitsTitle(PanelItem shown, SearchMatcher search) => shown.Entry.Title is { } title && search.MatchSpans(title).Count > 0;

    private void ShowColor(PanelItem shown)
    {
        ColorRow.Visibility = When(shown.Kind == ClipKind.Color);
        if (shown.Kind == ClipKind.Color)
        {
            ColorText.Text = shown.Text;
            ColorText.FontFamily = panel!.CodeFont;
            Highlight(ColorText);
            if (ColorLiteral.TryParse(shown.Entry.Preview, out var color))
            {
                Swatch.Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B));
            }
        }
    }

    private void ShowPicture(PanelItem shown)
    {
        var entry = shown.Entry;
        PictureFrame.Visibility = When(shown.Kind == ClipKind.Image);
        var match = shown.Kind == ClipKind.Image ? TextFoundInPicture(entry) : null;
        PictureMatch.Visibility = When(match is not null);
        PictureMatch.Text = match ?? string.Empty;
        Highlight(PictureMatch);
        if (shown.Kind != ClipKind.Image)
        {
            return;
        }

        var size = panel!.FitPicture(entry, panel.WidthInItem(SidePadding), PictureHeight);
        PictureFrame.Width = size.Width;
        PictureFrame.Height = size.Height;
        if (pictureOf != entry.Id || panel.PeeksAtPictures == ToolTipService.GetToolTip(PictureFrame) is null)
        {
            ToolTipService.SetToolTip(PictureFrame, panel.PeeksAtPictures ? panel.CreatePicturePeek(entry) : null);
        }

        if (pictureOf != entry.Id)
        {
            pictureOf = entry.Id;
            _ = LoadPictureAsync(entry.Id);
        }
    }

    private async Task LoadPictureAsync(long id)
    {
        try
        {
            var small = await panel!.GetThumbnailAsync(id);
            var bitmap = await PanelView.ReadBitmapAsync(small);
            var ground = await PanelView.ReadGroundAsync(small);
            if (pictureOf == id)
            {
                Picture.Source = bitmap;
                PictureGround.Background = ground;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"The small picture of entry {id} cannot be shown: {ex.Message}");
        }
    }

    private string? TextFoundInPicture(ClipEntry entry) =>
        panel!.List.Matcher is { } matcher && panel.SearchesPictureText && entry.PictureText is { } text
            ? text.Split('\n').FirstOrDefault(line => line.Length > 0 && matcher.MatchSpans(line).Count > 0)
            : null;

    private void ShowMarks(PanelItem shown)
    {
        var glyphs = shown.Entry.GroupIds.Select(panel!.FindGroup).OfType<ClipGroup>().Select(group => group.Glyph).ToList();
        var words = shown.Entry.GroupIds.Select(panel.FindGroup).OfType<ClipGroup>().Select(group => group.Name).ToList();
        if (panel.HasUnsavedEdit(shown))
        {
            glyphs.Insert(0, UnsavedEditGlyph);
            words.Insert(0, UiText.Translate("Unsaved edit"));
        }

        // Not a narrower space: the icon font has no other.
        Marks.Text = string.Join(' ', glyphs);
        Marks.Visibility = When(glyphs.Count > 0);
        string names = string.Join(UiText.Translate(", "), words);
        ToolTipService.SetToolTip(Marks, names.Length > 0 ? names : null);
        AutomationProperties.SetName(Marks, names);
    }

    private void ShowStrip(PanelItem shown)
    {
        bool pinned = shown.Entry.IsPinned;
        PinGlyph.Glyph = pinned ? PanelView.PinnedGlyph : PanelView.PinGlyph;
        PinGlyph.Style = (Style)Application.Current.Resources[pinned ? "AccentGlyphStyle" : shown.IsSelected ? "PlainGlyphStyle" : "FaintGlyphStyle"];
        panel!.Label(PinButton, pinned ? UiText.Translate("Unpin") : UiText.Translate("Pin"), PanelShortcuts.Pin);
        Strip.Visibility = When(shown.IsSelected);
        if (!shown.IsSelected)
        {
            return;
        }

        bool picture = shown.Kind == ClipKind.Image;
        TidyButton.Visibility = When(picture || shown.IsText);
        TidyGlyph.Glyph = picture ? PanelView.TextGlyph : PanelView.TidyGlyph;
        panel.Label(TidyButton, picture ? UiText.Translate("Paste the picture's text") : UiText.Translate("Tidy and paste"), PanelShortcuts.Tidy);
        ViewButton.Visibility = When(PanelView.CanView(shown));
        panel.Label(ViewButton, UiText.Translate("View"), PanelShortcuts.View);
        DeleteGlyph.Glyph = PanelView.DeleteGlyph(shown);
        panel.Label(DeleteButton, PanelView.DeleteName(shown), PanelShortcuts.Delete);
        panel.Label(MenuButton, UiText.Translate("More actions"), PanelShortcuts.Menu);
    }

    private void Highlight(TextBlock block)
    {
        block.TextHighlighters.Clear();
        if (panel!.List.Matcher?.MatchSpans(block.Text) is not { Count: > 0 } spans)
        {
            return;
        }

        var highlighter = new TextHighlighter { Background = panel.HighlightBrush, Foreground = block.Foreground };
        foreach (var span in spans)
        {
            highlighter.Ranges.Add(new TextRange(span.Start, span.Length));
        }

        block.TextHighlighters.Add(highlighter);
    }

    /// <summary>A click on one of the item's buttons reaches the item too; it is not meant for it.</summary>
    private bool IsOnButton(RoutedEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject; element is not null && element != Body; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ButtonBase)
            {
                return true;
            }
        }

        return false;
    }

    private void Body_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (item is not null && !IsOnButton(e))
        {
            panel?.OnItemClicked(item);
        }
    }

    private void Body_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (item is not null)
        {
            e.Handled = true;
            panel?.ShowItemMenu(item, Body, e.GetPosition(Body));
        }
    }

    private void Body_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (item is not null)
        {
            panel?.OnPointerOver(item);
        }
    }

    private void TidyButton_Click(object sender, RoutedEventArgs e) => panel?.TidyChosen(paste: true);

    private void ViewButton_Click(object sender, RoutedEventArgs e) => panel?.ViewSelected();

    private void DeleteButton_Click(object sender, RoutedEventArgs e) => panel?.DeleteChosen();

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        if (item is not null)
        {
            panel?.TogglePin(item);
        }
    }

    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (item is not null)
        {
            panel?.ShowItemMenu(item, MenuButton, new global::Windows.Foundation.Point(0, MenuButton.ActualHeight));
        }
    }
}
