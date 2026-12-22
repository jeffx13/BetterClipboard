using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Everything;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class EverythingIpcTests
{
    private const uint Fields = 0x4 | 0x400 | 0x800;

    private static readonly DateTimeOffset Opened = new DateTimeOffset(2026, 10, 1, 9, 30, 15, TimeSpan.Zero).AddTicks(1_234_567);

    [Fact]
    public void EncodeQuery_IsSevenNumbersThenTheSearch()
    {
        const string Search = "runcount: path:\"BC-TEST שלום\"";
        var bytes = EverythingIpc.EncodeQuery(unchecked((nint)0x7_1234_5678), 42, Search);

        const uint LastOpenedFirst = 26;
        Assert.Equal(
            [0x1234_5678u, 42u, 0u, 0u, uint.MaxValue, Fields, LastOpenedFirst],
            Enumerable.Range(0, 7).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4))));
        Assert.Equal(Search + "\0", Encoding.Unicode.GetString(bytes, 28, bytes.Length - 28));
    }

    [Fact]
    public void EncodeCommandLine_IsTheShowCommandThenUtf8()
    {
        const string Line = "-s \"\\\"C:\\BC-TEST\\שלום.txt\\\"\"";
        var bytes = EverythingIpc.EncodeCommandLine(Line);
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(bytes));
        Assert.Equal(Line + "\0", Encoding.UTF8.GetString(bytes, 4, bytes.Length - 4));
    }

    [Fact]
    public void DecodeReply_ReadsEveryItem()
    {
        var reply = Reply(Fields, (0, Item(@"C:\BC-TEST\שלום עולם.txt", 3u, Opened.ToFileTime())), (1, Item(@"C:\BC-TEST\folder", 0u, 0L)));
        Assert.Equal([new(@"C:\BC-TEST\שלום עולם.txt", false, 3, Opened), new(@"C:\BC-TEST\folder", true, 1, null)], EverythingIpc.DecodeReply(reply));

        Assert.Equal([new(@"C:\BC-TEST\a.txt", false, 1, null)], EverythingIpc.DecodeReply(Reply(0x4, (0, Item(@"C:\BC-TEST\a.txt")))));
        Assert.Empty(EverythingIpc.DecodeReply(Reply(Fields)));
    }

    [Fact]
    public void DecodeReply_RefusesWhatLiesAboutItsSize()
    {
        static void Refused(byte[] reply) => Assert.Throws<FormatException>(() => EverythingIpc.DecodeReply(reply));
        Refused(new byte[19]);

        foreach (uint count in new[] { 1000u, uint.MaxValue })
        {
            var tooMany = Reply(Fields);
            BinaryPrimitives.WriteUInt32LittleEndian(tooMany.AsSpan(4), count);
            Refused(tooMany);
        }

        var outside = Reply(0x4, (0, Item(@"C:\BC-TEST\a.txt")));
        BinaryPrimitives.WriteUInt32LittleEndian(outside.AsSpan(24), (uint)outside.Length + 1);
        Refused(outside);

        Refused(Reply(0x4, (0, [0xFF, 0xFF, 0xFF, 0xFF, 0x41, 0x00, 0x00, 0x00])));
        Refused(Reply(0x4, (0, [0x05, 0x00, 0x00, 0x00, 0x41, 0x00])));
        Refused(Reply(Fields, (0, Item(@"C:\BC-TEST\a.txt", 3u))));
        Refused(Reply(Fields | 0x10, (0, Item(@"C:\BC-TEST\a.txt", 99L, 3u, 0L))));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    [InlineData(2_650_467_744_000_000_000L)]
    public void DecodeReply_TakesAnImpossibleDateAsNone(long fileTime) =>
        Assert.Null(Assert.Single(EverythingIpc.DecodeReply(Reply(Fields, (0, Item(@"C:\BC-TEST\a.txt", 1u, fileTime))))).LastOpened);

    [Theory]
    [InlineData(null, "EVERYTHING_TASKBAR_NOTIFICATION")]
    [InlineData("1.5a", "EVERYTHING_TASKBAR_NOTIFICATION_(1.5a)")]
    public void WindowClassFor_NamesTheInstance(string? instance, string expected) => Assert.Equal(expected, EverythingIpc.WindowClassFor(instance));

    private static byte[] Reply(uint fields, params (uint Flags, byte[] Data)[] items)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (uint value in new[] { (uint)items.Length, (uint)items.Length, 0u, fields, 26u })
        {
            writer.Write(value);
        }

        int dataAt = 20 + items.Length * 8;
        foreach (var (flags, data) in items)
        {
            writer.Write(flags);
            writer.Write(dataAt);
            dataAt += data.Length;
        }

        foreach (var (_, data) in items)
        {
            writer.Write(data);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] Item(params object[] values) => [.. values.SelectMany(value => value switch
    {
        string text => [.. BitConverter.GetBytes(text.Length), .. Encoding.Unicode.GetBytes(text + "\0")],
        uint number => BitConverter.GetBytes(number),
        long time => BitConverter.GetBytes(time),
        _ => throw new ArgumentException("No such field.", nameof(values)),
    })];
}

