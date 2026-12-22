using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Presentation;

/// <summary>What the app says about the room its history takes.</summary>
public static class HistoryLimitsText
{
    public static string Used(RetentionStats stats)
    {
        long items = stats.CountedItems + stats.ProtectedItems;
        string size = ByteSizeText.Format(stats.CountedBytes);
        return UiText.JoinLine(" ",
        [
            UiText.Plural(items, $"{size} used by {items:N0} item.", $"{size} used by {items:N0} items."),
            UiText.Translate("Pinned and grouped items are never removed."),
        ]);
    }

    public static string NotificationTitle(HistoryBudgetWarning warning) =>
        warning.IsFull ? UiText.Translate("Clipboard history is full") : UiText.Translate("Clipboard history is nearly full");

    public static string NotificationText(HistoryBudgetWarning warning)
    {
        return warning.IsFull
            ? UiText.Format($"Its {ByteSizeText.Format(warning.BudgetBytes)} are used up, so the oldest pictures and files now go first. Click to give it more room.")
            : UiText.Translate("Once it is full, the oldest pictures and files go first. Click to give it more room.");
    }
}
