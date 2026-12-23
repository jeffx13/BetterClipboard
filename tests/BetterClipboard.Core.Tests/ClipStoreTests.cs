using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class ClipStoreTests : IDisposable
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly ClipStore store;

    public ClipStoreTests()
    {
        store = temp.OpenStore();
    }

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Initialize_IsIdempotentAndPersistent()
    {
        Add(TestData.Text("persist me"));
        store.Initialize();
        var reopened = temp.OpenStore();
        Assert.Equal("persist me", reopened.Query(new ClipQuery()).Single().Preview);
    }

    [Fact]
    public void Upsert_LiveDuplicate_BumpsAndReplacesFormats()
    {
        var first = Add(TestData.Text("same", TestData.Now.AddMinutes(-10)))!;
        Add(TestData.Text("other", TestData.Now.AddMinutes(-5)));
        var again = store.Upsert(TestData.Rich("same", "<b>same</b>"), ContentClassifier.Classify(TestData.Rich("same", "<b>same</b>"))!, null, bumpIfExists: true)!;

        Assert.False(again.IsNew);
        Assert.True(again.Changed);
        Assert.Equal(first.Entry.Id, again.Entry.Id);
        Assert.Equal(2, again.Entry.UseCount);
        Assert.Equal(ClipKind.RichText, again.Entry.Kind);
        Assert.Equal([ClipFormatNames.UnicodeText, ClipFormatNames.Html], store.GetFormats(first.Entry.Id).Select(f => f.Name));
        Assert.Equal(2, store.GetStats().Count);
    }

    [Fact]
    public void Upsert_ImportOfExisting_OnlyAddsPin()
    {
        var live = Add(TestData.Text("pinned in win+v", TestData.Now))!;
        var import = TestData.Text("pinned in win+v", TestData.Now.AddDays(-3), ClipOrigin.WindowsHistory, pin: true);
        var result = store.Upsert(import, ContentClassifier.Classify(import)!, null, bumpIfExists: false)!;

        Assert.False(result.IsNew);
        Assert.True(result.Changed);
        Assert.True(result.Entry.IsPinned);
        Assert.Equal(live.Entry.LastUsedUtc, result.Entry.LastUsedUtc);
        Assert.Equal(1, result.Entry.UseCount);

        var noop = store.Upsert(import, ContentClassifier.Classify(import)!, null, bumpIfExists: false)!;
        Assert.False(noop.Changed);
    }

    [Fact]
    public void Delete_TombstonesAgainstImportOnly()
    {
        var entry = Add(TestData.Text("secret"))!.Entry;
        Assert.True(store.Delete(entry.Id, TestData.Now));
        Assert.Empty(store.GetFormats(entry.Id));

        var import = TestData.Text("secret", TestData.Now.AddMinutes(1), ClipOrigin.WindowsHistory);
        Assert.Null(store.Upsert(import, ContentClassifier.Classify(import)!, null, bumpIfExists: false));

        Assert.NotNull(Add(TestData.Text("secret", TestData.Now.AddMinutes(2))));
        Assert.NotNull(store.Upsert(import, ContentClassifier.Classify(import)!, null, bumpIfExists: false));
    }

    [Fact]
    public void ClearUnpinned_KeepsPinsAndSuppressesOlderImports()
    {
        var pinned = Add(TestData.Text("keep", pin: true))!.Entry;
        Add(TestData.Text("drop"));
        Assert.Equal(1, store.Clear(everything: false, TestData.Now.AddMinutes(1)));
        Assert.Equal(pinned.Id, store.Query(new ClipQuery()).Single().Id);

        var older = TestData.Text("old import", TestData.Now, ClipOrigin.WindowsHistory);
        Assert.Null(store.Upsert(older, ContentClassifier.Classify(older)!, null, bumpIfExists: false));
        var newer = TestData.Text("new import", TestData.Now.AddMinutes(2), ClipOrigin.WindowsHistory);
        Assert.NotNull(store.Upsert(newer, ContentClassifier.Classify(newer)!, null, bumpIfExists: false));
    }

    [Fact]
    public void ClearLater_TakesAllOffTheLists_AndSparesWhatTheUserDoesSomethingWith()
    {
        string[] since = ["copied since", "used since", "pinned since", "grouped since", "titled since", "edited since"];
        foreach (string text in (string[])["old", "older", .. since])
        {
            Add(TestData.Text(text));
        }

        Add(TestData.Text("pinned", pin: true));
        long picture = Add(TestData.Image(1))!.Entry.Id;
        var ids = store.Query(new ClipQuery()).ToDictionary(entry => entry.Preview, entry => entry.Id);
        string[] Listed() => [.. store.Query(new ClipQuery()).Select(entry => entry.Preview).Order()];
        var later = TestData.Now.AddMinutes(2);

        Assert.Equal(9, store.ClearLater(batch: 1, TestData.Now.AddMinutes(1)));
        Assert.Equal(0, store.ClearLater(batch: 1, TestData.Now.AddMinutes(1)));
        Assert.Equal(["pinned"], Listed());
        Assert.Empty(store.Query(new ClipQuery { SearchText = "old" }));
        Assert.Equal((1, 1L), (store.Count(new ClipQuery()), store.GetStats().Count));

        Add(TestData.Text("copied since", later));
        store.Touch(ids["used since"], TestData.Now, toTop: false);
        store.SetPinned(ids["pinned since"], true, later);
        store.AddToGroup(ids["grouped since"], store.CreateGroup("Work", "\uE821", TestData.Now).Id, later);
        store.SetTitle(ids["titled since"], "A title");
        var typed = TestData.Text("edited since!", later);
        store.ReplaceContent(ids["edited since"], typed, ContentClassifier.Classify(typed)!);
        Assert.NotNull(store.SetPictureText(picture, "read by the app itself"));
        string[] kept = [.. since.Select(text => text == "edited since" ? "edited since!" : text).Append("pinned").Order()];
        Assert.Equal(kept, Listed());

        Assert.Equal([ids["old"], ids["older"], picture], store.DeletePending(batch: 1, later).Order());
        Assert.Equal(kept, Listed());
        Assert.Null(store.GetEntry(ids["old"]));
        var import = TestData.Text("copied before the clear", TestData.Now, ClipOrigin.WindowsHistory);
        Assert.Null(store.Upsert(import, ContentClassifier.Classify(import)!, null, bumpIfExists: false));
    }

    [Fact]
    public void DeleteLater_SparesWhatIsPinnedOrGroupedOnceMore()
    {
        long pinned = Add(TestData.Text("pinned", pin: true))!.Entry.Id, grouped = Add(TestData.Text("grouped"))!.Entry.Id;
        long group = store.CreateGroup("Work", "\uE821", TestData.Now).Id;
        store.AddToGroup(grouped, group, TestData.Now);
        store.DeleteLater([pinned, grouped], batch: 1);
        Assert.Equal(0, store.GetGroups().Single().ItemCount);

        store.SetPinned(pinned, true, TestData.Now);
        store.AddToGroup(grouped, group, TestData.Now);
        Assert.Empty(store.DeletePending(batch: 1, TestData.Now));
        Assert.Equal(1, store.GetGroups().Single().ItemCount);
    }

    [Fact]
    public void DeleteLater_ComesBackOrGoesABatchAtATime_AlsoAfterARestart()
    {
        long one = Add(TestData.Text("one"))!.Entry.Id, two = Add(TestData.Text("two"))!.Entry.Id, three = Add(TestData.Text("three", pin: true))!.Entry.Id;
        store.DeleteLater([one], batch: 1);
        store.DeleteLater([two, three, 999], batch: 2);
        Assert.Empty(store.Query(new ClipQuery()));
        Assert.Empty(store.ReadPinned().Clips);

        store.BringBack(batch: 1);
        Assert.Equal([one], store.Query(new ClipQuery()).Select(entry => entry.Id));
        Assert.Empty(store.DeletePending(batch: 1, TestData.Now));

        store.DeleteLater([one], batch: 3);
        Assert.Equal([one], store.DeletePending(batch: 3, TestData.Now));
        store.Dispose();
        store.Initialize();
        Assert.Empty(store.Query(new ClipQuery()));
        Assert.Equal([two, three], store.DeletePending(batch: null, TestData.Now).Order());

        // An import brings back nothing deleted, but what else was copied before: nothing was cleared.
        var again = TestData.Text("two", TestData.Now.AddDays(1), ClipOrigin.WindowsHistory);
        Assert.Null(store.Upsert(again, ContentClassifier.Classify(again)!, null, bumpIfExists: false));
        var other = TestData.Text("other", TestData.Now.AddDays(-1), ClipOrigin.WindowsHistory);
        Assert.NotNull(store.Upsert(other, ContentClassifier.Classify(other)!, null, bumpIfExists: false));
    }

    [Fact]
    public void Query_OrdersPinnedFirstThenRecency()
    {
        var old = Add(TestData.Text("old", TestData.Now.AddHours(-2)))!.Entry;
        Add(TestData.Text("new", TestData.Now));
        store.SetPinned(old.Id, true, TestData.Now);

        Assert.Equal(["old", "new"], store.Query(new ClipQuery()).Select(e => e.Preview));
        Assert.Equal(["new", "old"], store.Query(new ClipQuery { PinnedFirst = false }).Select(e => e.Preview));
    }

    [Fact]
    public void ArmedRow_OfAPinnedFirstPage_IsTheNewestCopy_BelowThePins()
    {
        var pinOld = Add(TestData.Text("BC-TEST pin old note", TestData.Now.AddDays(-30)))!.Entry;
        var pinPasted = Add(TestData.Text("BC-TEST pin pasted note", TestData.Now.AddDays(-20)))!.Entry;
        Add(TestData.Text("BC-TEST older copy note", TestData.Now.AddMinutes(-10)));
        var newest = Add(TestData.Text("BC-TEST newest copy note", TestData.Now.AddMinutes(-1)))!.Entry;
        Add(TestData.Text("BC-TEST copy without the word", TestData.Now.AddMinutes(-5)));
        store.SetPinned(pinOld.Id, true, TestData.Now);
        store.SetPinned(pinPasted.Id, true, TestData.Now);
        store.Touch(pinPasted.Id, TestData.Now); // pasted just now: the most recently used item of all

        static int Armed(IReadOnlyList<ClipEntry> page, bool pinnedFirst) =>
            Presentation.PanelNavigation.ArmedRow(page, static entry => entry.IsPinned, pinnedFirst);

        var cancellation = TestContext.Current.CancellationToken;
        var page = store.Query(new ClipQuery(), cancellation);
        Assert.Equal([pinPasted.Id, pinOld.Id], page.Take(2).Select(e => e.Id));
        Assert.Equal(newest.Id, page[Armed(page, pinnedFirst: true)].Id);

        var search = store.Query(new ClipQuery { SearchText = "note" }, cancellation);
        Assert.Equal(4, search.Count);
        Assert.Equal(newest.Id, search[Armed(search, pinnedFirst: true)].Id);

        var recency = store.Query(new ClipQuery { PinnedFirst = false }, cancellation);
        Assert.Equal(0, Armed(recency, pinnedFirst: false));
        Assert.Equal(pinPasted.Id, recency[0].Id);

        // Right after the setting was switched on, the list still has the old order, so its pins do not count.
        Assert.Equal(0, Armed(recency, pinnedFirst: true));

        var pins = store.Query(new ClipQuery { Filter = ClipFilter.Pinned }, cancellation);
        Assert.Equal(0, Armed(pins, pinnedFirst: true));
    }

    [Fact]
    public void Query_SearchIsSubstringAndCaseInsensitive()
    {
        Add(TestData.Text("The Windows Clipboard forgets", TestData.Now.AddMinutes(-3)));
        Add(TestData.Text("שלום עולם מהלוח", TestData.Now.AddMinutes(-2)));
        Add(TestData.Text("unrelated", TestData.Now.AddMinutes(-1)));

        Assert.Equal("The Windows Clipboard forgets", store.Query(new ClipQuery { SearchText = "BOARD" }).Single().Preview);
        Assert.Equal("שלום עולם מהלוח", store.Query(new ClipQuery { SearchText = "עולם" }).Single().Preview);
        Assert.Single(store.Query(new ClipQuery { SearchText = "windows forg" }));
        Assert.Empty(store.Query(new ClipQuery { SearchText = "windows nothing" }));
    }

    [Fact]
    public void Query_ShortTermsAndWildcardsAreLiteral()
    {
        Add(TestData.Text("50% off", TestData.Now.AddMinutes(-2)));
        Add(TestData.Text("500 items", TestData.Now.AddMinutes(-1)));

        Assert.Equal("50% off", store.Query(new ClipQuery { SearchText = "0%" }).Single().Preview);
        Assert.Equal(2, store.Query(new ClipQuery { SearchText = "50" }).Count);
    }

    [Fact]
    public void Query_FtsOperatorsAreLiteral()
    {
        Add(TestData.Text("say \"NEAR\" AND mean it"));
        Assert.Single(store.Query(new ClipQuery { SearchText = "\"NEAR\"" }));
        Assert.Empty(store.Query(new ClipQuery { SearchText = "OR* -x:y" }));
    }

    [Fact]
    public void Query_FiltersByKind()
    {
        Add(TestData.Text("text"));
        Add(TestData.Text("https://example.com"));
        Add(TestData.Text("#ffffff"));
        Add(TestData.Files(@"C:\a.txt"));
        Add(TestData.Image(3));

        Assert.Equal(2, store.Query(new ClipQuery { Filter = ClipFilter.Text }).Count);
        Assert.Single(store.Query(new ClipQuery { Filter = ClipFilter.Links }));
        Assert.Single(store.Query(new ClipQuery { Filter = ClipFilter.Files }));
        Assert.Single(store.Query(new ClipQuery { Filter = ClipFilter.Images }));
        Assert.Empty(store.Query(new ClipQuery { Filter = ClipFilter.Pinned }));
    }

    [Fact]
    public void Query_FindsFilesByPath()
    {
        Add(TestData.Files(@"C:\Reports\quarterly.xlsx"));
        Assert.Single(store.Query(new ClipQuery { SearchText = "quarterly" }));
    }

    [Fact]
    public void Query_Pages()
    {
        for (int i = 0; i < 10; i++)
        {
            Add(TestData.Text($"item {i}", TestData.Now.AddMinutes(i)));
        }

        var first = store.Query(new ClipQuery { Limit = 4 });
        var second = store.Query(new ClipQuery { Limit = 4, Offset = 4 });
        Assert.Equal(["item 9", "item 8", "item 7", "item 6"], first.Select(e => e.Preview));
        Assert.Equal("item 5", second[0].Preview);
    }

    [Fact]
    public void Prune_ByAge()
    {
        Add(TestData.Text("ancient", TestData.Now.AddDays(-40)));
        Add(TestData.Text("ancient pin", TestData.Now.AddDays(-40), pin: true));
        Add(TestData.Text("fresh", TestData.Now.AddDays(-1)));

        Assert.Equal(1, store.Prune(new RetentionPolicy(TimeSpan.FromDays(30), 0), TestData.Now).Removed);
        Assert.Equal(["ancient pin", "fresh"], store.Query(new ClipQuery()).Select(e => e.Preview));
    }

    [Fact]
    public void Prune_BySize()
    {
        Add(new ClipCapture { Formats = TestData.Image(1, 1000).Formats, CapturedAtUtc = TestData.Now.AddMinutes(-5), Source = TestData.Notepad });
        Add(new ClipCapture { Formats = TestData.Image(2, 1000).Formats, CapturedAtUtc = TestData.Now, Source = TestData.Notepad });

        Assert.Equal(1, store.Prune(new RetentionPolicy(null, 1500), TestData.Now).Removed);
        var survivor = store.Query(new ClipQuery()).Single();
        Assert.Equal(ContentHasher.ForImage(Enumerable.Repeat((byte)2, 1000).ToArray()), survivor.ContentHash);
    }

    [Fact]
    public void Touch_BumpsRecency()
    {
        var a = Add(TestData.Text("a", TestData.Now.AddMinutes(-5)))!.Entry;
        Add(TestData.Text("b", TestData.Now));
        store.Touch(a.Id, TestData.Now.AddMinutes(1));
        var top = store.Query(new ClipQuery()).First();
        Assert.Equal(a.Id, top.Id);
        Assert.Equal(2, top.UseCount);
    }

    [Fact]
    public void Upsert_StoresImageAnalysis()
    {
        var capture = TestData.Image(9);
        var result = store.Upsert(capture, ContentClassifier.Classify(capture)!, new ImageAnalysis(1920, 1080, [1, 2, 3]), bumpIfExists: true)!;
        Assert.True(result.Entry.HasThumbnail);
        Assert.Equal("Image · 1920 × 1080", result.Entry.Preview);
        Assert.Equal([1, 2, 3], store.GetThumbnail(result.Entry.Id));
    }

    [Fact]
    public void Stats_Aggregate()
    {
        Add(TestData.Text("ab", pin: true));
        Add(TestData.Text("cd"));
        var stats = store.GetStats();
        Assert.Equal(2, stats.Count);
        Assert.Equal(1, stats.PinnedCount);
        Assert.Equal(12, stats.TotalBytes); // 2 × ("xx" + NUL) × 2 bytes
    }

    [Fact]
    public void AnEarlyDatabase_KeepsItsEntriesAndGetsEveryLaterColumnAndTable()
    {
        long id = Add(TestData.Text("BC-TEST from an early version"))!.Entry.Id;
        string[] indexes = ["run", "title", "picture_unread", "picture_text"];
        string[] columns =
        [
            "retain_from_utc", "path_count", "run_last_utc", "source_title", "edited_utc", "title", "picture_text",
            "file_path", "file_size", "file_created_utc", "file_modified_utc", "file_format",
        ];
        string[] tables = ["pending_deletes", "clip_groups", "groups", "forgotten", "tracked_documents", "prompts_fts", "prompts", "prompt_files", "prompt_tombstones"];
        temp.Execute(string.Concat([
            "DROP TRIGGER pending_deletes_used;",
            .. indexes.Select(index => $"DROP INDEX ix_clips_{index};"),
            .. columns.Select(column => $"ALTER TABLE clips DROP COLUMN {column};"),
            .. tables.Select(table => $"DROP TABLE {table};"),
        ]));

        temp.OpenStore();
        Assert.Equal("BC-TEST from an early version", store.Query(new ClipQuery { SearchText = "early" }).Single().Preview);
        Assert.Equal("Named", store.SetTitle(id, "Named")!.Title);
        Assert.True(store.AddToGroup(id, store.CreateGroup("Work", GroupIconCatalog.Default.Glyph, TestData.Now).Id, TestData.Now));
        Assert.Equal(PromptStats.Empty, store.GetPromptStats(null));
        store.DeleteLater([id], batch: 1);
        Assert.Empty(store.Query(new ClipQuery()));
        store.SetTitle(id, "Named again");
        Assert.Single(store.Query(new ClipQuery()));
        Assert.NotNull(store.Forget(id, TestData.Now));
        Assert.Single(store.GetForgotten());
    }

    [Fact]
    public void Initialize_RefusesNewerSchema()
    {
        temp.Execute("PRAGMA user_version = 99;");
        Assert.Throws<InvalidOperationException>(() => temp.OpenStore());
    }

    [Fact]
    public void GetSearchTexts_NewestFirstPerFilter()
    {
        Add(TestData.Text("older", TestData.Now.AddMinutes(-2)));
        Add(TestData.Files(@"C:\f.txt"));
        Add(TestData.Image(9));
        Add(TestData.Text("newer", TestData.Now.AddMinutes(-1)));

        Assert.Equal(["C:\\f.txt", "newer", "older"], store.GetSearchTexts(new ClipQuery()).Select(t => t.Text));
        Assert.Equal(["older"], store.GetSearchTexts(new ClipQuery { Filter = ClipFilter.Text, Offset = 1 }).Select(t => t.Text));
        Assert.Single(store.GetSearchTexts(new ClipQuery { Limit = 1 }));
    }

    [Fact]
    public void Query_UsedSince()
    {
        Add(TestData.Text("two hours ago", TestData.Now.AddHours(-2)));
        Add(TestData.Text("just now", TestData.Now));
        Assert.Equal("just now", store.Query(new ClipQuery { UsedSince = TestData.Now.AddHours(-1) }).Single().Preview);
        Assert.Equal(2, store.Query(new ClipQuery { UsedSince = TestData.Now.AddHours(-2) }).Count);
    }

    [Fact]
    public void Query_ShareXFilter_MatchesOriginOrSourceApp()
    {
        Add(TestData.ShareXShot(1, TestData.Now.AddMinutes(-4)));
        Add(TestData.Text("copied from ShareX", TestData.Now.AddMinutes(-3), source: TestData.ShareX));
        Add(TestData.Text("elevated ShareX", TestData.Now.AddMinutes(-2), source: new SourceAppInfo("ShareX", null, "ShareX")));
        Add(TestData.Text("upper case path", TestData.Now.AddMinutes(-1), source: new SourceAppInfo("sharex", @"D:\Tools\SHAREX.EXE", "Portable")));
        Add(TestData.Text("look-alike", TestData.Now, source: new SourceAppInfo("NotShareX", @"C:\Tools\NotShareX.exe", "NotShareX")));
        Add(TestData.Text("notepad", TestData.Now));

        var shareX = store.Query(new ClipQuery { Filter = ClipFilter.ShareX, PinnedFirst = false });
        Assert.Equal(["upper case path", "elevated ShareX", "copied from ShareX", ContentClassifier.DescribeImage(null, null)], shareX.Select(e => e.Preview));
        Assert.Equal(ClipOrigin.ShareX, shareX[^1].Origin);
        Assert.Equal(6, store.Query(new ClipQuery()).Count);
    }

    [Fact]
    public void Upsert_ShareXShot_BumpsButRespectsTombstonesAndClears()
    {
        var copied = Add(TestData.Image(7))!.Entry;
        var shot = TestData.ShareXShot(7, TestData.Now.AddSeconds(1));
        var merged = store.Upsert(shot, ContentClassifier.Classify(shot)!, null, bumpIfExists: true)!;
        Assert.Equal(copied.Id, merged.Entry.Id);
        Assert.Equal(2, merged.Entry.UseCount);
        Assert.Equal(TestData.Now.AddSeconds(1), merged.Entry.LastUsedUtc);

        Assert.True(store.Delete(copied.Id, TestData.Now.AddMinutes(1)));
        var again = TestData.ShareXShot(7, TestData.Now.AddMinutes(2));
        Assert.Null(store.Upsert(again, ContentClassifier.Classify(again)!, null, bumpIfExists: true));

        store.Clear(everything: false, TestData.Now.AddMinutes(10));
        var beforeClear = TestData.ShareXShot(8, TestData.Now.AddMinutes(9));
        Assert.Null(store.Upsert(beforeClear, ContentClassifier.Classify(beforeClear)!, null, bumpIfExists: true));
        var afterClear = TestData.ShareXShot(8, TestData.Now.AddMinutes(11));
        Assert.NotNull(store.Upsert(afterClear, ContentClassifier.Classify(afterClear)!, null, bumpIfExists: true));
    }

    [Fact]
    public void StateValues_RoundTripPersistAndAreNamespaced()
    {
        Assert.Null(store.GetStateValue("sharex.last_seen_utc"));
        store.SetStateValue("sharex.last_seen_utc", "2026-09-25T12:00:00.0000000Z");
        Assert.Equal("2026-09-25T12:00:00.0000000Z", store.GetStateValue("sharex.last_seen_utc"));
        store.SetStateValue("sharex.last_seen_utc", string.Empty);
        Assert.Equal(string.Empty, store.GetStateValue("sharex.last_seen_utc"));

        store.SetStateValue("sharex.last_seen_utc", "kept");
        var reopened = temp.OpenStore();
        Assert.Equal("kept", reopened.GetStateValue("sharex.last_seen_utc"));

        store.SetStateValue("last_clear_utc", long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var import = TestData.Text("still importable", TestData.Now, ClipOrigin.WindowsHistory);
        Assert.NotNull(store.Upsert(import, ContentClassifier.Classify(import)!, null, bumpIfExists: false));
    }

    private UpsertResult? Add(ClipCapture capture) =>
        store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: capture.Origin == ClipOrigin.Captured);
}
