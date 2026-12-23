using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Tests;

public sealed class ContentTests
{
    [Fact]
    public void UnicodeText_Decode_StopsAtTerminator()
    {
        var bytes = Encoding.Unicode.GetBytes("hello\0garbage");
        Assert.Equal("hello", UnicodeTextCodec.Decode(bytes));
    }

    [Fact]
    public void UnicodeText_Decode_IgnoresHalfZeroCodeUnits()
    {
        Assert.Equal("AB", UnicodeTextCodec.Decode(UnicodeTextCodec.Encode("AB")));
    }

    [Fact]
    public void UnicodeText_Decode_ToleratesOddLength()
    {
        var bytes = Encoding.Unicode.GetBytes("ok").Append((byte)0x41).ToArray();
        Assert.Equal("ok", UnicodeTextCodec.Decode(bytes));
    }

    [Fact]
    public void UnicodeText_Encode_AppendsTerminator()
    {
        var bytes = UnicodeTextCodec.Encode("é");
        Assert.Equal(4, bytes.Length);
        Assert.Equal(0, bytes[2]);
        Assert.Equal(0, bytes[3]);
    }

    [Fact]
    public void DropFiles_RoundTrips()
    {
        string[] paths = [@"C:\temp\a.txt", @"D:\שלום\b.png"];
        Assert.Equal(paths, DropFilesCodec.Decode(DropFilesCodec.Encode(paths)));
    }

    [Fact]
    public void DropFiles_Malformed_ReturnsEmpty()
    {
        Assert.Empty(DropFilesCodec.Decode([1, 2, 3]));
        var bogusOffset = new byte[24];
        bogusOffset[0] = 200; // pFiles beyond the buffer
        Assert.Empty(DropFilesCodec.Decode(bogusOffset));
    }

    [Fact]
    public void DropFiles_DecodesAnsiLists()
    {
        var list = Encoding.ASCII.GetBytes("C:\\x.txt\0C:\\y.txt\0\0");
        var payload = new byte[DropFilesCodec.HeaderSize + list.Length];
        payload[0] = DropFilesCodec.HeaderSize;
        list.CopyTo(payload, DropFilesCodec.HeaderSize);
        Assert.Equal([@"C:\x.txt", @"C:\y.txt"], DropFilesCodec.Decode(payload));
    }

    [Fact]
    public void DropFiles_Encode_RejectsNul()
    {
        Assert.Throws<ArgumentException>(() => DropFilesCodec.Encode(["a\0b"]));
    }

    [Theory]
    [InlineData("#1E90FF", 255, 0x1E, 0x90, 0xFF)]
    [InlineData("  #1af  ", 255, 0x11, 0xAA, 0xFF)]
    [InlineData("#80FF0000", 0x80, 0xFF, 0, 0)]
    [InlineData("#f008", 0x88, 0xFF, 0, 0)]
    [InlineData("rgb(30, 144, 255)", 255, 30, 144, 255)]
    [InlineData("RGBA(0,0,0,0.5)", 128, 0, 0, 0)]
    [InlineData("hsl(210, 100%, 56%)", 255, 31, 143, 255)]
    [InlineData("HSLA(0,0%,100%,.5)", 128, 255, 255, 255)]
    public void ColorLiteral_ParsesSupportedSyntaxes(string text, int a, int r, int g, int b)
    {
        Assert.True(ColorLiteral.TryParse(text, out var color));
        Assert.Equal(((byte)a, (byte)r, (byte)g, (byte)b), color);
    }

    [Theory]
    [InlineData("#fa0", true)]
    [InlineData("#f008", true)]
    [InlineData("#333", true)]
    [InlineData("#0000", true)]
    [InlineData("#123456", true)]
    [InlineData("#12345678", true)]
    [InlineData("rgb(1, 2, 3)", true)]
    [InlineData("#404", false)]
    [InlineData(" #1234 ", false)]
    [InlineData("#3334", false)]
    public void ColorLiteral_ReadsShortNumbersAsNumbers(string text, bool isColor)
    {
        Assert.Equal(isColor, ColorLiteral.IsColor(text));
        Assert.Equal(isColor ? ClipKind.Color : ClipKind.Text, ContentClassifier.Classify(TestData.Text(text))!.Kind);
    }

