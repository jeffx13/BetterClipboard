using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace BetterClipboard.App.Panel;

/// <summary>Lays the tabs out in one row. Those without room stay out; the panel lists them under More.</summary>
public sealed partial class TabStrip : Microsoft.UI.Xaml.Controls.Panel
{
    private readonly HashSet<UIElement> shown = [];

    /// <summary>The tab that always gets a place.</summary>
    public UIElement? Current { get; set; }

    public bool Shows(UIElement tab) => shown.Contains(tab);

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var tab in Children)
        {
            tab.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        }

        shown.Clear();
        double used = Current?.DesiredSize.Width ?? 0;
        bool full = false;
        foreach (var tab in Children)
        {
            if (tab != Current)
            {
                full |= used + tab.DesiredSize.Width > availableSize.Width;
                if (full)
                {
                    continue;
                }

                used += tab.DesiredSize.Width;
            }

            shown.Add(tab);
        }

        return new Size(Math.Min(used, availableSize.Width), Children.Count == 0 ? 0 : Children.Max(tab => tab.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        const double OutOfSight = -10_000;
        double x = 0;
        foreach (var tab in Children)
        {
            bool visible = shown.Contains(tab);
            tab.Arrange(new Rect(visible ? x : OutOfSight, 0, tab.DesiredSize.Width, finalSize.Height));
            x += visible ? tab.DesiredSize.Width : 0;
        }

        return finalSize;
    }
}
