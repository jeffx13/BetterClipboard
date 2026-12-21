using BetterClipboard.Core.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace BetterClipboard.App.Views;

public static class SearchHighlight
{
    public static readonly DependencyProperty MarksProperty = DependencyProperty.RegisterAttached(
        "Marks", typeof(object), typeof(SearchHighlight), new PropertyMetadata(null, OnMarksChanged));

    public static readonly DependencyProperty BackgroundProperty = DependencyProperty.RegisterAttached(
        "Background", typeof(Brush), typeof(SearchHighlight), new PropertyMetadata(null, OnBrushChanged));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.RegisterAttached(
        "Foreground", typeof(Brush), typeof(SearchHighlight), new PropertyMetadata(null, OnBrushChanged));

    private static readonly DependencyProperty WatchingProperty = DependencyProperty.RegisterAttached(
        "Watching", typeof(bool), typeof(SearchHighlight), new PropertyMetadata(false));

    public static object? GetMarks(TextBlock block) => block.GetValue(MarksProperty);

    public static void SetMarks(TextBlock block, object? value) => block.SetValue(MarksProperty, value);

    public static Brush? GetBackground(TextBlock block) => (Brush?)block.GetValue(BackgroundProperty);

    public static void SetBackground(TextBlock block, Brush? value) => block.SetValue(BackgroundProperty, value);

    public static Brush? GetForeground(TextBlock block) => (Brush?)block.GetValue(ForegroundProperty);

    public static void SetForeground(TextBlock block, Brush? value) => block.SetValue(ForegroundProperty, value);

    public static void ClearUnder(DependencyObject root)
    {
        if (root is TextBlock block)
        {
            block.TextHighlighters.Clear();
        }

        for (int i = 0, count = VisualTreeHelper.GetChildrenCount(root); i < count; i++)
        {
            ClearUnder(VisualTreeHelper.GetChild(root, i));
        }
    }

    // A highlighter range past the text throws, and a card's text and marks arrive in no fixed order.
    public static void Refresh(TextBlock block)
    {
        block.TextHighlighters.Clear();
        if (block.GetValue(MarksProperty) is not HighlightedText { Spans.Count: > 0 } marks
            || GetBackground(block) is not { } background
            || block.Text != marks.Text)
        {
            return;
        }

        var highlighter = new TextHighlighter { Background = background, Foreground = GetForeground(block) };
        foreach (var span in marks.Spans)
        {
            highlighter.Ranges.Add(new TextRange { StartIndex = span.Start, Length = span.Length });
        }

        block.TextHighlighters.Add(highlighter);
    }

    private static void OnMarksChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        var block = (TextBlock)target;
        if (!(bool)block.GetValue(WatchingProperty))
        {
            block.SetValue(WatchingProperty, true);
            block.RegisterPropertyChangedCallback(TextBlock.TextProperty, static (sender, _) => Refresh((TextBlock)sender));
        }

        Refresh(block);
    }

    private static void OnBrushChanged(DependencyObject target, DependencyPropertyChangedEventArgs e) => Refresh((TextBlock)target);
}
