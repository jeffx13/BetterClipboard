using BetterClipboard.Core.Settings;
using BetterClipboard.Windows.Input;

namespace BetterClipboard.Windows.Tests;

public sealed class PanelPlacementTests
{
    private static readonly ScreenRect Work = new(0, 0, 1920, 1032);
    private static readonly ScreenRect Caret = new(2500, 400, 2502, 420);

    [Theory]
    [InlineData(FlyoutPlacement.NearCaret, false, 2500, 420)]
    [InlineData(FlyoutPlacement.NearCursor, false, -500, 300)]
    [InlineData(FlyoutPlacement.CenterScreen, false, -500, 300)]
    [InlineData(FlyoutPlacement.CenterScreen, true, 0, 0)]
    public void Screen_IsTheOneOfTheCaretTheMouseOrTheMainOne(FlyoutPlacement placement, bool mainScreen, int x, int y) =>
        Assert.Equal(new ScreenPoint(x, y), FlyoutPositioner.ChooseScreen(placement, mainScreen, Context(Caret, -500, 300)));

    [Fact]
    public void Screen_IsTheMousesWithoutACaret() =>
        Assert.Equal(new ScreenPoint(-500, 300), FlyoutPositioner.ChooseScreen(FlyoutPlacement.NearCaret, false, Context(null, -500, 300)));

    [Fact]
    public void NextToTheCaret_IsBelowIt_OrAboveWhereThatIsNoRoom()
    {
        Assert.Equal(new ScreenRect(484, 328, 884, 888), Place(FlyoutPlacement.NearCaret, Context(new ScreenRect(500, 300, 502, 320))));
        Assert.Equal(new ScreenRect(484, 332, 884, 892), Place(FlyoutPlacement.NearCaret, Context(new ScreenRect(500, 900, 502, 920))));
        Assert.Equal(new ScreenRect(1520, 432, 1920, 992), Place(FlyoutPlacement.NearCaret, Context(new ScreenRect(1900, 1000, 1902, 1020))));
        Assert.Equal(new ScreenRect(84, 109, 484, 669), Place(FlyoutPlacement.NearCaret, Context(null, 100, 100)));
    }

    [Fact]
    public void Centered_IsInTheMiddleOfItsScreen()
    {
        Assert.Equal(new ScreenRect(760, 236, 1160, 796), Place(FlyoutPlacement.CenterScreen, Context(null)));
        Assert.Equal(new ScreenRect(-1160, 242, -760, 802), Place(FlyoutPlacement.CenterScreen, Context(null), new ScreenRect(-1920, 6, 0, 1038)));
    }

    /// <summary>The Settings window opens where it was closed, also with another scaling and without the screen it was on.</summary>
    [Fact]
    public void Framed_IsWhereItWas_AndOnAScreen()
    {
        var place = new WindowPlace(500, 400, 700, 500);
        Assert.Equal(new ScreenRect(150, 150, 850, 650), FlyoutPositioner.Framed(place, Work, 1));
        Assert.Equal(new ScreenRect(-12, 25, 1038, 775), FlyoutPositioner.Framed(place, Work, 1.5));
        Assert.Equal(new ScreenRect(1228, 0, 1928, 500), FlyoutPositioner.Framed(place with { CenterX = 4000, CenterY = -90 }, Work, 1));
        Assert.Equal(new ScreenRect(-8, 0, 1928, 1040), FlyoutPositioner.Framed(new WindowPlace(960, 516, 3000, 2000), Work, 1));
    }

    [Theory]
    [InlineData(FlyoutPlacement.CenterScreen)]
    [InlineData(FlyoutPlacement.NearCaret)]
    public void ASmallScreen_IsFilled(FlyoutPlacement placement)
    {
        var tiny = new ScreenRect(100, 50, 400, 450);
        Assert.Equal(tiny, Place(placement, Context(null, 110, 60), tiny));
    }

    /// <summary>Start on a screen of 2560 x 1600 at 150 %: in the middle, at the left, and too wide for anything beside it.</summary>
    [Fact]
    public void BesideStart_IsTheRoomierSide_AndNeverUnderIt()
    {
        var screen = new ScreenRect(0, 0, 2560, 1528);
        Assert.Equal(new ScreenRect(1916, 400, 2560, 1240), Beside(new ScreenRect(680, 400, 1880, 1510)));
        Assert.Equal(new ScreenRect(1254, 688, 2004, 1528), Beside(new ScreenRect(18, 900, 1218, 1510)));
        Assert.Equal(new ScreenRect(514, 400, 1264, 1240), Beside(new ScreenRect(1300, 400, 2500, 1510)));
        Assert.Null(Beside(new ScreenRect(480, 400, 2080, 1510)));

        ScreenRect? Beside(ScreenRect start) => FlyoutPositioner.Beside(start, screen, width: 750, height: 840, minWidth: 510, gap: 36);
    }

    /// <summary>The size is stored in units of the screen's scale: opening and closing the panel must not change it.</summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.25)]
    [InlineData(3.5)]
    public void Size_StaysTheSameAtEveryScale(double scale)
    {
        for (int size = AppSettings.MinFlyoutWidth; size <= 1300; size += 7)
        {
            var (width, height) = FlyoutSizing.ToPixels(size, size, scale);
            Assert.Equal((size, size), FlyoutSizing.ToDips(width, height, scale));
        }
    }

    [Fact]
    public void Size_HasLimits_AndIgnoresABrokenScale()
    {
        Assert.Equal((AppSettings.MinFlyoutWidth, AppSettings.MinFlyoutHeight), FlyoutSizing.ToDips(100, 100, 1));
        Assert.Equal((AppSettings.MaxFlyoutSize, AppSettings.MaxFlyoutSize), FlyoutSizing.ToDips(100_000, 100_000, 1));
        Assert.Equal((510, 480), FlyoutSizing.MinimumTrackSize(1.5));
        Assert.Equal((400, 560), FlyoutSizing.ToDips(400, 560, double.NaN));
        Assert.Equal((400, 560), FlyoutSizing.ToPixels(400, 560, 0));
    }

    [Fact]
    public void Monitor_OfAPointOnTheMainScreen_StartsAtZero()
    {
        var (work, scale) = MonitorLookup.FromPoint(default);
        Assert.InRange(scale, 1, 5);
        Assert.True(work.Width > 0 && work.Height > 0 && work.Left >= 0 && work.Top >= 0, $"{work}");
    }

    private static ScreenRect Place(FlyoutPlacement placement, ForegroundContext context, ScreenRect? work = null) =>
        FlyoutPositioner.Place(placement, context, work ?? Work, width: 400, height: 560, gap: 8);

    private static ForegroundContext Context(ScreenRect? caret, int cursorX = 0, int cursorY = 0) => new(0x1234, 42, caret, new ScreenPoint(cursorX, cursorY));
}
