using System.Security.Cryptography;
using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Windows.Import;

namespace BetterClipboard.Windows.Tests;

public sealed class ImportTests : IDisposable
{
    private readonly TempDirectory temp = new();
    private string Root => Path.Combine(temp.Path, "Pinned");

    public void Dispose() => temp.Dispose();

    [Fact]
    public void DpapiNg_RoundTrips()
    {
        var secret = Encoding.UTF8.GetBytes("pinned secret");
        var blob = DpapiNg.Protect(secret);
        Assert.Equal(0x30, blob[0]);
        Assert.Equal(secret, DpapiNg.Unprotect(blob));
    }

    [Fact]
    public void DpapiNg_DetectsTampering()
    {
        var blob = DpapiNg.Protect([1, 2, 3, 4, 5, 6, 7, 8]);
        blob[^1] ^= 0xFF;
        Assert.Throws<CryptographicException>(() => DpapiNg.Unprotect(blob));
    }

    [Fact]
    public void PinnedStore_MissingIsEmpty()
    {
        var store = new WindowsPinnedStore(Root);
        Assert.Empty(store.ReadItems());
    }

    [Fact]
    public void PinnedStore_ReadsAndDecrypts()
    {
        WriteItem("{11111111-1111-1111-1111-111111111111}", "2026-03-07T10:17:25Z", ("Text", "hello pinned world"), ("HTML Format", "Version:0.9"));
        var store = new WindowsPinnedStore(Root);
        var item = Assert.Single(store.ReadItems());
        Assert.Equal(new DateTimeOffset(2026, 3, 7, 10, 17, 25, TimeSpan.Zero), item.Timestamp);
        Assert.Equal("hello pinned world", Encoding.Unicode.GetString(item.Formats.Single(f => f.Name == "Text").Data));
    }

    [Fact]
    public void PinnedStore_SkipsCorruptFormats()
    {
        var folder = WriteItem("{22222222-2222-2222-2222-222222222222}", "2026-01-01T00:00:00Z", ("Text", "keep me"), ("Locale", "x"));
        File.WriteAllBytes(Path.Combine(folder, Convert.ToBase64String(Encoding.UTF8.GetBytes("Locale"))), [0x30, 0x01, 0x02]);
        var item = Assert.Single(new WindowsPinnedStore(Root).ReadItems());
        Assert.Equal("Text", Assert.Single(item.Formats).Name);
    }

    [Fact]
    public async Task Importer_TakesOnlyWhatWasCopiedWhileTheAppWasNotRunning()
    {
        WriteItem("{33333333-3333-3333-3333-333333333333}", "2026-02-02T02:02:02Z", ("Text", "pinned via Win+V"), ("Rich Text Format", @"{\rtf1 hi}"));
        await using var history = new ClipHistoryService(temp.OpenStore(), null, () => new CaptureRules());
        history.Start();
        var importer = new WindowsHistoryImporter(history, new WindowsPinnedStore(Root));
        Assert.Null(importer.SeenUntil);

        var capture = Assert.Single(await importer.ReadPinnedAsync(DateTimeOffset.MinValue));
        Assert.Equal((true, ClipOrigin.WindowsPinned), (capture.Pin, capture.Origin));
        Assert.Equal("pinned via Win+V", UnicodeTextCodec.Decode(capture.Find(ClipFormatNames.UnicodeText)!.Data));
        Assert.Equal(@"{\rtf1 hi}", Encoding.Latin1.GetString(capture.Find(ClipFormatNames.Rtf)!.Data));

        importer.See(capture.CapturedAtUtc);
        await history.GetGroupsAsync();
        await history.SetStateValueAsync("written", "after it");
        Assert.Equal(capture.CapturedAtUtc, importer.SeenUntil);
        Assert.Empty(await importer.ReadPinnedAsync(importer.SeenUntil!.Value));
    }

    private string WriteItem(string id, string timestamp, params (string Name, string Value)[] formats)
    {
        var storeFolder = Path.Combine(Root, "{B0A2FD76-EA7E-4551-8D71-67E42B2E9D08}");
        var itemFolder = Path.Combine(storeFolder, id);
        Directory.CreateDirectory(itemFolder);
        File.WriteAllText(Path.Combine(storeFolder, "metadata.json"),
            $"{{\"items\":{{\"{id}\":{{\"timestamp\":\"{timestamp}\",\"source\":\"Local\"}}}}}}", Encoding.Unicode);

        var formatMetadata = string.Join(",", formats.Select(f => $"\"{f.Name}\":{{\"dataType\":\"String\",\"collectionType\":\"None\",\"isEncrypted\":true}}"));
        File.WriteAllText(Path.Combine(itemFolder, "metadata.json"),
            $"{{\"formatMetadata\":{{{formatMetadata}}},\"sourceAppId\":\"\",\"property\":{{}}}}", Encoding.Unicode);
        foreach (var (name, value) in formats)
        {
            var file = Path.Combine(itemFolder, Convert.ToBase64String(Encoding.UTF8.GetBytes(name)));
            File.WriteAllBytes(file, DpapiNg.Protect(Encoding.Unicode.GetBytes(value)));
        }

        return itemFolder;
    }
}
