using System.Globalization;
using System.Text.Json;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Tests;

public sealed class SourceFileTests : IDisposable
{
    private static readonly SourceFile ShareXFile = new(
        @"C:\Users\BC-TEST\Documents\ShareX\Screenshots\2026-11\chrome_Ab12Cd34Ef.png", 123_456,
        TestData.Now.AddSeconds(-1), TestData.Now, "PNG");

    private static readonly SourceFile NewerFile = new(
        @"D:\BC-TEST\Shots\copy of it.jpg", 98_765, TestData.Now.AddHours(1), TestData.Now.AddHours(1), "JPEG");

    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly ClipStore store;

    public SourceFileTests() => store = temp.OpenStore();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Insert_KeepsTheFileAndItsDetails()
    {
        var entry = Store(Picture(1, ClipOrigin.ShareX, ShareXFile), bump: true);
        Assert.Equal(ShareXFile.Path, entry.File!.Path);
        Assert.Equal(123_456, entry.File.SizeBytes);
        Assert.Equal(ShareXFile.CreatedUtc, entry.File.CreatedUtc);
        Assert.Equal(ShareXFile.ModifiedUtc, entry.File.ModifiedUtc);
        Assert.Equal("PNG", entry.File.Format);
        Assert.Equal("chrome_Ab12Cd34Ef.png", entry.File.Name);
        Assert.Equal(".png", entry.File.Extension);
        Assert.Equal(@"C:\Users\BC-TEST\Documents\ShareX\Screenshots\2026-11", entry.File.Folder);

        // A copy of no file reads without one.
        Assert.Null(Store(Picture(2, ClipOrigin.Captured, file: null), bump: true).File);
    }

    [Fact]
    public void Bump_ReplacesTheFileWholeOrKeepsIt()
    {
        Store(Picture(1, ClipOrigin.ShareX, ShareXFile), bump: true);
        var copiedAfter = Store(Picture(1, ClipOrigin.Captured, file: null, at: TestData.Now.AddMinutes(1)), bump: true);
        Assert.Equal(ShareXFile, copiedAfter.File);

        var newer = Store(Picture(1, ClipOrigin.ShareX, NewerFile, at: TestData.Now.AddHours(1)), bump: true);
        Assert.Equal(NewerFile, newer.File);

        // A newer file whose details are unknown replaces the dates too, rather than mixing two files.
        var bare = new SourceFile(@"E:\BC-TEST\bare.png", null, null, null, null);
        var replaced = Store(Picture(1, ClipOrigin.ShareX, bare, at: TestData.Now.AddHours(2)), bump: true);
        Assert.Equal(bare, replaced.File);
    }

    [Fact]
    public void Bump_AFileAfterTheCopy_AddsIt()
    {
        var copy = Store(Picture(7, ClipOrigin.Captured, file: null), bump: true);
        Assert.Null(copy.File);
        var withFile = Store(Picture(7, ClipOrigin.ShareX, ShareXFile, at: TestData.Now.AddSeconds(2)), bump: true);
        Assert.Equal(copy.Id, withFile.Id);
        Assert.Equal(ShareXFile, withFile.File);
    }

    [Fact]
    public void Import_FillsAMissingFileOnly()
    {
        var copy = Store(Picture(3, ClipOrigin.Captured, file: null), bump: true);
        var imported = Upsert(Picture(3, ClipOrigin.WindowsHistory, ShareXFile), bump: false)!;
        Assert.True(imported.Changed);
        Assert.Equal(copy.Id, imported.Entry.Id);
        Assert.Equal(ShareXFile, imported.Entry.File);
        Assert.Equal(copy.LastUsedUtc, imported.Entry.LastUsedUtc); // an import never reorders

        var again = Upsert(Picture(3, ClipOrigin.WindowsHistory, NewerFile), bump: false)!;
        Assert.False(again.Changed);
        Assert.Equal(ShareXFile, again.Entry.File);
    }

