using System.Text.RegularExpressions;
using BetterClipboard.Core.Diagnostics;

namespace BetterClipboard.Core.Tests;

public sealed class PasteTimelineTests
{
    [Fact]
    public void Text_NamesEachStage_AndWhatHappenedToTheKeys()
    {
        var paste = new PasteTimeline();
        paste.Mark("search");
        paste.Mark("sent");
        Assert.Equal("N ms (search N ms, sent N ms)", Text(paste));

        paste.ControlHeld = TimeSpan.FromMilliseconds(27);
        paste.KeysHeldBack = 3;
        Assert.Equal("N ms (search N ms, sent N ms); Ctrl held N ms, released before the window took the keys; N keys typed meanwhile went in after it", Text(paste));

        paste.ControlHeldUntilTaken = true;
        Assert.EndsWith("Ctrl held N ms; N keys typed meanwhile went in after it", Text(paste), StringComparison.Ordinal);
    }

    private static string Text(PasteTimeline paste) => Regex.Replace(paste.ToString(), @"\d+", "N");
}
