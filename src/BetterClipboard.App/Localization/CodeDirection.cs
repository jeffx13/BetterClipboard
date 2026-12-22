using Microsoft.UI.Xaml;

namespace BetterClipboard.App.Localization;

internal static class CodeDirection
{
    /// <summary>Code, commands and paths start at the left also where the interface starts at the right.</summary>
    public static void SetCodeDirection(this FrameworkElement element, bool isCode)
    {
        if (isCode)
        {
            element.FlowDirection = FlowDirection.LeftToRight;
        }
        else
        {
            element.ClearValue(FrameworkElement.FlowDirectionProperty);
        }
    }
}
