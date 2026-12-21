using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Clipboard;

namespace BetterClipboard.Windows.Tests;

[Collection(IsolatedClipboardCollection.Name)]
public sealed class TrimCopiedTextTests : IAsyncLifetime
{
    private const string Padded = "\n\n  indented line  \nsecond   \n\n \n";
    private const string Trimmed = "  indented line  \nsecond";

    private readonly IsolatedClipboard isolation = new();
    private readonly string dataDirectory = Path.Combine(Path.GetTempPath(), "BetterClipboard.Tests", Guid.NewGuid().ToString("N"));
    private readonly List<ClipCapture> captures = [];
    private volatile CaptureRules rules = new() { TrimCopiedText = true };
    private ClipHistoryService history = null!;
    private ClipboardMonitor monitor = null!;
    private TrimWriteBack writeBack = null!;
    private ClipboardProducer producer = null!;

    public ValueTask InitializeAsync()
    {
        ClipboardFormatRegistry.ResetForTests();
        var store = new ClipStore(Path.Combine(dataDirectory, "history.db"));
        store.Initialize();
        history = new ClipHistoryService(store, null, () => rules);
        history.Start();
        monitor = new ClipboardMonitor(() => new CaptureOptions(), new SourceAppResolver()) { IsolatedDesktop = isolation.Desktop };
        monitor.Captured += (_, capture) =>
        {
            lock (captures)
            {
                captures.Add(capture);
            }

            history.TryEnqueueCapture(capture);
        };
        writeBack = new TrimWriteBack(history, monitor);
        monitor.Start();
        producer = new ClipboardProducer(isolation);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        producer.Dispose();
        writeBack.Dispose();
        monitor.Dispose();
        await history.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        isolation.Dispose();
        ClipboardFormatRegistry.ResetForTests();
        try
        {
            Directory.Delete(dataDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task PaddedPlainText_IsStoredTrimmed_AndPutBackOnce()
    {
        await producer.WriteBurstAsync([Padded]);
        await WaitUntil(() => monitor.Statistics.SelfWrites == 1 && monitor.Statistics.Notifications == 2);
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.Equal(Trimmed, await producer.ReadTextAsync());
        Assert.Equal(1, monitor.Statistics.SelfWrites);
        Assert.Equal(2, monitor.Statistics.Notifications);
        Assert.Equal(1, monitor.Statistics.Captured);
        var clips = await Clips();
        Assert.Equal([Trimmed], clips);
        Assert.Equal(0u, BitConverter.ToUInt32((await producer.ReadFormatAsync(ClipFormatNames.CanIncludeInHistory))!, 0));
        Assert.Equal(0u, BitConverter.ToUInt32((await producer.ReadFormatAsync(ClipFormatNames.CanUploadToCloud))!, 0));
    }

    [Fact]
    public async Task TextWithNothingToTrim_IsNotWritten()
    {
        await producer.WriteBurstAsync(["  already tidy"]);
        await WaitUntil(() => HasClips(1));
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.Equal(0, monitor.Statistics.SelfWrites);
        Assert.Equal(["  already tidy"], await Clips());
        Assert.Null(await producer.ReadFormatAsync(ClipFormatNames.CanIncludeInHistory));
    }

    [Theory]
    [InlineData(ClipFormatNames.Html)]
    [InlineData(ClipFormatNames.Dib)]
    public async Task CopyWithAnotherFormat_IsUntouched(string otherFormat)
    {
        await producer.WriteFormatsAsync(
            (ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(Padded)),
            (otherFormat, otherFormat == ClipFormatNames.Html ? Encoding.UTF8.GetBytes("Version:0.9\r\nStartHTML:0\r\n<b>x</b>") : OnePixelDib()));
        await WaitUntil(() => HasClips(1));
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.Equal(0, monitor.Statistics.SelfWrites);
        Assert.Equal(Padded, await producer.ReadTextAsync());
        Assert.Equal(Trimmed, Assert.Single(await Clips()));
        var entry = Assert.Single(await history.QueryAsync(new ClipQuery(), TestContext.Current.CancellationToken));
        Assert.NotNull(await history.GetFirstFormatAsync(entry.Id, [otherFormat]));
    }

    [Fact]
    public async Task PrivateCopy_IsUntouched()
    {
        await producer.WriteFormatsAsync(
            (ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(Padded)),
            (ClipFormatNames.ExcludeFromMonitor, new byte[] { 1, 0, 0, 0 }));
        await WaitUntil(() => monitor.Statistics.Read == 1);
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.Empty(await Clips());
        Assert.Equal(0, monitor.Statistics.SelfWrites);
        Assert.Equal(Padded, await producer.ReadTextAsync());
    }

    [Fact]
    public async Task SettingOff_LeavesCopiesAsTheyAre()
    {
        rules = new CaptureRules { TrimCopiedText = false };
        await producer.WriteBurstAsync([Padded]);
        await WaitUntil(() => HasClips(1));
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.Equal(0, monitor.Statistics.SelfWrites);
        Assert.Equal(Padded, await producer.ReadTextAsync());
        Assert.Equal([Padded], await Clips());
    }

    [Fact]
    public async Task ReplaceIfUnchanged_NeverOverwritesANewerCopy()
    {
        rules = new CaptureRules { TrimCopiedText = false };
        await producer.WriteBurstAsync([Padded]);
        await WaitUntil(() => HasCaptures(1));
        await producer.WriteBurstAsync(["a newer copy"]);
        await WaitUntil(() => HasCaptures(2));
        var trimmed = new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(Trimmed));

        Assert.False(await monitor.ReplaceIfUnchangedAsync([trimmed], SequenceOfCapture(0)));
        Assert.Equal("a newer copy", await producer.ReadTextAsync());
        Assert.Equal(0, monitor.Statistics.SelfWrites);

        Assert.True(await monitor.ReplaceIfUnchangedAsync([trimmed], SequenceOfCapture(1)));
        Assert.Equal(Trimmed, await producer.ReadTextAsync());
    }

    private static byte[] OnePixelDib()
    {
        var dib = new byte[44];
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        BitConverter.GetBytes(1).CopyTo(dib, 4);
        BitConverter.GetBytes(1).CopyTo(dib, 8);
        BitConverter.GetBytes((short)1).CopyTo(dib, 12);
        BitConverter.GetBytes((short)24).CopyTo(dib, 14);
        BitConverter.GetBytes(4).CopyTo(dib, 20);
        return dib;
    }

    private async Task<List<string>> Clips()
    {
        var entries = await history.QueryAsync(new ClipQuery(), TestContext.Current.CancellationToken);
        var texts = new List<string>();
        foreach (var entry in entries)
        {
            var format = await history.GetFirstFormatAsync(entry.Id, [ClipFormatNames.UnicodeText]);
            texts.Add(UnicodeTextCodec.Decode(format!.Data));
        }

        return texts;
    }

    private bool HasClips(int count) => history.GetStatsAsync().GetAwaiter().GetResult().Count >= count;

    private bool HasCaptures(int count)
    {
        lock (captures)
        {
            return captures.Count >= count;
        }
    }

    private uint SequenceOfCapture(int index)
    {
        lock (captures)
        {
            return captures[index].ClipboardSequence!.Value;
        }
    }

    private async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out. {monitor.Statistics}.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