    [Theory]
    [InlineData("#hashtag")]
    [InlineData("#12345")]
    [InlineData("rgb(300, 0, 0)")]
    [InlineData("rgba(0,0,0,2)")]
    [InlineData("hsl(361, 0%, 0%)")]
    [InlineData("hsl(120, 101%, 50%)")]
    [InlineData("hsl(120, 50, 50)")]
    [InlineData("the color #fff is white")]
    [InlineData("")]
    public void ColorLiteral_RejectsNonColors(string text)
    {
        Assert.False(ColorLiteral.TryParse(text, out _));
    }

    [Theory]
    [InlineData("#F80", "#ff8800", "rgb(255, 136, 0)", "hsl(32, 100%, 50%)")]
    [InlineData("rgb(59, 130, 246)", "#3b82f6", "rgb(59, 130, 246)", "hsl(217.2, 91.2%, 59.8%)")]
    [InlineData("rgba(255, 136, 0, 0.5)", "#ff8800", "rgba(255, 136, 0, 0.5)", "hsla(32, 100%, 50%, 0.5)")]
    [InlineData("#01000000", "#000000", "rgba(0, 0, 0, 0.004)", "hsla(0, 0%, 0%, 0.004)")]
    public void ColorLiteral_WritesEveryNotation(string text, string hex, string rgb, string hsl)
    {
        Assert.True(ColorLiteral.TryParse(text, out var color));
        Assert.Equal([("HEX", hex), ("RGB", rgb), ("HSL", hsl)], ColorLiteral.Notations(color));
    }

    [Fact]
    public void ColorLiteral_NotationsMeanTheSameColor()
    {
        for (int i = 0; i < 0x1000000; i += 0x10F)
        {
            var color = (A: (byte)(i * 7), R: (byte)(i >> 16), G: (byte)(i >> 8), B: (byte)i);
            foreach (var (name, text) in ColorLiteral.Notations(color))
            {
                Assert.True(ColorLiteral.IsColor(text) || name == "HEX", text);
                Assert.True(ColorLiteral.TryParse(text, out var read), text);
                Assert.Equal(name == "HEX" ? color with { A = 0xFF } : color, read);
            }
        }
    }

    [Theory]
    [InlineData("https://learn.microsoft.com/windows", true)]
    [InlineData("  http://example.com  ", true)]
    [InlineData("www.example.com/path", true)]
    [InlineData("mailto:someone@example.com", true)]
    [InlineData(@"C:\Windows\System32", false)]
    [InlineData("see https://example.com for details", false)]
    [InlineData("foo:bar", false)]
    [InlineData("http://", false)]
    public void LinkDetector_RecognizesOnlyStandaloneUrls(string text, bool expected)
    {
        Assert.Equal(expected, LinkDetector.TryGetLink(text, out _));
    }

    [Fact]
    public void LinkDetector_NormalizesWww()
    {
        Assert.True(LinkDetector.TryGetLink("www.example.com", out var uri));
        Assert.Equal("https", uri!.Scheme);
    }

    [Fact]
    public void ContentHasher_IsStableAndDomainSeparated()
    {
        Assert.Equal(ContentHasher.ForText("abc"), ContentHasher.ForText("abc"));
        Assert.NotEqual(ContentHasher.ForText("abc"), ContentHasher.ForText("abd"));
        Assert.NotEqual(ContentHasher.ForText("abc"), ContentHasher.ForImage(Encoding.UTF8.GetBytes("abc")));
        Assert.Equal(64, ContentHasher.ForText("x").Length);
    }