public sealed class EverythingQueryTests
{
    [Theory]
    [InlineData(null, "runcount:")]
    [InlineData(" \t ", "runcount:")]
    [InlineData("  report   2026 ", "runcount: path:\"report\" path:\"2026\"")]
    [InlineData("a\"b c|d !e ext:png", "runcount: path:\"ab\" path:\"c|d\" path:\"!e\" path:\"ext:png\"")]
    [InlineData("\" שלום", "runcount: path:\"שלום\"")]
    public void Picks_QuotesEachWord(string? typed, string expected) => Assert.Equal(expected, EverythingQuery.Picks(typed));
}

public sealed class EverythingRunHistoryFileTests
{
    [Fact]
    public void Parse_ReadsTheVerifiedFormatNewestFirst()
    {
        var older = At(2026, 9, 30);
        var newer = At(2026, 10, 1);
        var newest = At(2026, 10, 1).AddHours(1);
        var text = "\uFEFFFilename,Run Count,Last Run Date\r\n" +
                   $"\"C:\\BC-TEST\\a,b.txt\",3,{older.ToFileTime()}\r\n" +
                   "\r\n" +
                   $"C:\\BC-TEST\\plain.txt,1,{newest.ToFileTime()}\r\n" +
                   $"\"C:\\BC-TEST\\\"\"quoted\"\" שלום.txt\",12,{newer.ToFileTime()}\r\n";

        var picks = EverythingRunHistoryFile.Parse(text);

        Assert.Equal([@"C:\BC-TEST\plain.txt", @"C:\BC-TEST\""quoted"" שלום.txt", @"C:\BC-TEST\a,b.txt"], picks.Select(p => p.FullPath));
        Assert.Equal([1u, 12u, 3u], picks.Select(p => p.RunCount));
        Assert.Equal([newest, newer, older], picks.Select(p => p.LastOpened!.Value));
        Assert.All(picks, p => Assert.False(p.IsFolder));
    }

    [Fact]
    public void Parse_FindsColumnsByHeaderName()
    {
        var opened = At(2026, 10, 1);
        var pick = Assert.Single(EverythingRunHistoryFile.Parse($"LAST RUN DATE,Extra,filename,run count\n{opened.ToFileTime()},x,C:\\BC-TEST\\a.txt,4\n"));
        Assert.Equal(new EverythingPick(@"C:\BC-TEST\a.txt", false, 4, opened), pick);
    }

    [Fact]
    public void Parse_ToleratesOddRows()
    {
        var text = "Filename,Run Count,Last Run Date\n" +
                   ",5,1\n" +
                   "\"  \",5,1\n" +
                   "C:\\BC-TEST\\no-date.txt,7,soon\n" +
                   "C:\\BC-TEST\\bad-count.txt,-2,\n" +
                   $"C:\\BC-TEST\\dated.txt,x,{At(2026, 10, 1).ToFileTime()}\n" +
                   "C:\\BC-TEST\\short.txt\n";

        var picks = EverythingRunHistoryFile.Parse(text);

        Assert.Equal([@"C:\BC-TEST\dated.txt", @"C:\BC-TEST\no-date.txt", @"C:\BC-TEST\bad-count.txt", @"C:\BC-TEST\short.txt"], picks.Select(p => p.FullPath));
        Assert.Equal([1u, 7u, 1u, 1u], picks.Select(p => p.RunCount));
        Assert.Equal([false, true, true, true], picks.Select(p => p.LastOpened is null));
        Assert.Empty(EverythingRunHistoryFile.Parse("Path,Count\nC:\\BC-TEST\\a.txt,1\n"));
        Assert.Empty(EverythingRunHistoryFile.Parse(string.Empty));
    }

    [Fact]
    public void Parse_DropsAPathCutOffMidWrite()
    {
        var at = At(2026, 10, 1).ToFileTime();
        var cut = $"Filename,Run Count,Last Run Date\n\"C:\\BC-TEST\\whole.txt\",1,{at}\n\"C:\\BC-TEST\\ha";
        Assert.Equal([@"C:\BC-TEST\whole.txt"], EverythingRunHistoryFile.Parse(cut).Select(p => p.FullPath));

        var unterminated = $"Filename,Run Count,Last Run Date\n\"C:\\BC-TEST\\whole.txt\",1,{at}";
        Assert.Equal([@"C:\BC-TEST\whole.txt"], EverythingRunHistoryFile.Parse(unterminated).Select(p => p.FullPath));
    }

    [Fact]
    public void CandidatePaths_CoverAppDataAndPortableCopies()
    {
        Assert.Equal(
            [@"C:\Users\BC-TEST\AppData\Roaming\Everything\Run History.csv", @"D:\Tools\Everything\Run History.csv"],
            EverythingRunHistoryFile.CandidatePaths(@"C:\Users\BC-TEST\AppData\Roaming", @"D:\Tools\Everything", null));
        Assert.Equal(
            [@"D:\Tools\Everything\Run History-1.5a.csv"],
            EverythingRunHistoryFile.CandidatePaths(" ", @"D:\Tools\Everything", "1.5a"));
        Assert.Empty(EverythingRunHistoryFile.CandidatePaths(null, null, null));
    }

    private static DateTimeOffset At(int year, int month, int day) => new(year, month, day, 12, 0, 0, TimeSpan.Zero);
}

public sealed class EverythingTabTests
{
    private static readonly DateTimeOffset Now = TestData.Now;

    [Fact]
    public void Pick_HashNameAndFolder()
    {
        var pick = Pick(@"C:\BC-TEST\Report.TXT", Now);
        Assert.Equal(ContentHasher.ForFiles([@"c:\bc-test\report.txt"]), pick.FilesHash);
        Assert.Equal(ContentClassifier.Classify(TestData.Files(@"C:\BC-TEST\Report.TXT"))!.ContentHash, pick.FilesHash);
        Assert.Equal(("Report.TXT", @"C:\BC-TEST"), (pick.Name, pick.Folder));
        Assert.Equal(("folder", @"C:\BC-TEST"), (Pick(@"C:\BC-TEST\folder\", Now).Name, Pick(@"C:\BC-TEST\folder\", Now).Folder));
        Assert.Equal((@"D:\", (string?)null), (Pick(@"D:\", Now).Name, Pick(@"D:\", Now).Folder));
    }

    [Fact]
    public void Merge_StoredEntriesWin_AtTheNewerTime_ForgottenAndHiddenNeverShow()
    {
        var kept = Pick(@"C:\BC-TEST\kept.txt", Now.AddMinutes(-1));
        var forgotten = Pick(@"C:\BC-TEST\forgotten.txt", Now.AddMinutes(-2));
        var hidden = Pick(@"C:\BC-TEST\hidden.txt", Now.AddMinutes(-3));
        var plain = Pick(@"C:\BC-TEST\plain.txt", Now.AddMinutes(-4));
        var entry = Entry(1, kept.FilesHash, Now.AddMinutes(-10));
        var copy = Entry(2, ContentHasher.ForText("copied in Everything"), Now.AddMinutes(-5));

        var rows = EverythingTab.Merge(
            [entry, copy],
            [kept, forgotten, hidden, plain, plain with { RunCount = 9 }],
            new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase) { [@"c:\bc-test\HIDDEN.txt"] = Now.AddMinutes(-3) },
            new HashSet<string>([forgotten.FilesHash]),
            pinnedFirst: false);

        Assert.Equal([null, plain, null], rows.Select(r => r.Item));
        Assert.Equal([1L, null, 2L], rows.Select(r => r.Entry?.Id));
        Assert.Equal([Now.AddMinutes(-1), Now.AddMinutes(-4), Now.AddMinutes(-5)], rows.Select(r => r.Time));
    }

    [Fact]
    public void Merge_PinnedOnTopOnlyWhenAsked_UndatedLast()
    {
        var pinned = Entry(1, ContentHasher.ForText("pinned"), Now.AddDays(-30), pinned: true);
        var fresh = Pick(@"C:\BC-TEST\fresh.txt", Now);
        var undated = Pick(@"C:\BC-TEST\undated.txt", null);
        var none = new Dictionary<string, DateTimeOffset>();
        var nothingForgotten = new HashSet<string>();

        var pinnedFirst = EverythingTab.Merge([pinned], [undated, fresh], none, nothingForgotten, pinnedFirst: true);
        Assert.Equal([pinned, null, null], pinnedFirst.Select(r => r.Entry));
        Assert.Equal([null, fresh, undated], pinnedFirst.Select(r => r.Item));

        var newestFirst = EverythingTab.Merge([pinned], [undated, fresh], none, nothingForgotten, pinnedFirst: false);
        Assert.Equal([fresh, null, undated], newestFirst.Select(r => r.Item));
        Assert.Equal(DateTimeOffset.MinValue, newestFirst[2].Time);
    }

    [Fact]
    public void Hide_LastsUntilOpenedAgain()
    {
        var opened = Now.AddTicks(1);
        var hidden = EverythingTab.Hide(new Dictionary<string, DateTimeOffset>(), Pick(@"C:\BC-TEST\a.txt", opened), now: Now.AddHours(1));

        Assert.True(EverythingTab.IsHidden(Pick(@"C:\BC-TEST\a.txt", opened), hidden));
        Assert.True(EverythingTab.IsHidden(Pick(@"c:\bc-test\A.TXT", opened.AddTicks(-1)), hidden));
        Assert.False(EverythingTab.IsHidden(Pick(@"C:\BC-TEST\a.txt", opened.AddTicks(1)), hidden));
        Assert.False(EverythingTab.IsHidden(Pick(@"C:\BC-TEST\b.txt", opened), hidden));

        var undated = EverythingTab.Hide(hidden, Pick(@"C:\BC-TEST\undated.txt", null), now: Now.AddHours(1));
        Assert.Equal(Now.AddHours(1), undated[@"C:\BC-TEST\undated.txt"]);
        Assert.True(EverythingTab.IsHidden(Pick(@"C:\BC-TEST\undated.txt", null), undated));
        Assert.Equal(2, undated.Count);
        Assert.Single(hidden); // Hide returns a new map
    }

    [Fact]
    public void HiddenState_RoundTripsExactly_AndSkipsMalformedLines()
    {
        var hides = new Dictionary<string, DateTimeOffset>
        {
            [@"C:\BC-TEST\a.txt"] = Now.AddTicks(1_234_567),
            [@"C:\BC-TEST\שלום עולם\b.txt"] = Now.AddDays(-1),
        };
        var parsed = EverythingTab.ParseHidden(EverythingTab.FormatHidden(hides));
        Assert.Equal(hides.OrderBy(h => h.Key), parsed.OrderBy(h => h.Key));
        Assert.True(parsed.ContainsKey(@"c:\BC-TEST\A.TXT"));

        var ticks = Now.UtcTicks.ToString(CultureInfo.InvariantCulture);
        var messy = string.Join('\n',
            "garbage",
            "\tC:\\BC-TEST\\no-ticks.txt",
            "123\t",
            "-5\tC:\\BC-TEST\\negative.txt",
            "99999999999999999999\tC:\\BC-TEST\\overflow.txt",
            "3155378976000000000\tC:\\BC-TEST\\past-max.txt",
            "x1\tC:\\BC-TEST\\letters.txt",
            $"{ticks}\tC:\\BC-TEST\\dup.txt\r",
            $"{Now.AddTicks(-1).UtcTicks}\tc:\\bc-test\\DUP.txt",
            string.Empty);
        var read = EverythingTab.ParseHidden(messy);
        Assert.Equal([@"C:\BC-TEST\dup.txt"], read.Keys);
        Assert.Equal(Now, read[@"C:\BC-TEST\dup.txt"]);
        Assert.Empty(EverythingTab.ParseHidden(null));
        Assert.Empty(EverythingTab.ParseHidden(string.Empty));
    }

    [Fact]
    public void HiddenState_KeepsEveryHide_NewestFirst()
    {
        var many = Enumerable.Range(0, 600)
            .ToDictionary(i => $@"C:\BC-TEST\{i}.txt", i => Now.AddMinutes(i));
        var all = EverythingTab.FormatHidden(many).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(600, all.Length);
        Assert.EndsWith(@"\599.txt", all[0], StringComparison.Ordinal);
        Assert.EndsWith(@"\0.txt", all[^1], StringComparison.Ordinal);
        Assert.Equal(600, EverythingTab.ParseHidden(string.Join('\n', all)).Count);
        Assert.Equal(601, EverythingTab.Hide(many, Pick(@"C:\BC-TEST\new.txt", Now.AddDays(1)), Now).Count);
    }

    private static EverythingPick Pick(string path, DateTimeOffset? opened) => new(path, false, 1, opened);

    private static ClipEntry Entry(long id, string hash, DateTimeOffset lastUsed, bool pinned = false) => new()
    {
        Id = id,
        Kind = ClipKind.Files,
        ContentHash = hash,
        LastUsedUtc = lastUsed,
        IsPinned = pinned,
        Origin = ClipOrigin.Everything,
    };
}

public sealed class EverythingHistoryTests : IAsyncLifetime
{
    private static readonly SourceAppInfo Everything = new("Everything", @"C:\Program Files\Everything\Everything.exe", "Everything");
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private CaptureRules rules = new() { Retention = RetentionPolicy.Unlimited };
    private ClipStore store = null!;
    private ClipHistoryService service = null!;

    public ValueTask InitializeAsync()
    {
        store = temp.OpenStore();
        service = new ClipHistoryService(store, null, () => rules);
        service.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await service.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public async Task Filter_ListsKeptPicksAndCopiesFromEverything()
    {
        var kept = await Add(PickCapture(@"C:\BC-TEST\kept.txt", TestData.Now.AddMinutes(1)));
        var copied = await Add(TestData.Text("BC-TEST copied path", TestData.Now.AddMinutes(2), source: Everything));
        var byPath = await Add(TestData.Text("BC-TEST by path", TestData.Now.AddMinutes(3), source: new("everything", @"D:\Tools\EVERYTHING.EXE", "Tool")));
        await Add(TestData.Text("BC-TEST lookalike", TestData.Now.AddMinutes(4), source: new("NotEverything", @"C:\x\NotEverything.exe", "Not Everything")));
        await Add(TestData.Text("BC-TEST notepad", TestData.Now.AddMinutes(5)));

        var listed = await service.QueryAsync(new ClipQuery { Filter = ClipFilter.Everything, PinnedFirst = false });

        Assert.Equal([byPath.Id, copied.Id, kept.Id], listed.Select(e => e.Id));
        Assert.Equal(ClipOrigin.Everything, listed[2].Origin);
        Assert.Equal(ClipKind.Files, listed[2].Kind);
    }

    [Fact]
    public async Task EverythingOrigin_BehavesLikeALiveCopy()
    {
        rules = rules with { IsPaused = true };
        Assert.Null(await service.AddAsync(PickCapture(@"C:\BC-TEST\a.txt", TestData.Now)));
        rules = rules with { IsPaused = false, IgnoredProcessNames = new HashSet<string>(["Everything"], StringComparer.OrdinalIgnoreCase) };
        Assert.Null(await service.AddAsync(PickCapture(@"C:\BC-TEST\a.txt", TestData.Now)));
        rules = rules with { IgnoredProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) };

        var first = await Add(PickCapture(@"C:\BC-TEST\a.txt", TestData.Now));
        await service.DeleteAsync([first.Id]);
        Assert.Null(await service.AddAsync(new ClipCapture { Formats = PickCapture(@"C:\BC-TEST\a.txt", TestData.Now).Formats, Origin = ClipOrigin.WindowsHistory }));
        var again = await Add(PickCapture(@"C:\BC-TEST\a.txt", TestData.Now.AddMinutes(1)));
        Assert.NotEqual(first.Id, again.Id);

        await Add(TestData.Text("BC-TEST newer", TestData.Now.AddMinutes(2)));
        var bumped = await Add(PickCapture(@"C:\BC-TEST\a.txt", TestData.Now.AddMinutes(3)));
        Assert.Equal(again.Id, bumped.Id);
        Assert.Equal(again.Id, (await service.QueryAsync(new ClipQuery { PinnedFirst = false, Limit = 1 })).Single().Id);
    }

    [Fact]
    public async Task ForgetFiles_KeepsTheFileOut_StoredOrNot()
    {
        var stored = await Add(TestData.Files(@"C:\BC-TEST\Secret.txt"));
        await service.ForgetFilesAsync([@"c:\bc-test\secret.TXT"], "Everything");
        Assert.Null(await service.GetEntryAsync(stored.Id));
        Assert.Null(await service.AddAsync(TestData.Files(@"C:\BC-TEST\Secret.txt")));
        Assert.Null(await service.AddAsync(PickCapture(@"C:\BC-TEST\SECRET.txt", TestData.Now.AddMinutes(1))));
        var item = Assert.Single(await service.GetForgottenAsync());
        Assert.Equal((ClipKind.Files, 1, "Everything", 2L), (item.Kind, item.FileCount, item.SourceAppName, item.BlockedCount));

        await service.ForgetFilesAsync([@"C:\BC-TEST\never-stored.txt"], null);
        await service.ForgetFilesAsync([@"C:\BC-TEST\Secret.txt"], "Elsewhere");
        Assert.Equal([null, "Everything"], (await service.GetForgottenAsync()).Select(forgotten => forgotten.SourceAppName).Order());
        Assert.Equal(
            new[] { @"C:\BC-TEST\secret.txt", @"C:\BC-TEST\never-stored.txt" }.Select(path => ContentHasher.ForFiles([path])).Order(),
            (await service.GetForgottenFingerprintsAsync()).Order());
    }

    [Fact]
    public void PickFormats_AreAFileCopyOrThePaths()
    {
        var files = ReplayFormats.ForFiles([@"C:\BC-TEST\a.txt", @"C:\BC-TEST\שלום"], plainTextOnly: false);
        Assert.Equal([ClipFormatNames.HDrop, ClipFormatNames.PreferredDropEffect], files.Select(f => f.Name));
        Assert.Equal([@"C:\BC-TEST\a.txt", @"C:\BC-TEST\שלום"], DropFilesCodec.Decode(files[0].Data));
        Assert.Equal(new byte[] { 1, 0, 0, 0 }, files[1].Data);

        var text = Assert.Single(ReplayFormats.ForFiles([@"C:\BC-TEST\a.txt", @"C:\BC-TEST\b.txt"], plainTextOnly: true));
        Assert.Equal(ClipFormatNames.UnicodeText, text.Name);
        Assert.Equal("C:\\BC-TEST\\a.txt\r\nC:\\BC-TEST\\b.txt", UnicodeTextCodec.Decode(text.Data));

        Assert.Throws<ArgumentException>(() => ReplayFormats.ForFiles([], false));
        Assert.Throws<ArgumentException>(() => ReplayFormats.ForFiles([@"C:\BC-TEST\a.txt", " "], true));
    }

    private static ClipCapture PickCapture(string path, DateTimeOffset at) => new()
    {
        Formats = ReplayFormats.ForFiles([path], plainTextOnly: false),
        CapturedAtUtc = at,
        Origin = ClipOrigin.Everything,
        Source = Everything,
    };

    private async Task<ClipEntry> Add(ClipCapture capture) =>
        await service.AddAsync(capture) ?? throw new InvalidOperationException("The capture was not stored.");
}
