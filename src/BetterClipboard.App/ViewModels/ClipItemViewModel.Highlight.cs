using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterClipboard.App.ViewModels;

public sealed partial class ClipItemViewModel
{
    public static SearchMatcher? DefaultSearchHighlight { get; set; }

    private SearchMatcher? searchHighlight = DefaultSearchHighlight;

    public HighlightedText? CardTextHighlight => HighlightsIn(CardText, 0);

    public HighlightedText? CaptionHighlight => HighlightsIn(Line.Title, Line.Before.Length, Line.Text);

    public HighlightedText? SecondLineHighlight => HighlightsIn(Line.SecondLine, 0);

    public void ApplySearchHighlight(SearchMatcher? search)
    {
        if (ReferenceEquals(searchHighlight, search))
        {
            return;
        }

        searchHighlight = search;
        OnPropertyChanged(nameof(CardTextHighlight));
        OnPropertyChanged(nameof(CaptionHighlight));
        OnPropertyChanged(nameof(SecondLineHighlight));
        RefreshPictureMatch();
    }

    private HighlightedText? HighlightsIn(string part, int offset, string? shown = null)
    {
        if (searchHighlight is null || part.Length == 0 || searchHighlight.MatchSpans(part) is not { Count: > 0 } spans)
        {
            return null;
        }

        return new HighlightedText(
            shown ?? part,
            offset == 0 ? spans : [.. spans.Select(span => new TextSpan(span.Start + offset, span.Length))]);
    }
}