    [Fact]
    public void Cli_ListsTheFile()
    {
        var item = CliCommandProcessor.ToItem(Store(Picture(40, ClipOrigin.ShareX, ShareXFile), bump: true));
        using var json = JsonDocument.Parse(CliJson.Serialize(new CliResponse { Ok = true, Item = item }));
        var file = json.RootElement.GetProperty("item").GetProperty("file");
        Assert.Equal(ShareXFile.Path, file.GetProperty("path").GetString());
        Assert.Equal("chrome_Ab12Cd34Ef.png", file.GetProperty("name").GetString());
        Assert.Equal(".png", file.GetProperty("extension").GetString());
        Assert.Equal("PNG", file.GetProperty("format").GetString());
        Assert.Equal(123_456, file.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(ShareXFile.ModifiedUtc, file.GetProperty("modified").GetDateTimeOffset());
        Assert.Equal(ShareXFile.CreatedUtc, file.GetProperty("created").GetDateTimeOffset());

        var bare = CliCommandProcessor.ToItem(Store(Picture(41, ClipOrigin.Captured, file: null), bump: true));
        using var none = JsonDocument.Parse(CliJson.Serialize(new CliResponse { Ok = true, Item = bare }));
        Assert.False(none.RootElement.GetProperty("item").TryGetProperty("file", out _));
    }

    [Theory]
    [InlineData("89504E470D0A1A0A0000000D49484452", "PNG")]
    [InlineData("FFD8FFE000104A464946", "JPEG")]
    [InlineData("474946383961", "GIF")]
    [InlineData("474946383761", "GIF")]
    [InlineData("424D361000000000000036000000", "BMP")]
    [InlineData("49492A00", "TIFF")]
    [InlineData("4D4D002A", "TIFF")]
    [InlineData("4949BC01", "JPEG XR")]
    [InlineData("52494646241000005745425056503820", "WebP")]
    [InlineData("0000001C6674797061766966000000", "AVIF")]
    [InlineData("000000186674797068656963000000", "HEIF")]
    [InlineData("0000002066747970697336000000", null)]
    [InlineData("00000100010010100000", "ICO")]
    [InlineData("424D20746578742C206E6F74", null)]
    [InlineData("89504E47", null)]
    [InlineData("", null)]
    [InlineData("48656C6C6F2C20776F726C6421", null)]
    public void ImageFileFormat_FromTheFirstBytes(string hex, string? expected) =>
        Assert.Equal(expected, ImageFileFormat.Detect(Convert.FromHexString(hex)));

    [Fact]
    public void FromDisk_DescribesTheFileAsRead()
    {
        var path = System.IO.Path.Combine(temp.Path, "BC-TEST shot.png");
        byte[] bytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        File.WriteAllBytes(path, bytes);
        var written = new DateTime(2026, 11, 13, 9, 30, 15, DateTimeKind.Utc);
        File.SetCreationTimeUtc(path, written.AddMinutes(-5));
        File.SetLastWriteTimeUtc(path, written);

        var file = SourceFile.FromDisk(new FileInfo(path), bytes);
        Assert.Equal(path, file.Path);
        Assert.Equal(bytes.Length, file.SizeBytes);
        Assert.Equal(new DateTimeOffset(written.AddMinutes(-5)), file.CreatedUtc);
        Assert.Equal(new DateTimeOffset(written), file.ModifiedUtc);
        Assert.Equal("PNG", file.Format);

        File.SetLastWriteTimeUtc(path, new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(1));
        Assert.Null(SourceFile.FromDisk(new FileInfo(path), bytes).ModifiedUtc);
    }

    [Fact]
    public void TempFolders_PerInstanceAndPerPicture()
    {
        Assert.Equal(@"C:\T\BetterClipboard\Images", TempImageFiles.RootIn(@"C:\T", null));
        Assert.Equal(@"C:\T\BetterClipboard\dir-0a1b2c3d4e5f\Images", TempImageFiles.RootIn(@"C:\T", "dir-0a1b2c3d4e5f"));
        Assert.Equal(@"C:\T\Images\0123456789ab", TempImageFiles.FolderFor(@"C:\T\Images", "0123456789abcdef0123"));
        Assert.Equal(@"C:\T\Images\abc", TempImageFiles.FolderFor(@"C:\T\Images", "abc"));
        Assert.Throws<ArgumentException>(() => TempImageFiles.FolderFor(@"C:\T\Images", @"..\x"));
        Assert.Throws<ArgumentException>(() => TempImageFiles.FolderFor(@"C:\T\Images", ".."));
        Assert.Throws<ArgumentException>(() => TempImageFiles.RootIn(string.Empty, null));
    }

    [Fact]
    public void TempNames_OriginalOrTime()
    {
        var copied = new DateTimeOffset(2026, 11, 13, 9, 5, 1, TimeSpan.Zero);
        var plus2 = TimeZoneInfo.CreateCustomTimeZone("BC-TEST+2", TimeSpan.FromHours(2), "BC-TEST+2", "BC-TEST+2");
        Assert.Equal("chrome_Ab12Cd34Ef.png", TempImageFiles.FileNameFor(ShareXFile, copied, plus2));
        Assert.Equal("copy of it.png", TempImageFiles.FileNameFor(NewerFile, copied, plus2));
        Assert.Equal("Image 2026-11-13 110501.png", TempImageFiles.FileNameFor(null, copied, plus2));
        Assert.Equal("Image 2026-11-13 090501.png", TempImageFiles.FileNameFor(new SourceFile(@"C:\x\...png", null, null, null, null), copied, TimeZoneInfo.Utc));
        Assert.Equal("Image 2026-11-13 090501.png", TempImageFiles.FileNameFor(new SourceFile(@"\\server\", null, null, null, null), copied, TimeZoneInfo.Utc));
    }

    [Fact]
    public void TempSave_ReusesNeverOverwrites()
    {
        var root = System.IO.Path.Combine(temp.Path, "Images");
        byte[] png = [1, 2, 3, 4, 5];
        var first = TempImageFiles.Save(root, "feedfacecafe0001", "shot.png", png, TestData.Now);
        Assert.Equal(System.IO.Path.Combine(root, "feedfacecafe", "shot.png"), first);
        Assert.Equal(png, File.ReadAllBytes(first));
        Assert.Empty(Directory.GetFiles(System.IO.Path.GetDirectoryName(first)!, "*.part"));

        File.SetLastWriteTimeUtc(first, TestData.Now.AddDays(-3).UtcDateTime);
        Assert.Equal(first, TempImageFiles.Save(root, "feedfacecafe0001", "shot.png", png, TestData.Now));
        Assert.Equal(TestData.Now.UtcDateTime, File.GetLastWriteTimeUtc(first));

        File.WriteAllBytes(first, [9, 9, 9]); // "edited in Paint"
        var second = TempImageFiles.Save(root, "feedfacecafe0001", "shot.png", png, TestData.Now);
        Assert.Equal(System.IO.Path.Combine(root, "feedfacecafe", "shot (2).png"), second);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(first));
        Assert.Equal(second, TempImageFiles.Save(root, "feedfacecafe0001", "shot.png", png, TestData.Now));
        Assert.Throws<ArgumentException>(() => TempImageFiles.Save(root, "feedfacecafe0001", @"..\shot.png", png, TestData.Now));
    }

    [Fact]
    public void TempClean_DeletesOldKeepsYoung()
    {
        var root = System.IO.Path.Combine(temp.Path, "Images");
        var old = TempImageFiles.Save(root, "000000000001", "old.png", [1], TestData.Now);
        var young = TempImageFiles.Save(root, "000000000002", "young.png", [2], TestData.Now);
        var leftover = System.IO.Path.Combine(root, "000000000002", "half.png.part");
        File.WriteAllBytes(leftover, [3]);
        File.SetLastWriteTimeUtc(old, TestData.Now.AddDays(-31).UtcDateTime);
        File.SetLastWriteTimeUtc(young, TestData.Now.AddDays(-1).UtcDateTime);
        File.SetLastWriteTimeUtc(leftover, TestData.Now.AddHours(-2).UtcDateTime);

        Assert.Equal(1, TempImageFiles.Clean(root, TestData.Now, keepDays: 30));
        Assert.False(File.Exists(old));
        Assert.False(Directory.Exists(System.IO.Path.GetDirectoryName(old)));
        Assert.True(File.Exists(young));
        Assert.False(File.Exists(leftover));

        Assert.Equal(1, TempImageFiles.Clean(root, TestData.Now, keepDays: 0));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        Assert.Equal(0, TempImageFiles.Clean(System.IO.Path.Combine(temp.Path, "none"), TestData.Now, keepDays: 0));
    }

    [Fact]
    public void Text_MenuLabel()
    {
        // The size follows the current culture's decimal mark (ByteSize_LikeExplorer checks the format itself).
        Assert.Equal($"chrome_Ab12Cd34Ef.png\nPNG · {ByteSizeText.Format(123_456)} · modified 5 min ago", SourceFileText.MenuLabel(ShareXFile, onDisk: true, TestData.Now.AddMinutes(5)));
        Assert.Equal("chrome_Ab12Cd34Ef.png\nmoved or deleted", SourceFileText.MenuLabel(ShareXFile, onDisk: false, TestData.Now));
        Assert.Equal("bare", SourceFileText.MenuLabel(new SourceFile(@"C:\x\bare", null, null, null, null), onDisk: true, TestData.Now));
    }

    [Fact]
    public void Text_ViewerFacts()
    {
        Assert.Equal(["PNG", ByteSizeText.Format(123_456), "1920 × 1080"], SourceFileText.Facts(ShareXFile, 1920, 1080));
        Assert.Equal(["JPG"], SourceFileText.Facts(new SourceFile(@"C:\x\a.jpg", null, null, null, null), null, null));
        Assert.Empty(SourceFileText.Facts(new SourceFile(@"C:\x\a", null, null, null, null), 0, 10));
    }

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1024L, "1 KB")]
    [InlineData(123_456L, "120.6 KB")]
    [InlineData(5L * 1024 * 1024, "5 MB")]
    [InlineData(3L * 1024 * 1024 * 1024 + (768L * 1024 * 1024), "3.75 GB")]
    public void ByteSize_LikeExplorer(long bytes, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(expected, ByteSizeText.Format(bytes));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static ClipCapture Picture(byte seed, ClipOrigin origin, SourceFile? file, DateTimeOffset? at = null, SourceAppInfo? source = null) => new()
    {
        Formats = [new ClipFormatData(ClipFormatNames.Png, Enumerable.Repeat(seed, 64).ToArray())],
        CapturedAtUtc = at ?? TestData.Now,
        Origin = origin,
        Source = source ?? TestData.Notepad,
        File = file,
    };

    private UpsertResult? Upsert(ClipCapture capture, bool bump) =>
        store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: bump);

    private ClipEntry Store(ClipCapture capture, bool bump) => Upsert(capture, bump)!.Entry;
}
