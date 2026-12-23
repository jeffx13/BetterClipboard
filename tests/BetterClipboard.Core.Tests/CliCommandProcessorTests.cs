using System.Text;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class CliCommandProcessorTests : IAsyncLifetime
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly FakeClipboard clipboard = new();
    private AppSettings settings = new();
    private ClipHistoryService history = null!;
    private CliCommandProcessor processor = null!;

    public ValueTask InitializeAsync()
    {
        var store = temp.OpenStore();
        history = new ClipHistoryService(store, null, () => new CaptureRules { Retention = RetentionPolicy.Unlimited, IsPaused = settings.IsCapturePaused });
        history.Start();
        processor = new CliCommandProcessor(history, clipboard, new FakeExporter(), () => settings, () => new CliCaptureStats(5, 4, 4, 1, 0, 0, 0), "9.9.9");
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await history.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public async Task List_NewestFirst_Filters_Since_Full()
    {
        var old = await AddText("old pinned", TestData.Now.AddHours(-3), pin: true);
        await AddText("middle", TestData.Now.AddHours(-2));
        var newest = await AddText("newest line\nsecond line", TestData.Now);

        var all = await Run(new CliRequest { Command = CliCommands.List });
        Assert.Equal(["newest line\nsecond line", "middle", "old pinned"], all.Items!.Select(i => i.Preview));
        Assert.Equal(newest.Id, all.Items![0].Id);
        Assert.Null(all.Items![0].Text);

        Assert.Equal(old.Id, (await Run(new CliRequest { Command = CliCommands.List, Filter = "pinned" })).Items!.Single().Id);
        Assert.Single((await Run(new CliRequest { Command = CliCommands.List, Limit = 1 })).Items!);
        Assert.Equal(2, (await Run(new CliRequest { Command = CliCommands.List, Since = TestData.Now.AddHours(-2) })).Items!.Count);
        Assert.Equal("newest line\nsecond line", (await Run(new CliRequest { Command = CliCommands.List, Limit = 1, Full = true })).Items!.Single().Text);
        Assert.Equal(CliErrorCodes.BadRequest, (await Run(new CliRequest { Command = CliCommands.List, Filter = "videos" })).ErrorCode);
    }

    [Fact]
    public async Task List_ShareXFilter_AndOrigin()
    {
        await AddText("unrelated");
        var shot = (await history.AddAsync(TestData.ShareXShot(3, TestData.Now.AddMinutes(1))))!;
        var copy = (await history.AddAsync(TestData.Text("copied in ShareX", TestData.Now.AddMinutes(2), source: TestData.ShareX)))!;

        var items = (await Run(new CliRequest { Command = CliCommands.List, Filter = "ShareX" })).Items!;
        Assert.Equal([copy.Id, shot.Id], items.Select(i => i.Id));
        Assert.Equal(["copied", "sharex"], items.Select(i => i.Origin));
        Assert.Equal("ShareX", items[1].Source);
    }

    [Fact]
    public async Task List_FilesFilter_IncludesPathTexts()
    {
        var files = (await history.AddAsync(TestData.Files(@"C:\BC-TEST\a.txt")))!;
        var paths = await AddText("C:\\BC-TEST\\b.txt\nC:\\BC-TEST\\c.txt", TestData.Now.AddMinutes(1));
        await AddText("BC-TEST and/or", TestData.Now.AddMinutes(2));

        var response = await Run(new CliRequest { Command = CliCommands.List, Filter = "files" });
        var items = response.Items!;
        Assert.Equal([paths.Id, files.Id], items.Select(i => i.Id));
        Assert.Equal(("text", 2), (items[0].Kind, items[0].Paths));
        Assert.Equal(("files", null), (items[1].Kind, items[1].Paths));

        var json = CliJson.Serialize(response);
        Assert.Contains("\"paths\":2", json, StringComparison.Ordinal);
        Assert.Equal(1, json.Split("\"paths\"").Length - 1); // the file list omits it (nulls are not written)
    }

    [Fact]
    public async Task Search_SubstringOrNotFound()
    {
        await AddText("The Windows Clipboard forgets");
        await AddText("שלום עולם", TestData.Now.AddMinutes(1));
        Assert.Equal("The Windows Clipboard forgets", (await Run(new CliRequest { Command = CliCommands.Search, Query = "board" })).Items!.Single().Preview);
        Assert.Equal("שלום עולם", (await Run(new CliRequest { Command = CliCommands.Search, Query = "עולם" })).Items!.Single().Preview);
        Assert.Equal(CliErrorCodes.NotFound, (await Run(new CliRequest { Command = CliCommands.Search, Query = "absent" })).ErrorCode);
    }

    [Theory]
    [InlineData("да", "Да, конечно")]
    [InlineData("éa", "Éa")]
    [InlineData("zg", "中国")]
    public async Task Search_FindsShortWordsOfEveryLanguage(string search, string text)
    {
        await AddText(text);
        Assert.Equal(text, (await Run(new CliRequest { Command = CliCommands.Search, Query = search })).Items!.Single().Preview);
        settings = settings with { SearchPinyin = false };
        Assert.Equal(search != "zg", (await Run(new CliRequest { Command = CliCommands.Search, Query = search })).Ok);
    }

    [Fact]
    public async Task Grep_LinesCaseAndSafety()
    {
        var log = await AddText("start\nERROR: disk full\nok\nerror: retry");
        await AddText("unrelated", TestData.Now.AddMinutes(1));

        var sensitive = await Run(new CliRequest { Command = CliCommands.Grep, Query = "ERROR" });
        var item = sensitive.Items!.Single();
        Assert.Equal(log.Id, item.Id);
        Assert.Equal([2], item.Matches!.Select(m => m.Line));
        Assert.Equal("ERROR: disk full", item.Matches![0].Text);
        Assert.Equal(2, sensitive.Scanned);

        var insensitive = await Run(new CliRequest { Command = CliCommands.Grep, Query = "^error", IgnoreCase = true });
        Assert.Equal([2, 4], insensitive.Items!.Single().Matches!.Select(m => m.Line));

        Assert.Equal(CliErrorCodes.NotFound, (await Run(new CliRequest { Command = CliCommands.Grep, Query = "zzz" })).ErrorCode);
        Assert.Equal(CliErrorCodes.NotFound, (await Run(new CliRequest { Command = CliCommands.Grep, Query = "ERROR", Since = TestData.Now.AddSeconds(30) })).ErrorCode);
        Assert.Equal(CliErrorCodes.BadRequest, (await Run(new CliRequest { Command = CliCommands.Grep, Query = "(unclosed" })).ErrorCode);

        await AddText(new string('a', 40) + "!", TestData.Now.AddMinutes(2));
        var slow = await Run(new CliRequest { Command = CliCommands.Grep, Query = "^(a+)+$" });
        Assert.Equal(CliErrorCodes.BadRequest, slow.ErrorCode);
        Assert.Contains("too slow", slow.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Get_TextAndTargeting()
    {
        var first = await AddText("  exact\ttext\r\n", TestData.Now.AddMinutes(-1));
        await AddText("latest", TestData.Now);

        var latest = await Run(new CliRequest { Command = CliCommands.Get });
        Assert.Equal("latest", latest.Content!.Text);
        Assert.Equal("text/plain", latest.Content.MediaType);
        Assert.Equal("  exact\ttext\r\n", (await Run(new CliRequest { Command = CliCommands.Get, Id = first.Id })).Content!.Text);
        Assert.Equal(first.Id, (await Run(new CliRequest { Command = CliCommands.Get, Recent = 2 })).Item!.Id);
        Assert.Equal(CliErrorCodes.NotFound, (await Run(new CliRequest { Command = CliCommands.Get, Id = 999 })).ErrorCode);
        Assert.Equal(CliErrorCodes.NotFound, (await Run(new CliRequest { Command = CliCommands.Get, Recent = 5 })).ErrorCode);
        Assert.Equal(CliErrorCodes.BadRequest, (await Run(new CliRequest { Command = CliCommands.Get, Format = "mp3" })).ErrorCode);
    }

    [Fact]
    public async Task Get_Representations()
    {
        var rich = await history.AddAsync(TestData.Rich("bold", "Version:0.9\r\nStartHTML:-1\r\nEndHTML:-1\r\nStartFragment:-1\r\nEndFragment:-1\r\n<b>bold</b>"));
        Assert.Equal("<b>bold</b>", (await Run(new CliRequest { Command = CliCommands.Get, Id = rich!.Id, Format = "html" })).Content!.Text);
        Assert.Equal(CliErrorCodes.Unsupported, (await Run(new CliRequest { Command = CliCommands.Get, Id = rich.Id, Format = "rtf" })).ErrorCode);

        var files = await history.AddAsync(TestData.Files(@"C:\a.txt", @"C:\b c.txt"));
        var fileContent = (await Run(new CliRequest { Command = CliCommands.Get, Id = files!.Id })).Content!;
        Assert.Equal("files", fileContent.Format);
        Assert.Equal([@"C:\a.txt", @"C:\b c.txt"], fileContent.Files);
        Assert.Equal("C:\\a.txt\nC:\\b c.txt", fileContent.Text);

        var image = await history.AddAsync(new ClipCapture { Formats = [new ClipFormatData(ClipFormatNames.Dib, [1, 2, 3])], CapturedAtUtc = TestData.Now });
        var png = (await Run(new CliRequest { Command = CliCommands.Get, Id = image!.Id })).Content!;
        Assert.Equal("image/png", png.MediaType);
        Assert.Equal(FakeExporter.Png, Convert.FromBase64String(png.DataBase64!));

        var inventory = await Run(new CliRequest { Command = CliCommands.Get, Id = image.Id, Format = "formats" });
        Assert.Equal(new CliFormatInfo(ClipFormatNames.Dib, 3), inventory.Content!.StoredFormats!.Single());
        Assert.Equal("CF_DIB\t3\n", CliOutput.Render(CliCommands.Get, inventory, TestData.Now));
    }

    [Fact]
    public async Task Copy_ReplaysAndMarksUsed()
    {
        var rich = await history.AddAsync(TestData.Rich("bold", "<b>bold</b>"));
        await AddText("newer", TestData.Now.AddMinutes(5));

        var copied = await Run(new CliRequest { Command = CliCommands.Copy, Id = rich!.Id });
        Assert.True(copied.Ok);
        Assert.Equal([ClipFormatNames.UnicodeText, ClipFormatNames.Html], clipboard.Last!.Select(f => f.Name));
        Assert.Contains($"item {rich.Id}", copied.Message, StringComparison.Ordinal);

        await Run(new CliRequest { Command = CliCommands.Copy, Id = rich.Id, PlainText = true });
        Assert.Equal([ClipFormatNames.UnicodeText], clipboard.Last!.Select(f => f.Name));
        Assert.True(copied.Item!.UseCount >= 2);

        // A use also where it does not move the item.
        settings = settings with { MoveToTopOnPaste = false };
        var older = await AddText("older", TestData.Now.AddMinutes(-5));
        copied = await Run(new CliRequest { Command = CliCommands.Copy, Id = older.Id });
        Assert.Equal((older.UseCount + 1, older.LastUsedUtc), (copied.Item!.UseCount, copied.Item.LastUsed));
    }

    [Fact]
    public async Task Put_WritesAndRecords()
    {
        var put = await Run(new CliRequest { Command = CliCommands.Put, Text = "from an agent ✓" });
        Assert.True(put.Ok);
        Assert.Equal("from an agent ✓", UnicodeTextCodec.Decode(clipboard.Last!.Single().Data));
        Assert.Equal("bclip", put.Item!.Source);
        Assert.Equal("copied", put.Item.Origin);
        Assert.Equal("from an agent ✓", (await Run(new CliRequest { Command = CliCommands.Get })).Content!.Text);

        settings = settings with { IsCapturePaused = true };
        var paused = await Run(new CliRequest { Command = CliCommands.Put, Text = "not recorded" });
        Assert.True(paused.Ok);
        Assert.Null(paused.Item);
        Assert.Equal("not recorded", UnicodeTextCodec.Decode(clipboard.Last!.Single().Data));

        Assert.Equal(CliErrorCodes.BadRequest, (await Run(new CliRequest { Command = CliCommands.Put, Text = "" })).ErrorCode);
    }

    [Fact]
    public async Task Pin_Unpin_Delete()
    {
        var item = await AddText("keep me");
        Assert.True((await Run(new CliRequest { Command = CliCommands.Pin })).Item!.Pinned);
        Assert.False((await Run(new CliRequest { Command = CliCommands.Unpin, Id = item.Id })).Item!.Pinned);

        Assert.Equal(CliErrorCodes.BadRequest, (await Run(new CliRequest { Command = CliCommands.Delete })).ErrorCode);
        Assert.Equal($"Deleted item {item.Id} ({item.SizeBytes} B).", (await Run(new CliRequest { Command = CliCommands.Delete, Recent = 1 })).Message);
        Assert.Equal(CliErrorCodes.NotFound, (await Run(new CliRequest { Command = CliCommands.Get, Id = item.Id })).ErrorCode);
    }

    [Fact]
    public async Task Forget_NeedsTarget_DeletesAndKeepsOut()
    {
        var item = await AddText("BC-TEST api key");
        var lookAlike = await AddText("BC-TEST api key\r\n", TestData.Now.AddMinutes(1));

        Assert.Equal(CliErrorCodes.BadRequest, (await Run(new CliRequest { Command = CliCommands.Forget })).ErrorCode);
        var forgotten = await Run(new CliRequest { Command = CliCommands.Forget, Id = item.Id });
        Assert.True(forgotten.Ok);
        Assert.Equal(item.Id, forgotten.Item!.Id);
        Assert.StartsWith($"Forgot item {item.Id} (and 1 look-alike copy) forever", forgotten.Message, StringComparison.Ordinal);
        Assert.Equal(CliErrorCodes.NotFound, (await Run(new CliRequest { Command = CliCommands.Get, Id = lookAlike.Id })).ErrorCode);
        Assert.Equal(CliErrorCodes.NotFound, (await Run(new CliRequest { Command = CliCommands.Forget, Id = item.Id })).ErrorCode);

        var put = await Run(new CliRequest { Command = CliCommands.Put, Text = "BC-TEST api key" });
        Assert.True(put.Ok);
        Assert.Null(put.Item);
        Assert.Contains("forgotten forever", put.Message, StringComparison.Ordinal);
        Assert.Equal("BC-TEST api key", UnicodeTextCodec.Decode(clipboard.Last!.Single().Data));

        Assert.Equal(1, (await Run(new CliRequest { Command = CliCommands.Status })).Status!.Forgotten);
    }

    [Fact]
    public async Task Wait_NextCopyOrTimeout()
    {
        await AddText("before waiting", TestData.Now.AddHours(-1));
        var waiting = Run(new CliRequest { Command = CliCommands.Wait, TimeoutSeconds = 10 });
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(waiting.IsCompleted);

        // Pasted, kept from a Notepad++ tab, and pasted as another text: none of it was copied.
        await history.MarkUsedAsync(1);
        await history.AddAsync(TestData.Text("from a tab", origin: ClipOrigin.NotepadPlusPlusTab));
        await history.AddAsync(TestData.Text("PASTED IN CAPITALS"));
        await history.AddAsync(FromClipboard("copied while waiting\nline 2"));
        var arrived = await waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(arrived.Ok);
        Assert.Equal("copied while waiting\nline 2", arrived.Item!.Text);

        // Copied again, and put there by another bclip.
        waiting = Run(new CliRequest { Command = CliCommands.Wait, TimeoutSeconds = 10 });
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await history.AddAsync(FromClipboard("before waiting"));
        Assert.Equal("before waiting", (await waiting).Item!.Text);
        waiting = Run(new CliRequest { Command = CliCommands.Wait, TimeoutSeconds = 10 });
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await Run(new CliRequest { Command = CliCommands.Put, Text = "from a script" });
        Assert.Equal("from a script", (await waiting).Item!.Text);

        var timeout = await Run(new CliRequest { Command = CliCommands.Wait, TimeoutSeconds = 1 });
        Assert.Equal(CliErrorCodes.Timeout, timeout.ErrorCode);

        settings = settings with { IsCapturePaused = true };
        Assert.Equal(CliErrorCodes.Paused, (await Run(new CliRequest { Command = CliCommands.Wait, TimeoutSeconds = 3600 })).ErrorCode);

        static ClipCapture FromClipboard(string text) => new()
        {
            Formats = [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(text))],
            CapturedAtUtc = TestData.Now.AddMinutes(1),
            ClipboardSequence = 7,
        };
    }

    [Fact]
    public async Task Lists_SayWhetherMoreFollow()
    {
        for (int i = 1; i <= 5; i++)
        {
            await AddText($"BC-TEST row {i}", TestData.Now.AddMinutes(i));
        }

        await AddText("unrelated", TestData.Now.AddMinutes(9));
        var list = await Run(new CliRequest { Command = CliCommands.List, Limit = 2 });
        Assert.Equal((6, true, "Items 1 to 2 of 6; the next ones: --offset 2"), (list.Total, list.More, list.Message));

        foreach (string command in new[] { CliCommands.Search, CliCommands.Grep })
        {
            var first = await Run(new CliRequest { Command = command, Query = "row", Limit = 2 });
            Assert.True(first.More);
            Assert.Equal(["BC-TEST row 5", "BC-TEST row 4"], first.Items!.Select(item => item.Preview));
            var last = await Run(new CliRequest { Command = command, Query = "row", Limit = 2, Offset = 4 });
            Assert.Equal(["BC-TEST row 1"], last.Items!.Select(item => item.Preview));
            Assert.Equal((5, false), (last.Total, last.More));
            var beyond = await Run(new CliRequest { Command = command, Query = "row", Offset = 5 });
            Assert.Equal((CliErrorCodes.NotFound, 5), (beyond.ErrorCode, beyond.Total));
            Assert.StartsWith("Only 5 items match", beyond.Error, StringComparison.Ordinal);
            Assert.False((await Run(new CliRequest { Command = command, Query = "row", Limit = 5 })).More);
        }
    }

    [Fact]
    public async Task Titles_SetFoundAndRemoved()
    {
        var text = await AddText("Dear Sir or Madam", TestData.Now);
        var picture = (await history.AddAsync(new ClipCapture { Formats = [new ClipFormatData(ClipFormatNames.Dib, [1, 2, 3])], CapturedAtUtc = TestData.Now.AddMinutes(1) }))!;

        var titled = await Run(new CliRequest { Command = CliCommands.Title, Id = picture.Id, Text = " Invoice\nMarch " });
        Assert.Equal(("Invoice March", $"Item {picture.Id} has the title \"Invoice March\" now."), (titled.Item!.Title, titled.Message));
        Assert.Equal(CliErrorCodes.BadRequest, (await Run(new CliRequest { Command = CliCommands.Title, Text = "no item" })).ErrorCode);
        Assert.Equal(CliErrorCodes.NotFound, (await Run(new CliRequest { Command = CliCommands.Title, Id = 999, Text = "x" })).ErrorCode);

        await Run(new CliRequest { Command = CliCommands.Title, Id = text.Id, Text = "Letter" });
        var found = (await Run(new CliRequest { Command = CliCommands.Grep, Query = "^invoice", IgnoreCase = true, Full = true })).Items!.Single();
        Assert.Equal((picture.Id, null), (found.Id, found.Text));
        Assert.Equal([new CliMatch(0, "Invoice March", Title: true)], found.Matches!);
        Assert.Equal([1], (await Run(new CliRequest { Command = CliCommands.Grep, Query = "Madam" })).Items!.Single().Matches!.Select(match => match.Line));

        Assert.Null((await Run(new CliRequest { Command = CliCommands.Title, Id = picture.Id, Text = "" })).Item!.Title);
        Assert.Equal(CliErrorCodes.NotFound, (await Run(new CliRequest { Command = CliCommands.Grep, Query = "Invoice" })).ErrorCode);
    }

    [Fact]
    public async Task Groups_ListedFilledAndEmptied()
    {
        var a = await AddText("BC-TEST a", TestData.Now);
        var b = await AddText("BC-TEST b", TestData.Now.AddMinutes(1));
        var none = await Run(new CliRequest { Command = CliCommands.Groups });
        Assert.Empty(none.Groups!);
        Assert.StartsWith("There are no groups yet.", none.Message, StringComparison.Ordinal);

        string icon = Presentation.GroupIconCatalog.All[0].Glyph;
        await history.CreateGroupAsync("Work", icon);
        await history.CreateGroupAsync("Twice", icon);
        var twin = await history.CreateGroupAsync("Twice", icon);

        var put = await Run(new CliRequest { Command = CliCommands.Group, Group = "work", Ids = [a.Id, 999, b.Id] });
        Assert.Equal("Put 2 items into the group \"Work\". Not found: 999.", put.Message);
        Assert.All(put.Items!, item => Assert.Equal(["Work"], item.GroupNames!));
        Assert.Equal($"Already in the group \"Work\": {b.Id}.", (await Run(new CliRequest { Command = CliCommands.Group, Group = "Work", Recent = 1 })).Message);
        await history.DeleteLaterAsync([b.Id], batch: 1);
        await Run(new CliRequest { Command = CliCommands.Group, Group = "Work", Ids = [b.Id] });
        await history.DeletePendingAsync();
        Assert.NotNull(await history.GetEntryAsync(b.Id));
        Assert.Equal([2L, 0L, 0L], (await Run(new CliRequest { Command = CliCommands.Groups })).Groups!.Select(group => group.Items));

        var taken = await Run(new CliRequest { Command = CliCommands.Ungroup, Group = "Work", Ids = [a.Id] });
        Assert.Equal(($"Took item {a.Id} out of the group \"Work\".", (int?)null), (taken.Message, taken.Items!.Single().Groups));
        foreach (var request in new[] { new CliRequest { Command = CliCommands.List }, new CliRequest { Command = CliCommands.Search, Query = "test" }, new CliRequest { Command = CliCommands.Grep, Query = "TEST" } })
        {
            Assert.Equal(b.Id, (await Run(request with { Group = "Work" })).Items!.Single().Id);
        }

        var unknown = await Run(new CliRequest { Command = CliCommands.List, Group = "Wrok" });
        Assert.Equal((CliErrorCodes.BadRequest, "Unknown group 'Wrok' (use Work, Twice, Twice)."), (unknown.ErrorCode, unknown.Error));
        Assert.Contains("Use the id", (await Run(new CliRequest { Command = CliCommands.Group, Group = "Twice", Ids = [a.Id] })).Error, StringComparison.Ordinal);
        Assert.True((await Run(new CliRequest { Command = CliCommands.Group, Group = $"{twin.Id}", Ids = [a.Id] })).Ok);
        Assert.Equal(CliErrorCodes.NotFound, (await Run(new CliRequest { Command = CliCommands.Group, Group = "Work", Ids = [999] })).ErrorCode);
    }

    [Fact]
    public async Task Status_And_Refusals()
    {
        await AddText("one");
        var status = (await Run(new CliRequest { Command = CliCommands.Status })).Status!;
        Assert.Equal("9.9.9", status.Version);
        Assert.Equal(1, status.Items);
        Assert.Equal(1, status.Capture!.Superseded);

        Assert.Equal(CliErrorCodes.BadRequest, (await Run(new CliRequest { Command = "format-disk" })).ErrorCode);
        Assert.Equal(CliErrorCodes.BadRequest, (await Run(new CliRequest { Command = CliCommands.List, ProtocolVersion = 99 })).ErrorCode);
        Assert.True((await Run(new CliRequest { Command = CliCommands.List, ProtocolVersion = 1 })).Ok);
        Assert.True((await Run(new CliRequest { Command = CliCommands.List, ProtocolVersion = 2 })).Ok);
    }

    [Fact]
    public async Task List_SortBySize_LargestFirst()
    {
        var small = await AddText("BC-TEST sized small", TestData.Now.AddHours(-3), pin: true);
        var big = await AddText("BC-TEST sized " + new string('b', 5000), TestData.Now.AddHours(-2));
        var middle = await AddText("BC-TEST sized " + new string('m', 1000), TestData.Now.AddHours(-1));
        var group = await history.CreateGroupAsync("Work", Presentation.GroupIconCatalog.All[0].Glyph);
        await history.AddToGroupAsync([middle.Id], group.Id);

        var bySize = (await Run(new CliRequest { Command = CliCommands.List, Sort = "size" })).Items!;
        Assert.Equal([big.Id, middle.Id, small.Id], bySize.Select(i => i.Id));
        Assert.Equal([(int?)null, 1, null], bySize.Select(i => i.Groups));
        Assert.True(bySize[0].SizeBytes > bySize[1].SizeBytes);

        var recent = (await Run(new CliRequest { Command = CliCommands.List })).Items!;
        Assert.Equal([middle.Id, big.Id, small.Id], recent.Select(i => i.Id));
        Assert.Equal([big.Id, middle.Id], (await Run(new CliRequest { Command = CliCommands.Search, Query = "sized", Sort = "size", Limit = 2 })).Items!.Select(i => i.Id));
        Assert.Equal(CliErrorCodes.BadRequest, (await Run(new CliRequest { Command = CliCommands.List, Sort = "alphabetical" })).ErrorCode);
    }

    [Fact]
    public async Task Delete_SeveralIds()
    {
        var a = await AddText("BC-TEST delete a", TestData.Now.AddMinutes(-3));
        var b = await AddText("BC-TEST delete b", TestData.Now.AddMinutes(-2));
        var kept = await AddText("BC-TEST delete kept", TestData.Now.AddMinutes(-1));

        var deleted = await Run(new CliRequest { Command = CliCommands.Delete, Ids = [a.Id, 999_999, b.Id, a.Id] });
        Assert.True(deleted.Ok);
        Assert.Equal([a.Id, b.Id], deleted.Items!.Select(i => i.Id));
        Assert.Equal($"Deleted 2 items ({CliOutput.FormatBytes(a.SizeBytes + b.SizeBytes)}). Not found: 999999.", deleted.Message);
        Assert.Equal([kept.Id], (await Run(new CliRequest { Command = CliCommands.List })).Items!.Select(i => i.Id));

        var none = await Run(new CliRequest { Command = CliCommands.Delete, Ids = [999_999, 999_998] });
        Assert.Equal(CliErrorCodes.NotFound, none.ErrorCode);
        Assert.Equal("Not found: 999999, 999998.", none.Error);
    }

    [Fact]
    public async Task Status_ReportsTheBudget()
    {
        var counted = await AddText("BC-TEST counted " + new string('c', 3000), TestData.Now.AddMinutes(-2));
        var pinned = await AddText("BC-TEST pinned", TestData.Now.AddMinutes(-1), pin: true);
        settings = settings with { MaxTotalSizeMB = 1, RetentionDays = 3 };

        var budget = (await Run(new CliRequest { Command = CliCommands.Status })).Status!.Budget!;
        Assert.Equal((counted.SizeBytes, (long?)(1024 * 1024), 1L, 1L, pinned.SizeBytes, (int?)3), (budget.UsedBytes, budget.BudgetBytes, budget.CountedItems, budget.ProtectedItems, budget.ProtectedBytes, budget.KeepDays));
        Assert.Equal(Math.Round(counted.SizeBytes * 100.0 / (1024 * 1024), 1), budget.PercentUsed);
        Assert.Equal(counted.SizeBytes, budget.LargestItemBytes);
        Assert.True(budget.DatabaseBytes > 0);

        settings = settings with { MaxTotalSizeMB = 0, RetentionDays = 0 };
        var unlimited = (await Run(new CliRequest { Command = CliCommands.Status })).Status!.Budget!;
        Assert.Equal(((long?)null, (double?)null, (int?)null), (unlimited.BudgetBytes, unlimited.PercentUsed, unlimited.KeepDays));
    }

    private Task<CliResponse> Run(CliRequest request) => processor.ExecuteAsync(request, TestContext.Current.CancellationToken);

    private async Task<ClipEntry> AddText(string text, DateTimeOffset? at = null, bool pin = false) =>
        (await history.AddAsync(TestData.Text(text, at, pin: pin)))!;

    private sealed class FakeClipboard : IClipboardWriter
    {
        public IReadOnlyList<ClipFormatData>? Last { get; private set; }

        public Task WriteAsync(IReadOnlyList<ClipFormatData> formats)
        {
            Last = formats;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeExporter : IImageExporter
    {
        public static readonly byte[] Png = Encoding.ASCII.GetBytes("fake-png");

        public Task<byte[]?> ToPngAsync(IReadOnlyList<ClipFormatData> formats, CancellationToken cancellationToken) =>
            Task.FromResult<byte[]?>(formats.Any(f => f.Name is ClipFormatNames.Dib or ClipFormatNames.DibV5) ? Png : null);
    }
}
