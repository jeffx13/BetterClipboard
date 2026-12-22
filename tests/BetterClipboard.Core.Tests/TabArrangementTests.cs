using System.Text.RegularExpressions;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class TabArrangementTests : IDisposable
{
    private static readonly string[] Defaults =
        ["All", "Pinned", "Text", "Images", "Links", "Files", "ShareX", "Snipping", "NotepadPlusPlus", "Run", "PowerShell", "Cmd", "ClaudeCode", "Codex", "Everything"];

    private readonly TempDirectory temp = TestData.NewTempDirectory();

    public void Dispose() => temp.Dispose();

    public static TheoryData<string> ShownPatterns => new()
    {
        "111111111111111",
        "111111000000000",
        "101010100101010",
        "110000111110011",
        "100000000000001",
    };

    [Fact]
    public void Arrange_WithoutAStoredOrder_IsTheDefault()
    {
        Assert.Equal(Defaults, TabArrangement.Arrange(Defaults, null));
        Assert.Equal(Defaults, TabArrangement.Arrange(Defaults, []));
    }

    [Fact]
    public void Arrange_KeepsAFullStoredOrder()
    {
        string[] stored = ["All", "Files", "Pinned", "Codex", "Text", "Images", "Links", "ShareX", "Snipping", "NotepadPlusPlus", "Run", "PowerShell", "Cmd", "ClaudeCode", "Everything"];
        Assert.Equal(stored, TabArrangement.Arrange(Defaults, stored));
    }

    [Fact]
    public void Arrange_PutsAMissingTabAfterItsDefaultPredecessor()
    {
        // Stored by a version without the Snipping, Notepad++ and Everything tabs, Files moved to the front.
        string[] stored = ["All", "Files", "Pinned", "Text", "Images", "Links", "ShareX", "Run", "PowerShell", "Cmd", "ClaudeCode", "Codex"];

        var arranged = TabArrangement.Arrange(Defaults, stored);

        Assert.Equal(["All", "Files", "Pinned", "Text", "Images", "Links", "ShareX", "Snipping", "NotepadPlusPlus", "Run", "PowerShell", "Cmd", "ClaudeCode", "Codex", "Everything"], arranged);
    }

    [Fact]
    public void Arrange_CompletesAPartialOrder()
    {
        var arranged = TabArrangement.Arrange(Defaults, ["Codex", "Pinned"]).ToList();

        Assert.Equal(Defaults.Length, arranged.Count);
        Assert.Equal(Defaults.Length, arranged.Distinct().Count());
        Assert.Equal("All", arranged[0]);

        // Text..Files follow Pinned (their default predecessor chain); Everything follows Codex.
        Assert.Equal(arranged.IndexOf("Pinned") + 1, arranged.IndexOf("Text"));
        Assert.Equal(arranged.IndexOf("Codex") + 1, arranged.IndexOf("Everything"));
        Assert.True(arranged.IndexOf("Codex") < arranged.IndexOf("Pinned"));
    }

    [Fact]
    public void Arrange_ReadsStoredNamesLeniently()
    {
        string?[] stored = ["all", " pinned ", "PINNED", "Bogus", null, "", "3", "Pinned, Text", "TEXT"];

        var arranged = TabArrangement.Arrange(Defaults, stored!);

        Assert.Equal(Defaults, arranged);
    }

    [Fact]
    public void Arrange_KeepsAllFirst()
    {
        Assert.Equal("All", TabArrangement.Arrange(Defaults, ["Pinned", "Text", "All", "Images"])[0]);
        Assert.Equal("All", TabArrangement.Arrange(Defaults, ["Codex", "Files"])[0]);

        // The others keep the stored order behind it.
        Assert.Equal(["All", "Text", "Pinned"], TabArrangement.Arrange(["All", "Pinned", "Text"], ["Text", "Pinned", "All"]));
    }

    [Fact]
    public void Move_OnePlaceEitherWay()
    {
        Assert.Equal(["All", "Text", "Pinned", "Images"], TabArrangement.Move(["All", "Pinned", "Text", "Images"], "Pinned", toRight: true, AllShown));
        Assert.Equal(["All", "Pinned", "Images", "Text"], TabArrangement.Move(["All", "Pinned", "Text", "Images"], "Images", toRight: false, AllShown));
    }

    [Fact]
    public void Move_SkipsTabsThatDoNotShow_AndLeavesThemInPlace()
    {
        string[] order = ["All", "Links", "Files", "ShareX", "Snipping", "Run", "PowerShell"];
        bool Shown(string tab) => tab is not ("ShareX" or "Snipping");

        // Run left: before Files, past the two that do not show; they stay after Files.
        Assert.Equal(["All", "Links", "Run", "Files", "ShareX", "Snipping", "PowerShell"], TabArrangement.Move(order, "Run", toRight: false, Shown));

        // Files right: after Run, past the two that do not show; they stay before Run.
        Assert.Equal(["All", "Links", "ShareX", "Snipping", "Run", "Files", "PowerShell"], TabArrangement.Move(order, "Files", toRight: true, Shown));
    }

    [Fact]
    public void Move_NothingPassesAll()
    {
        string[] order = ["All", "Pinned", "Text"];
        Assert.False(TabArrangement.CanMove(order, "Pinned", toRight: false, AllShown));
        Assert.Same(order, TabArrangement.Move(order, "Pinned", toRight: false, AllShown));

        // Pinned hidden: Text is now the first shown tab after All.
        Assert.False(TabArrangement.CanMove(order, "Text", toRight: false, tab => tab != "Pinned"));
    }

    [Fact]
    public void Move_AllNeverMoves()
    {
        string[] order = ["All", "Pinned", "Text"];
        Assert.False(TabArrangement.CanMove(order, "All", toRight: true, AllShown));
        Assert.False(TabArrangement.CanMove(order, "all", toRight: true, AllShown));
        Assert.False(TabArrangement.CanMove(order, "All", toRight: false, AllShown));
        Assert.Same(order, TabArrangement.Move(order, "All", toRight: true, AllShown));
    }

    [Fact]
    public void Move_LastShownTabStays()
    {
        string[] order = ["All", "Pinned", "Text", "Everything"];
        Assert.False(TabArrangement.CanMove(order, "Everything", toRight: true, AllShown));
        Assert.False(TabArrangement.CanMove(order, "Text", toRight: true, tab => tab != "Everything"));
        Assert.True(TabArrangement.CanMove(order, "Text", toRight: true, AllShown));
    }

    [Fact]
    public void Move_UnknownTab_ChangesNothing()
    {
        string[] order = ["All", "Pinned", "Text"];
        Assert.False(TabArrangement.CanMove(order, "Bogus", toRight: true, AllShown));
        Assert.Same(order, TabArrangement.Move(order, "Bogus", toRight: false, AllShown));
    }

    [Fact]
    public void Move_RightThenLeft_IsTheOriginalOrder()
    {
        bool Shown(string tab) => tab is not ("ShareX" or "Snipping" or "Everything");
        foreach (var tab in Defaults.Where(t => t != "All" && Shown(t)))
        {
            if (!TabArrangement.CanMove(Defaults, tab, toRight: true, Shown))
            {
                continue;
            }

            var moved = TabArrangement.Move(Defaults, tab, toRight: true, Shown);
            var back = TabArrangement.Move(moved, tab, toRight: false, Shown);

            // The tab is back right after its old left neighbor; tabs that do not show may have shifted past it.
            Assert.Equal(Defaults.Where(Shown), back.Where(Shown));
        }
    }

    [Theory]
    [MemberData(nameof(ShownPatterns))]
    public void Move_AgreesWithCanMove_AndMovesOneShownPlace(string pattern)
    {
        var shown = Defaults.Where((_, i) => pattern[i] == '1').ToHashSet();
        bool Shown(string tab) => shown.Contains(tab);

        foreach (var tab in Defaults)
        {
            foreach (bool toRight in new[] { false, true })
            {
                bool can = TabArrangement.CanMove(Defaults, tab, toRight, Shown);
                var moved = TabArrangement.Move(Defaults, tab, toRight, Shown);
                Assert.Equal(can, !ReferenceEquals(moved, Defaults));
                Assert.Equal(Defaults.Order(), moved.Order());
                Assert.Equal(Defaults.Where(t => t != tab), moved.Where(t => t != tab));
                Assert.Equal("All", moved[0]);
                if (can && Shown(tab))
                {
                    var before = Defaults.Where(Shown).ToList();
                    var after = moved.Where(Shown).ToList();
                    Assert.Equal(before.IndexOf(tab) + (toRight ? 1 : -1), after.IndexOf(tab));
                }
            }
        }
    }

    [Fact]
    public void ToStored_EmptyForTheDefault_WholeOtherwise()
    {
        Assert.Empty(TabArrangement.ToStored(Defaults, Defaults));
        Assert.Empty(TabArrangement.ToStored(Defaults.Select(t => t.ToLowerInvariant()).ToArray(), Defaults));

        var moved = TabArrangement.Move(Defaults, "Files", toRight: false, AllShown);
        Assert.Equal(moved, TabArrangement.ToStored(moved, Defaults));

        // Moved back: the default again, stored empty.
        Assert.Empty(TabArrangement.ToStored(TabArrangement.Move(moved, "Files", toRight: true, AllShown), Defaults));
    }

    private static bool AllShown(string tab) => true;
}
