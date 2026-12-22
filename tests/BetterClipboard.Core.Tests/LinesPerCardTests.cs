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

    public static TheoryData<int, int> LineCounts => new()
    {
        { 1, 2 },
        { 4, 5 },
        { 17, 18 },
        { 40, 41 },
        { 0, 2 },        // below the bounds: one line, as the settings would keep it
        { -3, 2 },
        { 41, 41 },      // above the bounds: forty lines
        { int.MaxValue, 41 },
    };

    [Fact]
    public void Bounds_HoldTogether()
    {
        Assert.True(ContentClassifier.PreviewMaxFiles >= AppSettings.MaxLinesPerCard);
        Assert.True(ContentClassifier.PreviewMaxChars >= AppSettings.MaxLinesPerCard * 400);
        Assert.True((ContentClassifier.PreviewMaxChars * 2) + 1 < ContentClassifier.SearchMaxChars);
        Assert.True(ContentClassifier.PreviewMaxChars <= (AppSettings.MaxLinesPerCard + 1) * CardPreview.MaxCharsPerLine);
    }

    [Theory]
    [MemberData(nameof(LineCounts))]
    public void CardPreview_KeepsOneLineMoreThanTheCardShows(int lines, int kept)
    {
        var fifty = string.Join('\n', Enumerable.Range(1, 50).Select(i => $"BC-TEST line {i}"));
        var part = CardPreview.For(fifty, lines);
        Assert.True(part.IsCut);
        Assert.Equal(string.Join('\n', Enumerable.Range(1, kept).Select(i => $"BC-TEST line {i}")), part.Text);

        // Exactly the lines kept, or fewer: handed over whole.
        var fits = string.Join('\n', Enumerable.Range(1, kept).Select(i => $"line {i}"));
        Assert.Equal(new CardPreviewPart(fits, false), CardPreview.For(fits, lines));
        Assert.Equal(new CardPreviewPart(string.Empty, false), CardPreview.For(string.Empty, lines));
    }

    [Fact]
    public void CardPreview_CutsALongLineByCharacters()
    {
        var paragraph = new string('x', ContentClassifier.PreviewMaxChars);
        var four = CardPreview.For(paragraph, 4);
        Assert.Equal((5 * CardPreview.MaxCharsPerLine, true), (four.Text.Length, four.IsCut));
        Assert.Equal(new CardPreviewPart(paragraph, false), CardPreview.For(paragraph, 40));

        // A surrogate pair across the cut: the cut steps back before it.
        var emoji = new string('a', (2 * CardPreview.MaxCharsPerLine) - 1) + "😀😀";
        var one = CardPreview.For(emoji, 1);
        Assert.True(one.IsCut);
        Assert.Equal((2 * CardPreview.MaxCharsPerLine) - 1, one.Text.Length);
        Assert.False(char.IsHighSurrogate(one.Text[^1]));
    }

    [Fact]
    public void CardPreview_RandomPreviews_KeepEveryRule()
    {
        var random = new Random(20261120);
        string[] pieces = ["BC", "-", "TEST", " ", "\n", "\n\n", "😀", "שלום", "表格", new string('w', 300), "\t"];
        for (int round = 0; round < 2_000; round++)
        {
            var builder = new StringBuilder();
            int count = random.Next(0, 120);
            for (int i = 0; i < count; i++)
            {
                builder.Append(pieces[random.Next(pieces.Length)]);
            }

            var preview = builder.ToString();
            int lines = random.Next(-2, 45);
            var part = CardPreview.For(preview, lines);
            int kept = Math.Clamp(lines, 1, 40) + 1;
            Assert.StartsWith(part.Text, preview, StringComparison.Ordinal);
            Assert.Equal(part.Text.Length < preview.Length, part.IsCut);
            Assert.True(part.Text.Count(c => c == '\n') < kept);
            Assert.True(part.Text.Length <= kept * CardPreview.MaxCharsPerLine);
            Assert.False(part.Text.Length > 0 && char.IsHighSurrogate(part.Text[^1]));
        }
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
