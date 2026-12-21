using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

public sealed class FloatLayoutTests
{
    private static readonly FloatRect Work = new(0, 0, 1920, 1040);

    [Theory]
    [InlineData(3840, 1080, 1.0, 960, 270)]
    [InlineData(400, 300, 1.0, 400, 300)]
    [InlineData(16, 16, 1.0, 96, 64)]
    [InlineData(16, 16, 2.0, 192, 128)]
    public void PictureSize_FitsHalfTheWorkArea_NeverEnlarged_NeverBelowTheMinimum(int imageWidth, int imageHeight, double scale, int width, int height) =>
        Assert.Equal((width, height), FloatLayout.PictureSize(imageWidth, imageHeight, Work, scale));

    [Theory]
    [InlineData(300, 120, 300, 120)]
    [InlineData(5000, 9000, 768, 624)]
    [InlineData(10, 10, 96, 64)]
    public void TextSize_FollowsContent_UpToItsMaximum(double contentWidth, double contentHeight, int width, int height) =>
        Assert.Equal((width, height), FloatLayout.TextSize(contentWidth, contentHeight, Work, 1.0));

    [Fact]
    public void TextSize_NeverExceedsTheWorkArea() =>
        Assert.Equal((80, 50), FloatLayout.TextSize(500, 500, new FloatRect(0, 0, 80, 50), 1.0));

    [Fact]
    public void Zoom_IsClamped_AndStepsByTenPercent()
    {
        Assert.Equal(FloatLayout.MaxZoom, FloatLayout.ClampZoom(1000));
        Assert.Equal(FloatLayout.MinZoom, FloatLayout.ClampZoom(0));
        Assert.Equal(1, FloatLayout.ClampZoom(double.NaN));
        Assert.Equal(1.1, FloatLayout.ZoomStep(1, 120), 6);
        Assert.Equal(1 / 1.1, FloatLayout.ZoomStep(1, -120), 6);
        Assert.Equal(FloatLayout.MaxZoom, FloatLayout.ZoomStep(19.9, 1200));
    }

    [Fact]
    public void ZoomAround_KeepsThePointerPointFixed()
    {
        double offset = -50, oldZoom = 2, newZoom = 3, pointer = 120;

        double after = FloatLayout.ZoomAround(offset, oldZoom, newZoom, pointer);

        Assert.Equal((pointer - offset) / oldZoom, (pointer - after) / newZoom, 9);
    }

    [Theory]
    [InlineData(40, 2, 0)]
    [InlineData(-900, 2, -400)]
    [InlineData(-100, 2, -100)]
    [InlineData(-100, 0.5, 100)]
    [InlineData(0, 1, 0)]
    public void ConstrainOffset_CoversWhenLarger_CentersWhenSmaller(double offset, double zoom, double expected) =>
        Assert.Equal(expected, FloatLayout.ConstrainOffset(offset, 400, zoom));

    [Theory]
    [InlineData(100, 400, 512)]
    [InlineData(1500, 400, 1188)]
    [InlineData(100, 1700, 100)]
    public void Place_BesideThePanel_ThenLeftOfIt_ThenOverlapsIt(int panelLeft, int panelWidth, int left)
    {
        var placed = FloatLayout.Place(Work, new FloatRect(panelLeft, 100, panelWidth, 600), 300, 200, 0, 1.0);

        Assert.Equal(new FloatRect(left, 100, 300, 200), placed);
    }

    [Fact]
    public void Place_OversizeOnOffsetMonitor_FillsTheWorkArea()
    {
        var work = new FloatRect(-1920, 0, 1920, 1040);

        Assert.Equal(work, FloatLayout.Place(work, new FloatRect(-500, 100, 400, 600), 5000, 5000, 0, 1.0));
    }

    public static TheoryData<FloatRect, double> MixedMonitors => new()
    {
        { new FloatRect(-1440, -200, 1440, 880), 1.5 },
        { new FloatRect(0, 0, 1920, 1040), 1.0 },
        { new FloatRect(1920, 0, 3840, 2080), 2.0 },
    };

