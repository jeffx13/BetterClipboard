using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class CaptureTrimTests : IAsyncLifetime
{
    private const string Padded = "\n\n  indented  \nsecond \n\n";
    private const string Trimmed = "  indented  \nsecond";

    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly List<ClipCapture> trimmedEvents = [];
    private CaptureRules rules = new() { Retention = RetentionPolicy.Unlimited, TrimCopiedText = true };
    private ClipHistoryService service = null!;

    public ValueTask InitializeAsync()
    {
        var store = new ClipStore(temp.DatabasePath);
        store.Initialize();
        service = new ClipHistoryService(store, null, () => rules);
        service.TextTrimmed += (_, capture) =>
        {
            lock (trimmedEvents)
            {
                trimmedEvents.Add(capture);
            }
        };
        service.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await service.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public void LivePlainText_IsTrimmed()
    {
        var trimmed = CaptureTrim.TrimPlainText(Live(Padded));

        Assert.Equal(Trimmed, TextOf(trimmed!));
        Assert.Equal(7u, trimmed!.ClipboardSequence);
        Assert.Equal(TestData.Notepad, trimmed.Source);
        Assert.True(trimmed.PlainTextOnly);
    }

    [Fact]
    public void WhatDoesNotQualify_ReturnsNull()
    {
        Assert.Null(CaptureTrim.TrimPlainText(Live("  already tidy")));
        Assert.Null(CaptureTrim.TrimPlainText(TestData.Rich("  tidy", "<b>x</b>")));
        Assert.Null(CaptureTrim.TrimPlainText(new ClipCapture { Formats = [new ClipFormatData(ClipFormatNames.Html, Encoding.UTF8.GetBytes("<b>x</b>"))] }));
        Assert.Null(CaptureTrim.TrimPlainText(new ClipCapture
        {
            Formats =
            [
                new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(Padded)),
                new ClipFormatData(ClipFormatNames.HDrop, DropFilesCodec.Encode([@"C:\a.txt"])),
            ],
        }));
        Assert.Null(CaptureTrim.TrimPlainText(TestData.Text(Padded, origin: ClipOrigin.ShareX)));
        Assert.Null(CaptureTrim.TrimPlainText(Live(" \t\n ")));
    }

    [Fact]
    public void FormattedCopy_TrimsOnlyThePlainText()
    {
        var rich = TestData.Rich(Padded, "<b>x </b>\n");
        var trimmed = CaptureTrim.TrimPlainText(rich)!;

        Assert.Equal(Trimmed, TextOf(trimmed));
        Assert.Equal(rich.Formats[1], trimmed.Formats[1]);
        Assert.Equal(2, trimmed.Formats.Count);
        Assert.False(CaptureTrim.WritesBack(rich));
        Assert.False(CaptureTrim.WritesBack(Live(Padded, plainOnly: false)));
        Assert.True(CaptureTrim.WritesBack(Live(Padded)));
        Assert.False(CaptureTrim.WritesBack(TestData.Text(Padded)));
    }

    [Fact]
    public async Task FormattedLiveCopy_IsStoredTrimmed_WithoutWriteBack()
    {
        var entry = await service.AddAsync(TestData.Rich(Padded, "<b>x</b>\n"));

        Assert.Equal(Trimmed, await StoredText(entry!));
        Assert.Equal("<b>x</b>\n", Encoding.UTF8.GetString((await service.GetFirstFormatAsync(entry!.Id, [ClipFormatNames.Html]))!.Data));
        Assert.False(entry.Preview.StartsWith('\n'));
        Assert.Empty(trimmedEvents);
    }

    [Theory]
    [InlineData(ClipOrigin.WindowsHistory)]
    [InlineData(ClipOrigin.WindowsPinned)]
    public void WindowsHistoryItems_AreTrimmedWhenPlain(ClipOrigin origin)
    {
        Assert.Equal(Trimmed, TextOf(CaptureTrim.TrimPlainText(TestData.Text(Padded, origin: origin))!));

        var rich = new ClipCapture
        {
            Formats =
            [
                new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(Padded)),
                new ClipFormatData(ClipFormatNames.Html, Encoding.UTF8.GetBytes("<b>x</b>")),
            ],
            Origin = origin,
        };
        Assert.Equal(Trimmed, TextOf(CaptureTrim.TrimPlainText(rich)!));
    }

    [Fact]
    public async Task LiveCopy_IsStoredTrimmed_AndAnnounced()
    {
        var entry = await service.AddAsync(Live(Padded));

        Assert.Equal(Trimmed, await StoredText(entry!));
        Assert.Equal(7u, Assert.Single(trimmedEvents).ClipboardSequence);
        Assert.Equal(Trimmed, TextOf(trimmedEvents[0]));
    }

    [Fact]
    public async Task SettingOff_StoresTheCopyAsItIs()
    {
        rules = rules with { TrimCopiedText = false };
        var entry = await service.AddAsync(Live(Padded));

        Assert.Equal(Padded, await StoredText(entry!));
        Assert.Empty(trimmedEvents);
    }

    [Fact]
    public async Task CopyThatIsNotRecorded_IsNotAnnounced()
    {
        rules = rules with { IsPaused = true };
        Assert.Null(await service.AddAsync(Live(Padded)));

        rules = rules with { IsPaused = false, IgnoredProcessNames = new HashSet<string>(["notepad"], StringComparer.OrdinalIgnoreCase) };
        Assert.Null(await service.AddAsync(Live(Padded)));

        Assert.Empty(trimmedEvents);
    }

    [Fact]
    public async Task ImportedOriginal_MergesWithTheTrimmedClip()
    {
        var live = await service.AddAsync(Live(Padded));

        int created = await service.ImportAsync([TestData.Text(Padded, origin: ClipOrigin.WindowsHistory)]);

        Assert.Equal(0, created);
        Assert.Equal(1, (await service.GetStatsAsync()).Count);
        Assert.Equal(Trimmed, await StoredText(live!));
    }

    private static ClipCapture Live(string text, bool plainOnly = true) => new()
    {
        Formats = [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(text))],
        Source = TestData.Notepad,
        CapturedAtUtc = TestData.Now,
        PlainTextOnly = plainOnly,
        ClipboardSequence = 7,
    };

    private static string TextOf(ClipCapture capture) => UnicodeTextCodec.Decode(capture.Find(ClipFormatNames.UnicodeText)!.Data);

    private async Task<string> StoredText(ClipEntry entry) =>
        UnicodeTextCodec.Decode((await service.GetFirstFormatAsync(entry.Id, [ClipFormatNames.UnicodeText]))!.Data);
}