    [Fact]
    public void ContentHasher_PixelHashIncludesDimensions()
    {
        byte[] pixels = new byte[16];
        Assert.Equal(ContentHasher.ForImagePixels(2, 2, pixels), ContentHasher.ForImagePixels(2, 2, pixels));
        Assert.NotEqual(ContentHasher.ForImagePixels(1, 4, pixels), ContentHasher.ForImagePixels(4, 1, pixels));
        Assert.NotEqual(ContentHasher.ForImagePixels(2, 2, pixels), ContentHasher.ForImage(pixels));
    }

    [Fact]
    public void ContentHasher_FilesAreCaseInsensitive()
    {
        Assert.Equal(ContentHasher.ForFiles([@"C:\A.txt"]), ContentHasher.ForFiles([@"c:\a.TXT"]));
    }

    [Fact]
    public void Classifier_DecisionTable()
    {
        Assert.Equal(ClipKind.Text, ContentClassifier.Classify(TestData.Text("hello"))!.Kind);
        Assert.Equal(ClipKind.Link, ContentClassifier.Classify(TestData.Text("https://example.com"))!.Kind);
        Assert.Equal(ClipKind.Color, ContentClassifier.Classify(TestData.Text("#ff00aa"))!.Kind);
        Assert.Equal(ClipKind.RichText, ContentClassifier.Classify(TestData.Rich("hi", "<b>hi</b>"))!.Kind);
        Assert.Equal(ClipKind.Files, ContentClassifier.Classify(TestData.Files(@"C:\a.txt"))!.Kind);
        Assert.Equal(ClipKind.Image, ContentClassifier.Classify(TestData.Image(7))!.Kind);
    }

