using BetterClipboard.Core.Cli;

namespace BetterClipboard.Core.Tests;

public sealed class CliOutputTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Content_IsVerbatim_MessagesAreLines()
    {
        var content = new CliResponse { Ok = true, Content = new CliContent { Format = "text", MediaType = "text/plain", Text = "a\nb" } };
        Assert.Equal("a\nb", CliOutput.Render(CliCommands.Get, content, Now));
        Assert.Equal("x", CliOutput.Render(CliCommands.Wait, new CliResponse { Ok = true, Item = new CliItem { Id = 1, Preview = "p", Text = "x" } }, Now));

        Assert.Equal("Pinned item 5.\n", CliOutput.Render(CliCommands.Pin, new CliResponse { Ok = true, Message = "Pinned item 5." }, Now));
        Assert.Equal(string.Empty, CliOutput.Render(CliCommands.Put, new CliResponse { Ok = true }, Now));
    }

    [Fact]
    public void Table_And_Matches()
    {
        var items = new[]
        {
            new CliItem { Id = 12, Kind = "text", Preview = "BC-TEST first\nsecond", Pinned = true, Source = "Notepad", LastUsed = Now.AddMinutes(-3) },
            new CliItem { Id = 9, Kind = "link", Preview = "https://example.com", LastUsed = Now.AddHours(-2) },
        };
        var lines = CliOutput.Render(CliCommands.List, new CliResponse { Ok = true, Items = items }, Now).Split('\n');
        Assert.Equal(3, lines.Length); // two rows + the empty string after the final newline
        Assert.StartsWith("    12*  text", lines[0], StringComparison.Ordinal);
        Assert.Contains("Notepad", lines[0], StringComparison.Ordinal);
        Assert.EndsWith("BC-TEST first ↵", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("      9  link", lines[1], StringComparison.Ordinal);
        Assert.Equal(string.Empty, lines[2]);

        var grep = new CliResponse { Ok = true, Items = [new CliItem { Id = 7, Matches = [new CliMatch(3, "ERROR: x"), new CliMatch(9, "ERROR: y")] }] };
        Assert.Equal("7:3: ERROR: x\n7:9: ERROR: y\n", CliOutput.Render(CliCommands.Grep, grep, Now));

        var status = CliOutput.Render(CliCommands.Status, new CliResponse { Ok = true, Status = new CliStatus { Version = "0.2.0", Items = 3, TotalBytes = 2048 } }, Now);
        Assert.StartsWith("BetterClipboard 0.2.0 (protocol v1)\n", status, StringComparison.Ordinal);
        Assert.EndsWith("\n", status, StringComparison.Ordinal);
        Assert.DoesNotContain("Forgotten", status, StringComparison.Ordinal);
        var withForgotten = CliOutput.Render(CliCommands.Status, new CliResponse { Ok = true, Status = new CliStatus { Version = "0.2.0", Forgotten = 2 } }, Now);
        Assert.Contains("Forgotten: 2 items never recorded", withForgotten, StringComparison.Ordinal);
    }

    [Fact]
    public void Table_SizesAndGroupMarks()
    {
        var items = new[]
        {
            new CliItem { Id = 40, Kind = "image", SizeBytes = 37 * 1024 * 1024, Pinned = true, Groups = 1, Preview = "BC-TEST shot", LastUsed = Now },
            new CliItem { Id = 7, Kind = "text", SizeBytes = 900, Groups = 2, Preview = "BC-TEST text", LastUsed = Now },
            new CliItem { Id = 3, Kind = "text", SizeBytes = 2048, Preview = "BC-TEST plain", LastUsed = Now },
        };
        var lines = CliOutput.Render(CliCommands.List, new CliResponse { Ok = true, Items = items }, Now, showSizes: true).Split('\n');
        Assert.StartsWith("   40*+  image         37 MB ", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("     7+  text          900 B ", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("      3  text           2 KB ", lines[2], StringComparison.Ordinal);
        Assert.StartsWith("     7+  text      just now", CliOutput.Render(CliCommands.List, new CliResponse { Ok = true, Items = [items[1]] }, Now), StringComparison.Ordinal);
    }

    [Fact]
    public void Table_ShowsTitles_AndGroups()
    {
        var items = new[] { new CliItem { Id = 7, Kind = "text", Title = "Invoice March", Preview = "\n  Dear Sir\nor Madam", LastUsed = Now } };
        Assert.EndsWith(" [Invoice March] Dear Sir ↵\n", CliOutput.Render(CliCommands.List, new CliResponse { Ok = true, Items = items }, Now), StringComparison.Ordinal);

        var grep = new CliResponse { Ok = true, Items = [new CliItem { Id = 7, Matches = [new CliMatch(0, "Invoice March", Title: true), new CliMatch(2, "an invoice")] }] };
        Assert.Equal("7:title: Invoice March\n7:2: an invoice\n", CliOutput.Render(CliCommands.Grep, grep, Now));

        var groups = new CliResponse { Ok = true, Groups = [new CliGroup(1, "Work", 1200), new CliGroup(12, "To read", 1)] };
        Assert.Equal("      1  1,200 items  Work\n     12  1 item       To read\n", CliOutput.Render(CliCommands.Groups, groups, Now));
    }

    [Theory]
    [InlineData(0, 0, 0, false, "No items.")]
    [InlineData(40, 0, 30, false, "No items after the first 30.")]
    [InlineData(0, 1, 1, false, "1 item, no more.")]
    [InlineData(0, 3, 3, false, "3 items, no more.")]
    [InlineData(0, 20, 1234, true, "Items 1 to 20 of 1,234; the next ones: --offset 20")]
    [InlineData(20, 1, 1234, true, "Item 21 of 1,234; the next ones: --offset 21")]
    [InlineData(1220, 14, 1234, false, "Items 1,221 to 1,234 of 1,234, no more.")]
    [InlineData(0, 20, null, true, "Items 1 to 20; the next ones: --offset 20")]
    public void Place_SaysWhetherMoreFollow(int offset, int count, int? total, bool more, string expected) =>
        Assert.Equal(expected, CliOutput.Place("item", offset, count, total, more));

    [Fact]
    public void Status_ShowsTheBudget()
    {
        var budget = new CliBudget
        {
            UsedBytes = 15_783_867_597, BudgetBytes = 16L << 30, PercentUsed = 91.9, CountedItems = 3214,
            ProtectedItems = 12, ProtectedBytes = 300L << 20, KeepDays = 1, LargestItemBytes = 39_007_028, DatabaseBytes = 19_541_812_019,
        };
        var status = CliOutput.Render(CliCommands.Status, new CliResponse { Ok = true, Status = new CliStatus { Version = "0.2.12", Budget = budget } }, Now);
        Assert.Contains("Budget:   14.7 GB of 16 GB used (91.9 %); once full, pictures and files are removed first, oldest first, then text\n", status, StringComparison.Ordinal);
        Assert.Contains("Counted:  3,214 items, removed after 1 day unused; 12 pinned or grouped items (300 MB) not counted\n", status, StringComparison.Ordinal);
        Assert.Contains("Largest:  37.2 MB (bclip list --sort size)\n", status, StringComparison.Ordinal);
        Assert.Contains("On disk:  18.2 GB (the history file, with its search index and thumbnails)\n", status, StringComparison.Ordinal);

        var unlimited = CliOutput.Render(CliCommands.Status, new CliResponse { Ok = true, Status = new CliStatus { Version = "0.2.12", Budget = new CliBudget { UsedBytes = 2048, CountedItems = 1, ProtectedItems = 1, ProtectedBytes = 10 } } }, Now);
        Assert.Contains("Budget:   none (2 KB stored)\n", unlimited, StringComparison.Ordinal);
        Assert.Contains("Counted:  1 item, kept until a limit removes them; 1 pinned or grouped item (10 B) not counted\n", unlimited, StringComparison.Ordinal);
    }

    [Fact]
    public void Table_ShowsPathForPathTexts()
    {
        var items = new[]
        {
            new CliItem { Id = 3, Kind = "text", Paths = 1, Preview = @"C:\BC-TEST\a.txt", LastUsed = Now },
            new CliItem { Id = 2, Kind = "files", Preview = "a.txt", LastUsed = Now },
        };
        var lines = CliOutput.Render(CliCommands.List, new CliResponse { Ok = true, Items = items }, Now).Split('\n');
        Assert.StartsWith("      3  path ", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("      2  files ", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ExitCodes_FollowGrep()
    {
        Assert.Equal(CliExitCodes.Ok, CliExitCodes.For(new CliResponse { Ok = true }));
        Assert.Equal(CliExitCodes.NothingFound, CliExitCodes.For(CliResponse.Fail(CliErrorCodes.NotFound, "none")));
        Assert.Equal(CliExitCodes.NothingFound, CliExitCodes.For(CliResponse.Fail(CliErrorCodes.Timeout, "late")));
        Assert.Equal(CliExitCodes.Usage, CliExitCodes.For(CliResponse.Fail(CliErrorCodes.BadRequest, "bad")));
        Assert.Equal(CliExitCodes.Error, CliExitCodes.For(CliResponse.Fail(CliErrorCodes.ClipboardBusy, "busy")));
        Assert.Equal(CliExitCodes.Unavailable, CliExitCodes.For(CliResponse.Fail(CliErrorCodes.Unavailable, "off")));
        Assert.Equal(CliExitCodes.Unavailable, CliExitCodes.For(CliResponse.Fail(CliErrorCodes.Paused, "paused")));
        Assert.Equal("1.5 KB", CliOutput.FormatBytes(1536));
    }
}
