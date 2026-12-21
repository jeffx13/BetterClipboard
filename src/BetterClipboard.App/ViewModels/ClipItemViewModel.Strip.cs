using BetterClipboard.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace BetterClipboard.App.ViewModels;

public sealed partial class ClipItemViewModel
{
    private static Brush? markBrush;

    [ObservableProperty]
    public partial bool IsStripShown { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeadingVisibility))]
    public partial string Heading { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MarkBackground))]
    public partial bool IsMarked { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuickNumberText), nameof(QuickNumberOpacity))]
    public partial int QuickNumber { get; set; }

    [ObservableProperty]
    public partial string TidyTip { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string TextTip { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string DeleteTip { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string MoreTip { get; private set; } = string.Empty;

    public bool IsStored => Pick is null && Command is null && Prompt is null;

    public bool CanTidy => IsStored && Kind is ClipKind.Text or ClipKind.RichText or ClipKind.Link;

    public bool CanReadPictureText => IsStored && Kind == ClipKind.Image;

    public Visibility TidyVisibility => CanTidy ? Visibility.Visible : Visibility.Collapsed;

    public Visibility TextButtonVisibility => CanReadPictureText ? Visibility.Visible : Visibility.Collapsed;

    public Visibility HeadingVisibility => Heading.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Brush? MarkBackground => IsMarked ? markBrush ??= CreateMarkBrush() : null;

    public string QuickNumberText => QuickNumber > 0 ? QuickNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;

    public double QuickNumberOpacity => QuickNumber > 0 ? 1 : 0;

    public void ShowStrip(string tidyTip, string textTip, string deleteTip, string moreTip)
    {
        (TidyTip, TextTip, DeleteTip, MoreTip) = (tidyTip, textTip, deleteTip, moreTip);
        IsStripShown = true;
    }

    public void HideStrip() => IsStripShown = false;

    private static SolidColorBrush CreateMarkBrush()
    {
        var accent = (global::Windows.UI.Color)Application.Current.Resources["SystemAccentColor"];
        return new SolidColorBrush(global::Windows.UI.Color.FromArgb(0x40, accent.R, accent.G, accent.B));
    }
}
