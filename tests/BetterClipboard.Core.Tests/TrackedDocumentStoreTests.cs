using BetterClipboard.Core.Content;
using BetterClipboard.Core.Documents;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.NotepadPlusPlus;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Tests;

public sealed class TrackedDocumentStoreTests : IAsyncLifetime
{
    private const string Exe = @"C:\Program Files\Notepad++\notepad++.exe";

    private const string Key = @"C:\Users\BC-TEST\AppData\Roaming\Notepad++\backup\new 3@2026-11-08_101530";

    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly List<ClipChangedEventArgs> events = [];
    private CaptureRules rules = new() { Retention = RetentionPolicy.Unlimited };
    private ClipStore store = null!;
    private ClipHistoryService? service;

    public ValueTask InitializeAsync()
    {
        store = temp.OpenStore();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (service is not null)
        {
            await service.DisposeAsync();
        }

        temp.Dispose();
    }

    [Fact]
    public void Record_FirstVersion_ThenUnchanged()
    {
        var first = Record("BC-TEST groceries: milk, eggs", TestData.Now);
        Assert.Equal(TrackedDocumentOutcomeKind.Created, first.Kind);
        Assert.True(first.IsNewEntry);
        var entry = first.Entry!;
        Assert.Equal("new 3", entry.SourceTitle);
        Assert.Equal(NotepadPlusPlusSources.DisplayName, entry.SourceAppName);
        Assert.Equal(ClipOrigin.NotepadPlusPlusTab, entry.Origin);
        Assert.Null(entry.EditedUtc);

        var again = Record("BC-TEST groceries: milk, eggs", TestData.Now.AddMinutes(1));
        Assert.Equal(TrackedDocumentOutcomeKind.Unchanged, again.Kind);
        Assert.Null(again.Entry);
        Assert.Single(store.Query(new ClipQuery(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Record_UpdateInPlace_KeepsPlacePinAndGroup()
    {
        long id = Record("BC-TEST alpha beta gamma", TestData.Now).Entry!.Id;
        var other = store.Upsert(TestData.Text("BC-TEST a later copy", TestData.Now.AddMinutes(5)), Classify(TestData.Text("BC-TEST a later copy")), null, bumpIfExists: true)!.Entry;
        Assert.True(store.SetPinned(id, true, TestData.Now.AddMinutes(6)));
        var group = store.CreateGroup("Work", "\uE8EC", TestData.Now);
        Assert.True(store.AddToGroup(id, group.Id, TestData.Now));

        var updated = Record("BC-TEST alpha beta gamma delta", TestData.Now.AddMinutes(10));
        Assert.Equal(TrackedDocumentOutcomeKind.Updated, updated.Kind);
        var entry = updated.Entry!;
        Assert.Equal(id, entry.Id);
        Assert.Equal(TestData.Now, entry.LastUsedUtc);
        Assert.Equal(TestData.Now.AddMinutes(10), entry.EditedUtc);
        Assert.True(entry.IsPinned);
        Assert.Contains(group.Id, entry.GroupIds);
        Assert.Equal(ContentHasher.ForText("BC-TEST alpha beta gamma delta"), entry.ContentHash);
        Assert.Equal("BC-TEST alpha beta gamma delta", UnicodeTextCodec.Decode(store.GetFormats(id).Single().Data));
        Assert.Single(store.Query(new ClipQuery { SearchText = "delta" }, TestContext.Current.CancellationToken));

        // Pinned entries lead; the later copy keeps its place after the pin.
        Assert.Equal([id, other.Id], store.Query(new ClipQuery(), TestContext.Current.CancellationToken).Select(e => e.Id));
    }

    [Fact]
    public void Record_NewCopy_KeepsTheOldVersion()
    {
        string old = "BC-TEST " + new string('a', 92);
        long id = Record(old, TestData.Now).Entry!.Id;
        var split = Record("BC-TEST " + new string('a', 50), TestData.Now.AddMinutes(1));
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, split.Kind);
        Assert.Equal(id, split.PreviousEntryId);
        Assert.NotEqual(id, split.Entry!.Id);
        Assert.Equal(old, UnicodeTextCodec.Decode(store.GetFormats(id).Single().Data));
        Assert.Equal(2, store.Query(new ClipQuery(), TestContext.Current.CancellationToken).Count);

        // The document follows its new copy: a small change updates that one.
        var after = Record("BC-TEST " + new string('a', 51), TestData.Now.AddMinutes(2));
        Assert.Equal(TrackedDocumentOutcomeKind.Updated, after.Kind);
        Assert.Equal(split.Entry.Id, after.Entry!.Id);
    }

    [Fact]
    public void Record_DeletedEntry_SameTextStaysGone_ChangeComesBack()
    {
        long id = Record("BC-TEST secret plan", TestData.Now).Entry!.Id;
        Assert.True(store.Delete(id, TestData.Now.AddMinutes(1)));
        Assert.Equal(TrackedDocumentOutcomeKind.Unchanged, Record("BC-TEST secret plan", TestData.Now.AddMinutes(2)).Kind);
        Assert.Empty(store.Query(new ClipQuery(), TestContext.Current.CancellationToken));

        var changed = Record("BC-TEST secret plan B", TestData.Now.AddMinutes(3));
        Assert.Equal(TrackedDocumentOutcomeKind.Created, changed.Kind);
        Assert.Single(store.Query(new ClipQuery(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Record_Import_RespectsTombstonesAndTheLastClear()
    {
        var copy = TestData.Text("BC-TEST deleted before", TestData.Now);
        long id = store.Upsert(copy, Classify(copy), null, bumpIfExists: true)!.Entry.Id;
        Assert.True(store.Delete(id, TestData.Now.AddMinutes(1)));
        var suppressed = store.RecordDocument(Document("BC-TEST deleted before", TestData.Now.AddMinutes(2)), Classify("BC-TEST deleted before"), isImport: true);
        Assert.Equal(TrackedDocumentOutcomeKind.Suppressed, suppressed.Kind);
        Assert.Equal(TrackedDocumentOutcomeKind.Unchanged, Record("BC-TEST deleted before", TestData.Now.AddMinutes(3)).Kind);

        store.Clear(everything: true, TestData.Now.AddHours(1));
        var old = store.RecordDocument(Document("BC-TEST written before the clear", TestData.Now.AddMinutes(30), key: Key + "x"), Classify("BC-TEST written before the clear"), isImport: true);
        Assert.Equal(TrackedDocumentOutcomeKind.Suppressed, old.Kind);
        Assert.Empty(store.Query(new ClipQuery(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Record_Duplicate_ImportKeepsItsPlace_LiveBumps()
    {
        var copy = TestData.Text("BC-TEST shared", TestData.Now);
        long id = store.Upsert(copy, Classify(copy), null, bumpIfExists: true)!.Entry.Id;
        var imported = store.RecordDocument(Document("BC-TEST shared", TestData.Now.AddMinutes(5)), Classify("BC-TEST shared"), isImport: true);
        Assert.Equal(id, imported.Entry!.Id);
        Assert.False(imported.IsNewEntry);
        Assert.Equal(TestData.Now, imported.Entry.LastUsedUtc);

        var live = store.RecordDocument(Document("BC-TEST shared", TestData.Now.AddMinutes(9), key: Key + "2"), Classify("BC-TEST shared"), isImport: false);
        Assert.Equal(id, live.Entry!.Id);
        Assert.Equal(TestData.Now.AddMinutes(9), live.Entry.LastUsedUtc);
    }

    [Fact]
    public void Record_UpdateOntoAnExistingText_FollowsThatEntry()
    {
        long tab = Record("BC-TEST note one", TestData.Now).Entry!.Id;
        var copy = TestData.Text("BC-TEST note one!", TestData.Now.AddMinutes(1));
        long other = store.Upsert(copy, Classify(copy), null, bumpIfExists: true)!.Entry.Id;
        var moved = Record("BC-TEST note one!", TestData.Now.AddMinutes(2));
        Assert.Equal(TrackedDocumentOutcomeKind.Updated, moved.Kind);
        Assert.Equal(other, moved.Entry!.Id);
        Assert.Equal("BC-TEST note one", UnicodeTextCodec.Decode(store.GetFormats(tab).Single().Data));
        Assert.Equal(other, MappedEntry(Key));
    }

    [Fact]
    public void Record_TabTextCopied_TheCopyKeepsItsText_TheTabStartsANewCopy()
    {
        const string draft = "BC-TEST draft of the plan";
        long tab = Record(draft, TestData.Now).Entry!.Id;
        var copy = TestData.Text(draft, TestData.Now.AddMinutes(1), source: NotepadPlusPlusSources.Source(Exe));
        var merged = store.Upsert(copy, Classify(copy), null, bumpIfExists: true)!;
        Assert.False(merged.IsNew);
        Assert.Equal(tab, merged.Entry.Id);

        var grown = Record(draft + ", step two", TestData.Now.AddMinutes(2));
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, grown.Kind);
        Assert.True(grown.IsNewEntry);
        Assert.Equal(tab, grown.PreviousEntryId);
        long copyOfTab = grown.Entry!.Id;
        Assert.NotEqual(tab, copyOfTab);
        Assert.Equal(draft, TextOf(tab));
        Assert.Equal(TestData.Now.AddMinutes(1), store.GetEntry(tab)!.LastUsedUtc);
        Assert.Equal(copyOfTab, MappedEntry(Key));

        // The tab holds its new copy alone: its next change updates that one in place, and the user's copy stays as it was.
        var next = Record(draft + ", step two, step three", TestData.Now.AddMinutes(3));
        Assert.Equal(TrackedDocumentOutcomeKind.Updated, next.Kind);
        Assert.Equal(copyOfTab, next.Entry!.Id);
        Assert.Equal(draft, TextOf(tab));
        Assert.Equal(2, store.Query(new ClipQuery(), TestContext.Current.CancellationToken).Count);
    }

    [Fact]
    public void Record_TwoTabsWithOneText_NeitherRewritesTheOther()
    {
        const string same = "BC-TEST the same note in two tabs";
        const string secondText = same + ", edited in the second tab";
        const string second = Key + "-second";
        long shared = Record(same, TestData.Now).Entry!.Id;
        var met = store.RecordDocument(Document(same, TestData.Now.AddMinutes(1), key: second, title: "new 4"), Classify(same), isImport: false);
        Assert.Equal(shared, met.Entry!.Id);
        Assert.False(met.IsNewEntry);

        // The tab that made the entry changes: the entry keeps the second tab's text, which stays recorded for it.
        var first = Record(same + ", edited in the first tab", TestData.Now.AddMinutes(2));
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, first.Kind);
        Assert.NotEqual(shared, first.Entry!.Id);
        Assert.Equal(same, TextOf(shared));
        var unchanged = store.RecordDocument(Document(same, TestData.Now.AddMinutes(3), key: second, title: "new 4"), Classify(same), isImport: false);
        Assert.Equal(TrackedDocumentOutcomeKind.Unchanged, unchanged.Kind);
        Assert.Equal(shared, MappedEntry(second));

        // The tab that met the entry changes as well: a copy of its own too, and the entry keeps the text both tabs had.
        var then = store.RecordDocument(Document(secondText, TestData.Now.AddMinutes(4), key: second, title: "new 4"), Classify(secondText), isImport: false);
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, then.Kind);
        Assert.Equal(shared, then.PreviousEntryId);
        Assert.NotEqual(shared, then.Entry!.Id);
        Assert.NotEqual(first.Entry.Id, then.Entry.Id);
        Assert.Equal(same, TextOf(shared));
        Assert.Equal(3, store.Query(new ClipQuery(), TestContext.Current.CancellationToken).Count);
    }

    [Fact]
    public void Record_AnotherTabFollowsItsTextOntoTheEntry_TheEntryStaysAsItIs()
    {
        const string text = "BC-TEST alpha note";
        const string theirText = text + ", the other tab's part";
        const string other = Key + "-other";
        long mine = Record(text, TestData.Now).Entry!.Id;
        long theirs = store.RecordDocument(Document(text + "s", TestData.Now.AddMinutes(1), key: other, title: "new 4"), Classify(text + "s"), isImport: false).Entry!.Id;
        Assert.NotEqual(mine, theirs);

        var followed = store.RecordDocument(Document(text, TestData.Now.AddMinutes(2), key: other, title: "new 4"), Classify(text), isImport: false);
        Assert.Equal(TrackedDocumentOutcomeKind.Updated, followed.Kind);
        Assert.Equal(mine, followed.Entry!.Id);
        var onward = store.RecordDocument(Document(theirText, TestData.Now.AddMinutes(3), key: other, title: "new 4"), Classify(theirText), isImport: false);
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, onward.Kind);
        Assert.NotEqual(mine, MappedEntry(other));

        var next = Record(text + ", this tab's part", TestData.Now.AddMinutes(4));
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, next.Kind);
        Assert.Equal(mine, next.PreviousEntryId);
        Assert.Equal(text, TextOf(mine));
        Assert.Equal(text + "s", TextOf(theirs));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Record_FirstVersionMeetsTheUsersCopy_TheNextVersionLeavesIt(bool isImport)
    {
        const string text = "BC-TEST copied before the tab was read";
        var copy = TestData.Text(text, TestData.Now);
        long mine = store.Upsert(copy, Classify(copy), null, bumpIfExists: true)!.Entry.Id;
        var first = store.RecordDocument(Document(text, TestData.Now.AddMinutes(1)), Classify(text), isImport);
        Assert.Equal(TrackedDocumentOutcomeKind.Created, first.Kind);
        Assert.Equal(mine, first.Entry!.Id);
        Assert.False(first.IsNewEntry);

        var next = Record(text + " and typed on", TestData.Now.AddMinutes(2));
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, next.Kind);
        Assert.Equal(mine, next.PreviousEntryId);
        Assert.NotEqual(mine, next.Entry!.Id);
        Assert.Equal(text, TextOf(mine));
        Assert.Equal(ClipOrigin.Captured, store.GetEntry(mine)!.Origin);
    }

    [Fact]
    public void Record_UpdateOntoAnExistingText_TheNextVersionLeavesThatEntry()
    {
        long tab = Record("BC-TEST note one", TestData.Now).Entry!.Id;
        var copy = TestData.Text("BC-TEST note one!", TestData.Now.AddMinutes(1));
        long other = store.Upsert(copy, Classify(copy), null, bumpIfExists: true)!.Entry.Id;
        Assert.Equal(other, Record("BC-TEST note one!", TestData.Now.AddMinutes(2)).Entry!.Id);

        var next = Record("BC-TEST note one!!", TestData.Now.AddMinutes(3));
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, next.Kind);
        Assert.Equal(other, next.PreviousEntryId);
        Assert.NotEqual(other, next.Entry!.Id);
        Assert.NotEqual(tab, next.Entry.Id);
        Assert.Equal("BC-TEST note one!", TextOf(other));
        Assert.Equal("BC-TEST note one", TextOf(tab));
        Assert.Equal(next.Entry.Id, MappedEntry(Key));
    }

    [Fact]
    public void Record_WindowsHistoryImportMeetsTheEntry_TheNextVersionLeavesIt()
    {
        const string text = "BC-TEST kept by Windows too";
        long tab = Record(text, TestData.Now).Entry!.Id;
        var imported = TestData.Text(text, TestData.Now.AddMinutes(1), ClipOrigin.WindowsHistory);
        var merged = store.Upsert(imported, Classify(imported), null, bumpIfExists: false)!;
        Assert.Equal(tab, merged.Entry.Id);
        Assert.False(merged.Changed);

        var next = Record(text + ", and more", TestData.Now.AddMinutes(2));
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, next.Kind);
        Assert.Equal(tab, next.PreviousEntryId);
        Assert.Equal(text, TextOf(tab));
        Assert.Equal(TestData.Now, store.GetEntry(tab)!.LastUsedUtc);
    }

    [Fact]
    public void Record_SoleHolder_PinGroupTitleAndPaste_StillUpdateInPlace()
    {
        long id = Record("BC-TEST the tab's own note", TestData.Now).Entry!.Id;
        Assert.True(store.SetPinned(id, true, TestData.Now.AddMinutes(1)));
        var group = store.CreateGroup("Work", "\uE8EC", TestData.Now);
        Assert.True(store.AddToGroup(id, group.Id, TestData.Now.AddMinutes(2)));
        Assert.NotNull(store.SetTitle(id, "BC-TEST title"));
        Assert.True(store.Touch(id, TestData.Now.AddMinutes(3)));

        var updated = Record("BC-TEST the tab's own note, longer", TestData.Now.AddMinutes(4));
        Assert.Equal(TrackedDocumentOutcomeKind.Updated, updated.Kind);
        var entry = updated.Entry!;
        Assert.Equal(id, entry.Id);
        Assert.True(entry.IsPinned);
        Assert.Contains(group.Id, entry.GroupIds);
        Assert.Equal("BC-TEST title", entry.Title);
        Assert.Equal(TestData.Now.AddMinutes(3), entry.LastUsedUtc);
        Assert.Equal("BC-TEST the tab's own note, longer", TextOf(id));

        // An update in place keeps the tab the entry's only holder: typing on goes on updating the same entry.
        var again = Record("BC-TEST the tab's own note, longer still", TestData.Now.AddMinutes(5));
        Assert.Equal(TrackedDocumentOutcomeKind.Updated, again.Kind);
        Assert.Equal(id, again.Entry!.Id);
        Assert.Single(store.Query(new ClipQuery(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Record_AnOlderBuildsMappingToTheEntry_TheEntryStaysAsItIs()
    {
        const string text = "BC-TEST met by an older build";
        long tab = Record(text, TestData.Now).Entry!.Id;
        temp.Execute(
            """
            INSERT INTO tracked_documents (scope, doc_key, clip_id, content_hash, lost_chars, peak_length, title, seen_utc)
            SELECT scope, doc_key || '-older', clip_id, content_hash, lost_chars, peak_length, 'new 4', seen_utc FROM tracked_documents;
            """);

        var next = Record(text + ", grown", TestData.Now.AddMinutes(1));
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, next.Kind);
        Assert.Equal(tab, next.PreviousEntryId);
        Assert.Equal(text, TextOf(tab));
        Assert.Equal(tab, MappedEntry(Key + "-older"));
    }

    [Fact]
    public void Rename_TitleAndKey()
    {
        long id = Record("BC-TEST rename me", TestData.Now).Entry!.Id;
        var renamed = store.RecordDocument(Document("BC-TEST rename me", TestData.Now, title: "Plans"), Classify("BC-TEST rename me"), isImport: false);
        Assert.Equal(TrackedDocumentOutcomeKind.Unchanged, renamed.Kind);
        Assert.Equal("Plans", renamed.Entry!.SourceTitle);

        Assert.True(store.RenameDocument(NotepadPlusPlusSources.DocumentScope, Key, Key + "-moved", "Ideas"));
        Assert.Equal("Ideas", store.GetEntry(id)!.SourceTitle);
        Assert.False(store.RenameDocument(NotepadPlusPlusSources.DocumentScope, Key, Key + "-other", null));
        Assert.Equal(id, MappedEntry(Key + "-moved"));
        Assert.Null(MappedEntry(Key));

        Assert.Equal(1, store.RemoveDocuments(NotepadPlusPlusSources.DocumentScope, [Key + "-moved"]));
        Assert.Null(MappedEntry(Key + "-moved"));
        Assert.NotNull(store.GetEntry(id));
    }

    [Fact]
    public void Filter_ListsTabsFilesAndNotepadPlusPlusCopies()
    {
        long tab = Record("BC-TEST tab text", TestData.Now).Entry!.Id;
        var file = NotepadPlusPlusSources.FileCapture(@"C:\BC-TEST\notes.md", TestData.Now.AddMinutes(1), Exe);
        long opened = store.Upsert(file, Classify(file), null, bumpIfExists: true)!.Entry.Id;
        var copied = TestData.Text("BC-TEST copied in Notepad++", TestData.Now.AddMinutes(2), source: NotepadPlusPlusSources.Source(Exe));
        long copy = store.Upsert(copied, Classify(copied), null, bumpIfExists: true)!.Entry.Id;
        var elsewhere = TestData.Text("BC-TEST copied in Notepad", TestData.Now.AddMinutes(3), source: TestData.Notepad);
        store.Upsert(elsewhere, Classify(elsewhere), null, bumpIfExists: true);

        var listed = store.Query(new ClipQuery { Filter = ClipFilter.NotepadPlusPlus }, TestContext.Current.CancellationToken).Select(e => e.Id).ToArray();
        Assert.Equal([copy, opened, tab], listed);
        Assert.True(store.GetEntry(opened)!.IsPathText);
        Assert.Contains(store.Query(new ClipQuery { Filter = ClipFilter.Files }, TestContext.Current.CancellationToken), e => e.Id == opened);
    }

    [Fact]
    public void FileOpened_Reopen_MovesTheOneEntry()
    {
        var first = NotepadPlusPlusSources.FileCapture(@"C:\BC-TEST\a.txt", TestData.Now, Exe);
        long id = store.Upsert(first, Classify(first), null, bumpIfExists: true)!.Entry.Id;
        var later = TestData.Text("BC-TEST something else", TestData.Now.AddMinutes(1));
        store.Upsert(later, Classify(later), null, bumpIfExists: true);
        var again = NotepadPlusPlusSources.FileCapture(@"C:\BC-TEST\a.txt", TestData.Now.AddMinutes(2), Exe);
        var bumped = store.Upsert(again, Classify(again), null, bumpIfExists: true)!;
        Assert.False(bumped.IsNew);
        Assert.Equal(id, bumped.Entry.Id);
        Assert.Equal(TestData.Now.AddMinutes(2), bumped.Entry.LastUsedUtc);
        Assert.Equal(id, store.Query(new ClipQuery(), TestContext.Current.CancellationToken).First().Id);

        Assert.True(store.Delete(id, TestData.Now.AddMinutes(3)));
        var reopened = NotepadPlusPlusSources.FileCapture(@"C:\BC-TEST\a.txt", TestData.Now.AddMinutes(4), Exe);
        Assert.NotNull(store.Upsert(reopened, Classify(reopened), null, bumpIfExists: true));
    }

    [Fact]
    public void Schema_MappingFromBeforeTheHolderRule_StartsOneNewCopy()
    {
        long before = Record("BC-TEST a tab from before", TestData.Now).Entry!.Id;
        temp.Execute("ALTER TABLE tracked_documents DROP COLUMN owns_clip;");
        SqliteConnection.ClearAllPools();
        var reopened = temp.OpenStore();
        store = reopened;

        var next = Record("BC-TEST a tab from before, changed", TestData.Now.AddMinutes(1));
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, next.Kind);
        Assert.Equal(before, next.PreviousEntryId);
        Assert.Equal("BC-TEST a tab from before", TextOf(before));
        long copy = next.Entry!.Id;
        var after = Record("BC-TEST a tab from before, changed again", TestData.Now.AddMinutes(2));
        Assert.Equal(TrackedDocumentOutcomeKind.Updated, after.Kind);
        Assert.Equal(copy, after.Entry!.Id);

        // An older build rewrites every mapping the way it knows (INSERT OR REPLACE without the column): not alone again.
        temp.Execute(
            """
            INSERT OR REPLACE INTO tracked_documents (scope, doc_key, clip_id, content_hash, lost_chars, peak_length, title, seen_utc)
            SELECT scope, doc_key, clip_id, content_hash, lost_chars, peak_length, title, seen_utc FROM tracked_documents;
            """);
        var downgraded = Record("BC-TEST a tab from before, changed again and again", TestData.Now.AddMinutes(3));
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, downgraded.Kind);
        Assert.Equal(copy, downgraded.PreviousEntryId);
        Assert.Equal("BC-TEST a tab from before, changed again", TextOf(copy));
    }

    [Fact]
    public async Task Service_AppliesTheCaptureRules()
    {
        var history = Start();
        rules = rules with { IsPaused = true };
        Assert.Equal(TrackedDocumentOutcomeKind.Skipped, ((await history.RecordDocumentsAsync([Document("BC-TEST while paused", TestData.Now)], isImport: false))[0]).Kind);
        var imported = await history.RecordDocumentsAsync([Document("BC-TEST while paused", TestData.Now)], isImport: true);
        Assert.Equal(TrackedDocumentOutcomeKind.Created, imported.Single().Kind);

        rules = new CaptureRules { Retention = RetentionPolicy.Unlimited, IgnoredProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "notepad++" } };
        Assert.Equal(TrackedDocumentOutcomeKind.Skipped, ((await history.RecordDocumentsAsync([Document("BC-TEST ignored", TestData.Now, key: Key + "i")], isImport: false))[0]).Kind);

        rules = new CaptureRules { Retention = RetentionPolicy.Unlimited, MaxItemBytes = 10 };
        Assert.Equal(TrackedDocumentOutcomeKind.Skipped, ((await history.RecordDocumentsAsync([Document("BC-TEST too large", TestData.Now, key: Key + "s")], isImport: false))[0]).Kind);

        rules = new CaptureRules { Retention = RetentionPolicy.Unlimited };
        var copy = TestData.Text("BC-TEST forgotten text", TestData.Now);
        var stored = await history.AddAsync(copy);
        await history.ForgetAsync(stored!.Id);
        Assert.Equal(TrackedDocumentOutcomeKind.Skipped, ((await history.RecordDocumentsAsync([Document("BC-TEST forgotten text", TestData.Now, key: Key + "f")], isImport: false))[0]).Kind);

        // A tab emptied down to white space keeps its last real version.
        var tab = (await history.RecordDocumentsAsync([Document("BC-TEST a real note", TestData.Now, key: Key + "w")], isImport: false))[0];
        Assert.Equal(TrackedDocumentOutcomeKind.Created, tab.Kind);
        Assert.Equal(TrackedDocumentOutcomeKind.Skipped, ((await history.RecordDocumentsAsync([Document(" \r\n", TestData.Now.AddMinutes(1), key: Key + "w")], isImport: false))[0]).Kind);
        Assert.Equal(TrackedDocumentOutcomeKind.Skipped, (await history.RecordDocumentsAsync([Document("\t", TestData.Now, key: Key + "x")], isImport: true)).Single().Kind);
        Assert.Equal("BC-TEST a real note", (await history.QueryAsync(new ClipQuery { SearchText = "real note" }, TestContext.Current.CancellationToken)).Single().Preview);
    }

    [Fact]
    public async Task Service_TellsOfOneChangeOrOfMany()
    {
        var history = Start();
        await history.PruneAsync();
        await history.RecordDocumentsAsync([Document("BC-TEST one", TestData.Now)], isImport: false);
        await history.RecordDocumentsAsync([Document("BC-TEST one two", TestData.Now.AddMinutes(1))], isImport: false);
        await history.RecordDocumentsAsync([Document("BC-TEST three", TestData.Now, key: Key + "3"), Document("BC-TEST four", TestData.Now, key: Key + "4")], isImport: false);
        ClipChangeKind[] kinds;
        lock (events)
        {
            kinds = [.. events.Select(e => e.Kind)];
        }

        Assert.Equal([ClipChangeKind.Added, ClipChangeKind.Updated, ClipChangeKind.Reset], kinds);
    }

    private ClipHistoryService Start()
    {
        service = new ClipHistoryService(store, null, () => rules);
        service.Changed += (_, change) =>
        {
            lock (events)
            {
                events.Add(change);
            }
        };
        service.Start();
        return service;
    }

    private string TextOf(long id) =>
        UnicodeTextCodec.Decode(store.GetFormats(id).Single(f => f.Name == ClipFormatNames.UnicodeText).Data);

    private long? MappedEntry(string key)
    {
        using var connection = new SqliteConnection($"Data Source={temp.DatabasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT clip_id FROM tracked_documents WHERE doc_key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as long?;
    }

    private TrackedDocumentOutcome Record(string text, DateTimeOffset at) =>
        store.RecordDocument(Document(text, at), Classify(text), isImport: false);

    private static TrackedDocument Document(string text, DateTimeOffset at, string key = Key, string title = "new 3") =>
        new(NotepadPlusPlusSources.DocumentScope, key, title, NotepadPlusPlusSources.TabCapture(text, title, at, Exe));

    private static ClassifiedClip Classify(string text) => ContentClassifier.Classify(NotepadPlusPlusSources.TabCapture(text, null, TestData.Now, Exe))!;

    private static ClassifiedClip Classify(ClipCapture capture) => ContentClassifier.Classify(capture)!;
}
