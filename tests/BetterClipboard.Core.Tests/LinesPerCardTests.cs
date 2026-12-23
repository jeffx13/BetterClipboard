using System.Text;
using System.Text.Json;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Tests;

public sealed class LinesPerCardTests : IDisposable
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Bounds_HoldTogether()
    {
        Assert.True(ContentClassifier.PreviewMaxFiles >= AppSettings.MaxLinesPerCard);
        Assert.True(ContentClassifier.PreviewMaxChars >= AppSettings.MaxLinesPerCard * 400);
        Assert.True((ContentClassifier.PreviewMaxChars * 2) + 1 < ContentClassifier.SearchMaxChars);
        Assert.True(ContentClassifier.PreviewMaxChars <= (AppSettings.MaxLinesPerCard + 1) * CardPreview.MaxCharsPerLine);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 4)]
    [InlineData(40, 40)]
    [InlineData(0, 1)]
    [InlineData(int.MaxValue, 40)]
    public void CardPreview_ShowsTheLinesThatFit_AndThatMoreFollow(int lines, int kept)
    {
        static string Lines(int count) => string.Join('\n', Enumerable.Range(1, count).Select(i => $"line {i}"));
        Assert.Equal(Lines(kept) + " …", CardPreview.For(Lines(50), lines));
        Assert.Equal(Lines(kept), CardPreview.For(Lines(kept), lines));
        Assert.Equal(Lines(kept), CardPreview.For(Lines(kept) + "\n \n", lines));
        Assert.Equal(string.Empty, CardPreview.For(string.Empty, lines));
    }

    [Fact]
    public void CardPreview_CutsALongLineByCharacters()
    {
        var paragraph = new string('x', ContentClassifier.PreviewMaxChars);
        Assert.Equal(5 * CardPreview.MaxCharsPerLine, CardPreview.For(paragraph, 4).Length);
        Assert.Equal(paragraph, CardPreview.For(paragraph, 40));

        // A surrogate pair across the cut: the cut steps back before it.
        var one = CardPreview.For(new string('a', (2 * CardPreview.MaxCharsPerLine) - 1) + "😀😀", 1);
        Assert.Equal(new string('a', (2 * CardPreview.MaxCharsPerLine) - 1), one);
    }

    [Fact]
    public void CardPreview_OfASearch_StartsAtAHitTheCardWouldNotShow()
    {
        static string Shown(string preview, string search) => CardPreview.For(preview, 4, SearchMatcher.Create(search, SearchOptions.None)!, width: 50);
        var log = string.Join('\n', Enumerable.Range(1, 20).Select(i => $"entry {i}"));
        Assert.Equal("entry 1\nentry 2\nentry 3\nentry 4 …", Shown(log, "4"));
        Assert.Equal("… entry 5\nentry 6\nentry 7\nentry 8 …", Shown(log, "5"));
        Assert.Equal("entry 1\nentry 2\nentry 3\nentry 4 …", Shown(log, "not there"));

        var paragraph = string.Concat(Enumerable.Repeat("word ", 100));
        Assert.Equal("… word word word word word needle at the end", Shown(paragraph + "needle at the end", "needle"));
        Assert.Equal(paragraph[..190] + "needle", Shown(paragraph[..190] + "needle", "needle"));
    }

    [Fact]
    public void Previews_HoldEnoughForFortyLines()
    {
        var text = string.Join("\r\n", Enumerable.Range(1, 3_000).Select(i => $"BC-TEST line {i:D4} of a long log"));
        var preview = ContentClassifier.BuildTextPreview(text);
        Assert.Equal(ContentClassifier.PreviewMaxChars, preview.Length);
        Assert.EndsWith("…", preview, StringComparison.Ordinal);
        Assert.StartsWith("BC-TEST line 0001 of a long log\nBC-TEST line 0002", preview, StringComparison.Ordinal);

        var many = Enumerable.Range(1, 43).Select(i => $@"C:\BC-TEST\file{i}.txt").ToArray();
        var files = ContentClassifier.DescribeFiles(many);
        Assert.Equal(41, files.Split('\n').Length);
        Assert.StartsWith("file1.txt\nfile2.txt", files, StringComparison.Ordinal);
        Assert.EndsWith("file40.txt\n+3 more", files, StringComparison.Ordinal);
        Assert.Equal(string.Join('\n', many.Take(40).Select(Path.GetFileName)), ContentClassifier.DescribeFiles([.. many.Take(40)]));
    }

    [Fact]
    public void Preview_NeverEndsWithALoneSurrogate()
    {
        var text = string.Concat(Enumerable.Repeat("\r\n", ContentClassifier.PreviewMaxChars - 1)) + "a😀zz";
        Assert.True(char.IsHighSurrogate(text[(ContentClassifier.PreviewMaxChars * 2) - 1]));
        Assert.Equal("a…", ContentClassifier.BuildTextPreview(text));
    }

    [Fact]
    public void Cli_KeepsTheShortPreview()
    {
        var text = string.Join('\n', Enumerable.Range(1, 2_000).Select(i => $"BC-TEST {i}"));
        var preview = ContentClassifier.BuildTextPreview(text);
        var item = CliCommandProcessor.ToItem(new ClipEntry { Id = 1, Kind = ClipKind.Text, Preview = preview });
        Assert.Equal(ContentClassifier.ShortPreview(preview), item.Preview);
        Assert.Equal(1000, item.Preview.Length);
        Assert.Equal("BC-TEST", CliCommandProcessor.ToItem(new ClipEntry { Id = 2, Kind = ClipKind.Text, Preview = "BC-TEST" }).Preview);
    }

    private static long Add(ClipStore store, ClipCapture capture) =>
        store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true)!.Entry.Id;
}