    [Fact]
    public void Classifier_TextWithBitmapIsText()
    {
        var capture = new ClipCapture
        {
            Formats =
            [
                new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode("cell")),
                new ClipFormatData(ClipFormatNames.Dib, new byte[100]),
            ],
        };
        var classified = ContentClassifier.Classify(capture)!;
        Assert.Equal(ClipKind.Text, classified.Kind);
        Assert.Equal(ContentHasher.ForText("cell"), classified.ContentHash);
    }

    [Fact]
    public void Classifier_RejectsEmptyContent()
    {
        Assert.Null(ContentClassifier.Classify(TestData.Text("")));
        Assert.Null(ContentClassifier.Classify(new ClipCapture { Formats = [new ClipFormatData("Private", [1, 2])] }));
    }

    [Fact]
    public void Classifier_RichOnly()
    {
        var capture = new ClipCapture { Formats = [new ClipFormatData(ClipFormatNames.Html, Encoding.UTF8.GetBytes("<i>x</i>"))] };
        Assert.Equal(ClipKind.RichText, ContentClassifier.Classify(capture)!.Kind);
    }

    [Fact]
    public void Preview_NormalizesAndTruncates()
    {
        Assert.Equal("  code\nmore", ContentClassifier.BuildTextPreview("\r\n\r\n  code\r\nmore  \r\n"));
        var longText = new string('x', ContentClassifier.PreviewMaxChars * 3);
        var preview = ContentClassifier.BuildTextPreview(longText);
        Assert.Equal(ContentClassifier.PreviewMaxChars, preview.Length);
        Assert.EndsWith("…", preview);
        Assert.Equal(new string('x', 5000), ContentClassifier.BuildTextPreview(new string('x', 5000)));
    }

    [Fact]
    public void Preview_WhitespaceGetsPlaceholder()
    {
        Assert.Equal("(whitespace · 1 char)", ContentClassifier.BuildTextPreview(" "));
        Assert.Equal("(whitespace · 3 chars)", ContentClassifier.BuildTextPreview(" \t\n"));
    }

    [Theory]
    [MemberData(nameof(WhitespaceCases))]
    public void IsWhitespaceOnly_BlankTextWithoutAPicture(string text, bool withHtml, bool withPicture, bool expected)
    {
        var formats = new List<ClipFormatData> { new(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(text)) };
        if (withHtml)
        {
            formats.Add(new ClipFormatData(ClipFormatNames.Html, Encoding.UTF8.GetBytes("<p> </p>")));
        }

        if (withPicture)
        {
            formats.Add(new ClipFormatData(ClipFormatNames.Png, [1, 2, 3, 4]));
        }

        var classified = ContentClassifier.Classify(new ClipCapture { Formats = formats, CapturedAtUtc = TestData.Now })!;
        Assert.Equal(expected, ContentClassifier.IsWhitespaceOnly(classified));
        Assert.Equal(withPicture, classified.Kind == ClipKind.Image);
    }

    public static TheoryData<string, bool, bool, bool> WhitespaceCases => new()
    {
        { " ", false, false, true },
        { "\t", false, false, true },
        { "\r\n", false, false, true },
        { "  \r\n\t \n", false, false, true },
        { "\u00A0", false, false, true },          // no-break space
        { "\u3000\u2003", false, false, true },    // ideographic space, em space
        { " ", true, false, true },                 // a formatted copy of a blank paragraph
        { " x ", false, false, false },
        { "\u200B", false, false, false },          // zero-width space: a format character, not whitespace
        { "a", false, false, false },
        { " ", false, true, false },                // blank text with a picture: the picture is kept
        { "\r\n", true, true, false },
    };

    [Fact]
    public void IsWhitespaceOnly_NotForOtherKinds()
    {
        var richOnly = new ClipCapture { Formats = [new ClipFormatData(ClipFormatNames.Html, Encoding.UTF8.GetBytes("<p> </p>"))] };
        foreach (var capture in new[] { TestData.Image(3), TestData.Files(@"C:\a b\c.txt"), richOnly })
        {
            Assert.False(ContentClassifier.IsWhitespaceOnly(ContentClassifier.Classify(capture)!));
        }
    }

    [Fact]
    public void Preview_DoesNotSplitSurrogates()
    {
        var text = new string('a', ContentClassifier.PreviewMaxChars - 2) + "😀😀😀";
        var preview = ContentClassifier.BuildTextPreview(text);
        Assert.DoesNotContain('\uFFFD', preview);
        Assert.False(char.IsHighSurrogate(preview[^2]) && preview[^1] == '…');
    }

    [Fact]
    public void DescribeFiles_SummarizesLongLists()
    {
        var paths = Enumerable.Range(1, ContentClassifier.PreviewMaxFiles + 2).Select(i => $@"C:\dir\file{i}.txt").ToArray();
        var preview = ContentClassifier.DescribeFiles(paths);
        Assert.StartsWith("file1.txt\nfile2.txt", preview);
        Assert.EndsWith("+2 more", preview);
        Assert.Equal("file1.txt\nfile2.txt\nfile3.txt\nfile4.txt\nfile5.txt\nfile6.txt\nfile7.txt", ContentClassifier.DescribeFiles([.. paths.Take(7)]));
        Assert.Equal("folder", ContentClassifier.DescribeFiles([@"C:\folder\"]));
    }

    [Fact]
    public void Replay_PlainText()
    {
        var rich = TestData.Rich("hi", "<b>hi</b>").Formats;
        var plain = ReplayFormats.Prepare(rich, plainTextOnly: true);
        Assert.Single(plain);
        Assert.Equal(ClipFormatNames.UnicodeText, plain[0].Name);

        var files = ReplayFormats.Prepare(TestData.Files(@"C:\a.txt", @"C:\b.txt").Formats, plainTextOnly: true);
        Assert.Equal("C:\\a.txt" + Environment.NewLine + "C:\\b.txt", UnicodeTextCodec.Decode(files[0].Data));
        Assert.Empty(ReplayFormats.Prepare(TestData.Image(1).Formats, plainTextOnly: true));
    }

    [Fact]
    public void Replay_NeutralizesCut()
    {
        var formats = TestData.Files(@"C:\a.txt").Formats
            .Append(new ClipFormatData(ClipFormatNames.PreferredDropEffect, [2, 0, 0, 0]))
            .ToList();
        var replay = ReplayFormats.Prepare(formats, plainTextOnly: false);
        Assert.Equal([1, 0, 0, 0], replay.Single(f => f.Name == ClipFormatNames.PreferredDropEffect).Data);
    }
}
