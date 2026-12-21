using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

public sealed class DayHeadingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 0, 30, 0, TimeSpan.FromHours(8));

    private static DateTimeOffset Ago(int days, int hour = 12) => new DateTimeOffset(2026, 12, 21, hour, 0, 0, TimeSpan.FromHours(8)).AddDays(-days);

    [Theory]
    [InlineData(0, 12, DaySection.Today)]
    [InlineData(0, 0, DaySection.Today)]
    [InlineData(1, 12, DaySection.Yesterday)]
    [InlineData(1, 23, DaySection.Yesterday)]
    [InlineData(2, 12, DaySection.ThisWeek)]
    [InlineData(8, 12, DaySection.ThisWeek)]
    [InlineData(9, 12, DaySection.Older)]
    [InlineData(400, 12, DaySection.Older)]
    [InlineData(-3, 12, DaySection.Today)]
    public void SectionFollowsTheCalendarDay(int daysAgo, int hour, DaySection expected) =>
        Assert.Equal(expected, DayHeadings.SectionOf(Ago(daysAgo, hour), pinned: false, pinnedFirst: true, Now));

    [Fact]
    public void ATimeInAnotherOffsetIsPlacedByTheLocalClock() =>
        Assert.Equal(DaySection.Today, DayHeadings.SectionOf(new DateTimeOffset(2026, 12, 20, 17, 0, 0, TimeSpan.Zero), false, true, Now));

    [Theory]
    [InlineData(true, DaySection.Pinned)]
    [InlineData(false, DaySection.Older)]
    public void PinnedIsASectionOnlyWhilePinnedCardsAreFirst(bool pinnedFirst, DaySection expected) =>
        Assert.Equal(expected, DayHeadings.SectionOf(Ago(30), pinned: true, pinnedFirst, Now));

    [Fact]
    public void OnlyTheFirstCardOfASectionStartsIt()
    {
        var cards = new List<(bool, DateTimeOffset)>
        {
            (true, Ago(40)), (true, Ago(5)), (false, Ago(0, 1)), (false, Ago(0, 0)), (false, Ago(1)), (false, Ago(3)), (false, Ago(4)), (false, Ago(20)), (false, Ago(21)),
        };
        Assert.Equal(
            [DaySection.Pinned, null, DaySection.Today, null, DaySection.Yesterday, DaySection.ThisWeek, null, DaySection.Older, null],
            DayHeadings.FirstOfSections(cards, pinnedFirst: true, Now));
    }

    [Fact]
    public void WithoutPinnedOnTopPinnedCardsAreSectionedByTime()
    {
        var cards = new List<(bool, DateTimeOffset)> { (true, Ago(0, 1)), (false, Ago(2)), (true, Ago(30)) };
        Assert.Equal([DaySection.Today, DaySection.ThisWeek, DaySection.Older], DayHeadings.FirstOfSections(cards, pinnedFirst: false, Now));
    }

    [Fact]
    public void ARepeatedSectionIsHeadedAgainAndAnEmptyListHasNone()
    {
        var cards = new List<(bool, DateTimeOffset)> { (false, Ago(0)), (false, Ago(30)), (false, Ago(0, 3)) };
        Assert.Equal([DaySection.Today, DaySection.Older, DaySection.Today], DayHeadings.FirstOfSections(cards, true, Now));
        Assert.Empty(DayHeadings.FirstOfSections([], true, Now));
    }
}
