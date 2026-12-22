using System.Globalization;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Everything;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Shells;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class PresentationTests
{
    private const long GB = 1L << 30;
    private static readonly DateTimeOffset Now = new(2026, 9, 25, 15, 30, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(-5, "just now")]
    [InlineData(0, "just now")]
    [InlineData(3, "3 min ago")]
    [InlineData(59, "59 min ago")]
    [InlineData(150, "2 h ago")]
    [InlineData(60 * 20, "Yesterday 19:30")]
    [InlineData(60 * 24 * 3, "Tue 15:30")]
    [InlineData(60 * 24 * 40, "16 Aug")]
    [InlineData(60 * 24 * 400, "21 Aug 2025")]
    public void RelativeTime(int minutesAgo, string expected) =>
        Assert.Equal(expected, RelativeTimeFormatter.Format(Now.AddMinutes(-minutesAgo), Now, TimeZoneInfo.Utc, CultureInfo.InvariantCulture));

    [Fact]
    public void Caption_SaysWhereWhenAndWhat()
    {
        var entry = new ClipEntry { SourceAppName = "Notepad", SourceTitle = "todo.txt", LastUsedUtc = Now.AddMinutes(-5) };

        Assert.Equal("Notepad · todo.txt · 5 min ago", CardCaption.For(entry, null, Now));
        Assert.Equal("Notepad · todo.txt · just now", CardCaption.For(entry, Now, Now));
        Assert.Equal("5 min ago · edited 2 min ago", CardCaption.For(new ClipEntry { LastUsedUtc = entry.LastUsedUtc, EditedUtc = Now.AddMinutes(-2) }, null, Now));
        Assert.Equal("5 min ago · 1920 × 1080", CardCaption.For(
            new ClipEntry { Kind = ClipKind.Image, ImageWidth = 1920, ImageHeight = 1080, LastUsedUtc = entry.LastUsedUtc }, null, Now));
        Assert.Equal("5 min ago · 3 files", CardCaption.For(
            new ClipEntry { Kind = ClipKind.Files, Preview = "a\nb\nc", LastUsedUtc = entry.LastUsedUtc }, null, Now));
        Assert.Equal("5 min ago", CardCaption.For(new ClipEntry { Kind = ClipKind.Files, Preview = "a", LastUsedUtc = entry.LastUsedUtc }, null, Now));
    }

    [Fact]
    public void Caption_OfAnotherAppsItem()
    {
        var pick = new EverythingPick(@"C:\a.txt", IsFolder: false, RunCount: 4, LastOpened: Now.AddMinutes(-5));
        Assert.Equal("Everything · 5 min ago · opened 4 times", CardCaption.For(pick, Now));
        Assert.Equal("Everything · opened once", CardCaption.For(pick with { RunCount = 1, LastOpened = null }, Now));

        var command = new ShellCommand(ShellKind.Cmd, "dir", 2, null, ShellSources.CmdName);
        Assert.Equal("Command Prompt · typed 2 times", CardCaption.For(command, Now));
    }

    [Theory]
    [InlineData("a", 1)]
    [InlineData("a\nb\nc", 3)]
    public void FileCount_ComesFromTheStoredNames(string preview, int expected) => Assert.Equal(expected, ContentClassifier.FileCountOf(preview));

    [Fact]
    public void FileCount_AddsTheOnesOnlyCounted()
    {
        var files = Enumerable.Range(1, ContentClassifier.PreviewMaxFiles + 3).Select(i => $@"C:\file{i}.txt").ToArray();
        Assert.Equal(files.Length, ContentClassifier.FileCountOf(ContentClassifier.DescribeFiles(files)));
    }

    [Fact]
    public void Room_IsToldInWords()
    {
        Assert.Equal("3 GB used by 12 items. Pinned and grouped items are never removed.",
            HistoryLimitsText.Used(new RetentionStats(10, 3 * GB, 2, 0, 0, 0)));
        Assert.Equal("Clipboard history is nearly full", HistoryLimitsText.NotificationTitle(new HistoryBudgetWarning(IsFull: false, 16 * GB)));
        Assert.Equal("Clipboard history is full", HistoryLimitsText.NotificationTitle(new HistoryBudgetWarning(IsFull: true, 16 * GB)));
        Assert.StartsWith("Its 16 GB are used up,", HistoryLimitsText.NotificationText(new HistoryBudgetWarning(IsFull: true, 16 * GB)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public void Foo()\n{\n    Bar();\n}")]
    [InlineData("{\n  \"a\": 1,\n  \"b\": 2\n}")]
    [InlineData("{\n  \"cut\": [\n    1,\n    2\n  ],\n  \"off\": \"in the mid")]
    [InlineData("[{\"id\":1,\"name\":\"cut off\"},{\"id\":2,\"na")]
    [InlineData("SELECT *\nFROM clips\nWHERE id = 1;")]
    [InlineData("SELECT customer, sum(total) AS spent\nFROM orders\nWHERE placed_on >= '2026-01-01'\nGROUP BY customer")]
    [InlineData("var x = 42;")]
    [InlineData("if (ready) {")]
    [InlineData("def twice(x):\n    return x + x")]
    [InlineData("for i in range(3):\n    print(i)")]
    [InlineData("const twice = x => {\n  return x + x\n}")]
    [InlineData("<div class=\"card\">\n  <p>Hello</p>\n</div>")]
    [InlineData("<config>\n  <item name=\"cut\">\n    <value>off")]
    [InlineData("body {\n  color: red;\n}")]
    [InlineData("git add .\ngit commit -m \"Fix\"\ngit push")]
    [InlineData("Get-ChildItem -Recurse | Select-Object Name")]
    [InlineData("#!/bin/bash\necho hello")]
    [InlineData("name: ci\non: push\njobs:\n  build:\n    runs-on: windows-latest")]
    [InlineData("System.IO.IOException: The file is in use.\n   at Garden.Plan.Save(String path) in Plan.cs:line 12\n   at Garden.Program.Main()")]
    public void Code_IsRecognized(string text) => Assert.True(CodeHeuristics.LooksLikeCode(text));

    [Theory]
    [InlineData("")]
    [InlineData("Hello there, how are you?")]
    [InlineData("Meeting notes\nWe agreed to ship on Friday\nEveryone happy")]
    [InlineData("Kind regards,\nAlex Morgan\nGarden planning, Northwind")]
    [InlineData("Hi Anna,\n\nthanks for the pictures!\n\nBest,\nSam")]
    [InlineData("milk,\neggs,\nbread")]
    [InlineData("- milk\n- eggs\n- bread")]
    [InlineData("1. Wake up\n2. Water the plants")]
    [InlineData("Name: Alex Morgan\nPhone: 555 0100\nEmail: alex@example.com\nCity: Boston")]
    [InlineData("Monday: rain\nTuesday: sun\nWednesday: rain\nThursday: sun\nFriday: snow")]
    [InlineData("find the keys\nmake dinner\nsource new boots")]
    [InlineData("Select the best photos\nGroup by year\nOrder by date")]
    [InlineData("Import duties\nPrivate sale\nPublic holidays\nClass of 2026")]
    [InlineData("Chapter 1\n    An indented first line of a paragraph\nand the next line of it.")]
    [InlineData("let me know if that works")]
    [InlineData("<3 thank you")]
    [InlineData("#gardening #spring")]
    [InlineData("明天下午三点开会，\n请带上报告，\n谢谢")]
    public void Prose_IsNotTakenForCode(string text) => Assert.False(CodeHeuristics.LooksLikeCode(text));
}