    [Theory]
    [MemberData(nameof(MixedMonitors))]
    public void Place_OnAnyMonitor_StaysInsideItsWorkArea(FloatRect work, double scale)
    {
        var (width, height) = FloatLayout.TextSize(5000, 9000, work, scale);
        var panels = new[]
        {
            new FloatRect(work.Left + 20, work.Top + 20, (int)(500 * scale), (int)(700 * scale)),
            new FloatRect(work.Right - (int)(500 * scale), work.Bottom - (int)(700 * scale), (int)(500 * scale), (int)(700 * scale)),
        };
        foreach (var panel in panels)
        {
            for (int open = 0; open < 12; open++)
            {
                var placed = FloatLayout.Place(work, panel, width, height, open, scale);

                Assert.True(placed.Left >= work.Left && placed.Top >= work.Top, $"{placed} starts outside {work}");
                Assert.True(placed.Right <= work.Right && placed.Bottom <= work.Bottom, $"{placed} ends outside {work}");
                Assert.Equal((width, height), (placed.Width, placed.Height));
            }
        }
    }

    [Theory]
    [InlineData(1.0, 12, 32)]
    [InlineData(1.5, 18, 48)]
    [InlineData(2.0, 24, 64)]
    public void Place_GapAndCascade_FollowTheMonitorsScale(double scale, int gap, int cascade)
    {
        var work = new FloatRect(1920, 0, 3840, 2080);
        var panel = new FloatRect(1920 + 100, 100, 400, 600);

        var first = FloatLayout.Place(work, panel, 300, 200, 0, scale);
        var second = FloatLayout.Place(work, panel, 300, 200, 1, scale);

        Assert.Equal(panel.Right + gap, first.Left);
        Assert.Equal(first.Left + cascade, second.Left);
        Assert.Equal(first.Top + cascade, second.Top);
        Assert.Equal(first, FloatLayout.Place(work, panel, 300, 200, 8, scale));
    }

    [Theory]
    [InlineData(1.0, 96, 64)]
    [InlineData(1.25, 120, 80)]
    [InlineData(2.0, 192, 128)]
    public void MinimumPixels_AreTheDipMinimumAtTheScale(double scale, int width, int height) =>
        Assert.Equal((width, height), FloatLayout.MinimumPixels(scale));

    [Fact]
    public void LimitText_CutsOnlyLongTexts_AndKeepsPairsWhole()
    {
        Assert.Equal(("short", false), FloatLayout.LimitText("short"));
        var exact = new string('a', FloatLayout.MaxTextChars);
        Assert.False(FloatLayout.LimitText(exact).Cut);

        var (shown, cut) = FloatLayout.LimitText(exact + "tail");
        Assert.True(cut);
        Assert.Equal(FloatLayout.MaxTextChars, shown.Length);

        var emoji = new string('a', FloatLayout.MaxTextChars - 1) + "\U0001F600tail";
        var (whole, emojiCut) = FloatLayout.LimitText(emoji);
        Assert.True(emojiCut);
        Assert.Equal(FloatLayout.MaxTextChars - 1, whole.Length);
    }

    [Theory]
    [InlineData(8000, 6000, 0, 0, 1, 0)]
    [InlineData(8000, 6000, 1000, 800, 1, 1024)]
    [InlineData(8000, 6000, 1000, 800, 2, 2048)]
    [InlineData(8000, 6000, 1000, 800, 20, 8000)]
    [InlineData(300, 200, 1000, 800, 1, 300)]
    [InlineData(8000, 6000, 100, 100, 0.1, 128)]
    public void DecodeWidth_FollowsTheShownSize_AndTheZoom(int imageWidth, int imageHeight, double viewportWidth, double viewportHeight, double zoom, int expected) =>
        Assert.Equal(expected, FloatLayout.DecodeWidth(imageWidth, imageHeight, viewportWidth, viewportHeight, zoom));
}
