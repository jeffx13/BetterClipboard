using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

public sealed class DayHeadingsTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("+8", TimeSpan.FromHours(8), null, null);
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 0, 30, 0, TimeSpan.FromHours(8));

    [Theory]
    [InlineData(0, 0, DaySection.Today)]
    [InlineData(0, 12, DaySection.Today)]
    [InlineData(1, 23, DaySection.Yesterday)]
    [InlineData(2, 12, DaySection.LastSevenDays)]
    [InlineData(7, 12, DaySection.LastSevenDays)]
    [InlineData(8, 12, DaySection.Older)]
    [InlineData(-3, 12, DaySection.Today)]
    public void Section_FollowsTheCalendarDay(int daysAgo, int hour, DaySection expected)
    {
        Assert.Equal(expected, SectionOf(Ago(daysAgo, hour)));
        Assert.Equal(expected, SectionOf(Ago(daysAgo, hour).ToUniversalTime()));
    }

    /// <summary>Clocks went back that night: with today's offset, the time would fall on the day before.</summary>
    [Fact]
    public void Section_KnowsTheClockOfThatDay()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        var justAfterMidnight = new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.FromHours(2));
        Assert.Equal(DaySection.Yesterday, DayHeadings.SectionOf(justAfterMidnight, false, true, new DateTimeOffset(2026, 10, 26, 9, 0, 0, TimeSpan.FromHours(1)), berlin));
    }

    [Fact]
    public void OnlyTheFirstItemOfASection_StartsIt()
    {
        (bool, DateTimeOffset)[] items = [(true, Ago(40)), (true, Ago(5)), (false, Ago(0, 1)), (false, Ago(0, 0)), (false, Ago(1)), (false, Ago(3)), (false, Ago(4)), (false, Ago(20))];

        Assert.Equal(
            [DaySection.Pinned, null, DaySection.Today, null, DaySection.Yesterday, DaySection.LastSevenDays, null, DaySection.Older],
            DayHeadings.FirstOfSections(items, pinnedFirst: true, Now, Zone));
        Assert.Equal(
            [DaySection.Older, DaySection.LastSevenDays, DaySection.Today],
            DayHeadings.FirstOfSections(items[..3], pinnedFirst: false, Now, Zone));
    }

    private static DaySection SectionOf(DateTimeOffset time) => DayHeadings.SectionOf(time, pinned: false, pinnedFirst: true, Now, Zone);

    private static DateTimeOffset Ago(int days, int hour = 12) => new DateTimeOffset(2026, 12, 21, hour, 0, 0, TimeSpan.FromHours(8)).AddDays(-days);
}
