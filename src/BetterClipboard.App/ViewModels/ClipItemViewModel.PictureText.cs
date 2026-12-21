using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;

namespace BetterClipboard.App.ViewModels;

public sealed partial class ClipItemViewModel
{
    public static bool SearchesPictureText { get; set; } = true;

    public HighlightedText? PictureMatch => FindPictureMatch();

    public Visibility PictureMatchVisibility => PictureMatch is null ? Visibility.Collapsed : Visibility.Visible;

    public string PictureMatchText => PictureMatch?.Text ?? string.Empty;

    private void RefreshPictureMatch()
    {
        OnPropertyChanged(nameof(PictureMatch));
        OnPropertyChanged(nameof(PictureMatchText));
        OnPropertyChanged(nameof(PictureMatchVisibility));
    }

    private HighlightedText? FindPictureMatch()
    {
        if (!SearchesPictureText || searchHighlight is null || Entry is not { Kind: ClipKind.Image, PictureText: { Length: > 0 } text })
        {
            return null;
        }

        foreach (var line in text.Split('\n'))
        {
            if (line.Length > 0 && searchHighlight.MatchSpans(line) is { Count: > 0 } spans)
            {
                return new HighlightedText(line, spans);
            }
        }

        return null;
    }
}
