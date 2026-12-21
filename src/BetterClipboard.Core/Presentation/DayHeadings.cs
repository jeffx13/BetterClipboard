using BetterClipboard.Core.Localization;

namespace BetterClipboard.Core.Presentation;

public enum DaySection
{
    Pinned,
    Today,
    Yesterday,
    ThisWeek,
    Older,
}

public static class DayHeadings
{
    private const int WeekDays = 7;

    public static DaySection SectionOf(DateTimeOffset time, bool pinned, bool pinnedFirst, DateTimeOffset now)
    {
        if (pinned && pinnedFirst)
        {
            return DaySection.Pinned;
        }

        int days = (now.Date - time.ToOffset(now.Offset).Date).Days;
        return days <= 0 ? DaySection.Today
            : days == 1 ? DaySection.Yesterday
            : days <= 1 + WeekDays ? DaySection.ThisWeek
            : DaySection.Older;
    }

    public static DaySection?[] FirstOfSections(IReadOnlyList<(bool IsPinned, DateTimeOffset Time)> cards, bool pinnedFirst, DateTimeOffset now)
    {
        var starts = new DaySection?[cards.Count];
        DaySection? previous = null;
        for (int i = 0; i < cards.Count; i++)
        {
            var section = SectionOf(cards[i].Time, cards[i].IsPinned, pinnedFirst, now);
            starts[i] = section == previous ? null : section;
            previous = section;
        }

        return starts;
    }

    public static string Text(DaySection section) => section switch
    {
        DaySection.Pinned => UiText.Translate("Pinned"),
        DaySection.Today => UiText.Translate("Today"),
        DaySection.Yesterday => UiText.Translate("Yesterday"),
        DaySection.ThisWeek => UiText.Translate("This week"),
        _ => UiText.Translate("Older"),
    };
}
