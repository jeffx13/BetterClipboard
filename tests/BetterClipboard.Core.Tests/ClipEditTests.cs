using System.Collections.Concurrent;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Documents;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.NotepadPlusPlus;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Shells;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class ClipEditTests : IAsyncLifetime
{
    private const string NotepadPlusPlusExe = @"C:\Program Files\Notepad++\notepad++.exe";

    private const string TabKey = @"C:\Users\BC-TEST\AppData\Roaming\Notepad++\backup\new 3@2026-11-27_101530";

    private static readonly DateTimeOffset EditTime = TestData.Now.AddHours(1);

    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly ConcurrentQueue<ClipChangedEventArgs> events = new();
    private CaptureRules rules = new() { Retention = RetentionPolicy.Unlimited };
    private ClipStore store = null!;
    private ClipHistoryService service = null!;

    public ValueTask InitializeAsync()
    {
        store = temp.OpenStore();
        service = new ClipHistoryService(store, null, () => rules);
        service.Changed += (_, e) => events.Enqueue(e);
        service.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await service.DisposeAsync();
        temp.Dispose();
    }

    // ---- Which cards, and in place or not ----

    [Fact]
    public void CanEdit_FollowsTheKinds()
    {
        Assert.True(ClipEdits.CanEdit(Entry(ClipKind.Text)));
        Assert.True(ClipEdits.CanEdit(Entry(ClipKind.Link)));
        Assert.True(ClipEdits.CanEdit(Entry(ClipKind.Color)));
        Assert.True(ClipEdits.CanEdit(Entry(ClipKind.Files)));
        Assert.True(ClipEdits.CanEdit(Entry(ClipKind.RichText, ClipFormatNames.UnicodeText, ClipFormatNames.Html)));
        Assert.False(ClipEdits.CanEdit(Entry(ClipKind.RichText, ClipFormatNames.Html)));
        Assert.False(ClipEdits.CanEdit(Entry(ClipKind.Image, ClipFormatNames.Png)));
    }

    [Theory]
    [InlineData(ClipOrigin.Captured, false)]
    [InlineData(ClipOrigin.WindowsHistory, false)]
    [InlineData(ClipOrigin.WindowsPinned, false)]
    [InlineData(ClipOrigin.Edited, false)]
    [InlineData(ClipOrigin.ShareX, true)]
    [InlineData(ClipOrigin.RunDialog, true)]
    [InlineData(ClipOrigin.RunDialogHistory, true)]
    [InlineData(ClipOrigin.Everything, true)]
    [InlineData(ClipOrigin.PowerShell, true)]
    [InlineData(ClipOrigin.Cmd, true)]
    [InlineData(ClipOrigin.ClaudeCode, true)]
    [InlineData(ClipOrigin.Codex, true)]
    [InlineData(ClipOrigin.WindowsScreenshot, true)]
    [InlineData(ClipOrigin.NotepadPlusPlusTab, true)]
    [InlineData(ClipOrigin.NotepadPlusPlusFile, true)]
    public void MustSaveAsCopy_ByOrigin(ClipOrigin origin, bool mustCopy)
    {
        Assert.Equal(mustCopy, ClipEdits.MustSaveAsCopy(Entry(ClipKind.Text, origin: origin), tracked: false));

        // Whatever the origin, a tracked card or one with a run time is never changed in place.
        Assert.True(ClipEdits.MustSaveAsCopy(Entry(ClipKind.Text, origin: origin), tracked: true));
        Assert.True(ClipEdits.MustSaveAsCopy(Entry(ClipKind.Text, origin: origin, run: TestData.Now), tracked: false));
    }

    [Theory]
    [InlineData("one line", "\r\n")]
    [InlineData("a\nb\nc", "\n")]
    [InlineData("a\r\nb\r\nc", "\r\n")]
    [InlineData("a\rb", "\r")]
    [InlineData("a\r\nb\nc", "\r\n")]
    [InlineData("a\r\nb\nc\nd", "\n")]
    [InlineData("a\rb\nc", "\n")]
    [InlineData("", "\r\n")]
    public void LineEndingOf_TakesTheMostUsed(string text, string expected) => Assert.Equal(expected, ClipEdits.LineEndingOf(text));

    [Fact]
    public void WithLineEnding_ReplacesEveryKind()
    {
        const string mixed = "a\r\nb\nc\rd\r\n\r\ne";
        Assert.Equal("a\r\nb\r\nc\r\nd\r\n\r\ne", ClipEdits.WithLineEnding(mixed, "\r\n"));
        Assert.Equal("a\nb\nc\nd\n\ne", ClipEdits.WithLineEnding(mixed, "\n"));
        Assert.Equal("a\rb\rc\rd\r\re", ClipEdits.WithLineEnding(mixed, "\r"));
        Assert.Equal("no break", ClipEdits.WithLineEnding("no break", "\n"));
        Assert.Equal("ends\r\n", ClipEdits.WithLineEnding("ends\r", "\r\n"));

        // A text box reports its lines with CR: the original's line breaks come back.
        string original = "first\nsecond\nthird";
        string fromTextBox = "first\rsecond edited\rthird";
        Assert.Equal("first\nsecond edited\nthird", ClipEdits.WithLineEnding(fromTextBox, ClipEdits.LineEndingOf(original)));
    }

    [Fact]
    public void SameText_IgnoresOnlyLineBreaks()
    {
        Assert.True(ClipEdits.SameText("a\r\nb", "a\rb"));
        Assert.True(ClipEdits.SameText("a\nb", "a\r\nb"));
        Assert.False(ClipEdits.SameText("a b", "a  b"));
        Assert.False(ClipEdits.SameText("a\nb", "a\n\nb"));
        Assert.False(ClipEdits.SameText("Case", "case"));
    }

    [Fact]
    public void ParsePaths_ReadsALineEach()
    {
        var good = ClipEdits.ParsePaths("C:\\BC-TEST\\a.txt\r\n\r\n  \"C:\\BC-TEST\\b c.txt\"  \r\nc:/BC-TEST/d/e.txt\r\nC:\\bc-test\\A.TXT\r\n\\\\server\\share\\f.txt\r\n\\\\?\\C:\\BC-TEST\\g.txt\r\n");
        Assert.Null(good.BadLine);
        Assert.Equal(
            ["C:\\BC-TEST\\a.txt", "C:\\BC-TEST\\b c.txt", "c:\\BC-TEST\\d\\e.txt", "\\\\server\\share\\f.txt", "\\\\?\\C:\\BC-TEST\\g.txt"],
            good.Paths);

        Assert.Equal(2, ClipEdits.ParsePaths("C:\\BC-TEST\\a.txt\nrelative\\b.txt").BadLine);
        Assert.Equal(1, ClipEdits.ParsePaths("C:").BadLine);
        Assert.Equal(1, ClipEdits.ParsePaths("C:relative.txt").BadLine);
        Assert.Equal(1, ClipEdits.ParsePaths("\\\\server").BadLine);
        Assert.Equal(1, ClipEdits.ParsePaths("\\\\server\\").BadLine);
        Assert.Equal(1, ClipEdits.ParsePaths("\\BC-TEST\\rooted.txt").BadLine);
        Assert.Equal(3, ClipEdits.ParsePaths("\n\nhttps://example.com/x").BadLine);

        var none = ClipEdits.ParsePaths("\r\n  \r\n");
        Assert.Null(none.BadLine);
        Assert.Empty(none.Paths);
    }

    [Fact]
    public void Formats_AreTextOrFiles()
    {
        var text = ClipEdits.TextFormats("BC-TEST a\r\nb");
        Assert.Equal(ClipFormatNames.UnicodeText, Assert.Single(text).Name);
        Assert.Equal("BC-TEST a\r\nb", UnicodeTextCodec.Decode(text[0].Data));

        var files = ClipEdits.FileFormats(["C:\\BC-TEST\\a.txt", "C:\\BC-TEST\\b.txt"]);
        Assert.Equal([ClipFormatNames.HDrop, ClipFormatNames.PreferredDropEffect], files.Select(f => f.Name));
        Assert.Equal(["C:\\BC-TEST\\a.txt", "C:\\BC-TEST\\b.txt"], DropFilesCodec.Decode(files[0].Data));
        Assert.Throws<ArgumentException>(() => ClipEdits.FileFormats([]));
    }

    [Fact]
    public void Drafts_RoundTrip()
    {
        EditDraft[] drafts =
        [
            new(EditDrafts.EntryKey(42), "BC-TEST text\r\nline two \u05E9\u05DC\u05D5\u05DD 🙂", "hash1", TestData.Now.AddMinutes(5), Caret: 12),
            new(EditDrafts.PromptKey(PromptAgent.Codex, "abc"), "BC-TEST prompt", "hash2", TestData.Now),
        ];
        Assert.Equal(drafts, EditDrafts.Parse(EditDrafts.Format(drafts)));

        // As earlier versions wrote them.
        Assert.Equal([drafts[1]], EditDrafts.Parse($"{{\"v\":1,\"drafts\":[{{\"key\":\"{drafts[1].Key}\",\"text\":\"BC-TEST prompt\",\"base\":\"hash2\",\"saved\":{TestData.Now.UtcTicks}}}]}}"));
        Assert.Empty(EditDrafts.Parse(null));
        Assert.Empty(EditDrafts.Parse("not json"));

        Assert.True(EditDrafts.TryGetEntryId(drafts[0].Key, out long id));
        Assert.Equal(42, id);
        Assert.False(EditDrafts.TryGetEntryId(drafts[1].Key, out _));
    }

    // ---- Saving: in place ----

    [Fact]
    public async Task InPlace_KeepsTheCard_ReplacesItsText()
    {
        var card = await AddAsync("BC-TEST draft of an email", TestData.Now);
        var later = await AddAsync("BC-TEST a later copy", TestData.Now.AddMinutes(5));
        Assert.True(store.SetPinned(card.Id, true, TestData.Now.AddMinutes(6)));
        var group = store.CreateGroup("Work", "\uE8EC", TestData.Now);
        Assert.True(store.AddToGroup(card.Id, group.Id, TestData.Now));
        events.Clear();

        var outcome = await service.SaveEditAsync(Edit(card.Id, "BC-TEST final version of an email"));

        Assert.Equal(ClipEditOutcomeKind.InPlace, outcome.Kind);
        Assert.True(outcome.Saved);
        var edited = store.GetEntry(card.Id)!;
        Assert.Equal(card.LastUsedUtc, edited.LastUsedUtc);
        Assert.Equal(card.CreatedUtc, edited.CreatedUtc);
        Assert.Equal(card.UseCount, edited.UseCount);
        Assert.True(edited.IsPinned);
        Assert.Equal([group.Id], edited.GroupIds);
        Assert.Equal(ClipOrigin.Captured, edited.Origin);
        Assert.Equal(TestData.Notepad.DisplayName, edited.SourceAppName);
        Assert.Equal(EditTime, edited.EditedUtc);
        Assert.Equal("BC-TEST final version of an email", UnicodeTextCodec.Decode(store.GetFormats(card.Id).Single().Data));
        Assert.Empty(store.Query(new ClipQuery { SearchText = "draft of" }, TestContext.Current.CancellationToken));
        Assert.Equal(card.Id, Assert.Single(store.Query(new ClipQuery { SearchText = "final version" }, TestContext.Current.CancellationToken)).Id);

        // The place in the list is unchanged: in time order the later copy still comes first (pins aside, which list first).
        Assert.Equal([later.Id, card.Id], store.Query(new ClipQuery { PinnedFirst = false }, TestContext.Current.CancellationToken).Select(e => e.Id));
        var change = Assert.Single(events);
        Assert.Equal(ClipChangeKind.Updated, change.Kind);
        Assert.Equal(card.Id, change.EntryId);
    }

    [Fact]
    public async Task InPlace_ClassifiesTheEditAgain()
    {
        var text = await AddAsync("BC-TEST soon a link", TestData.Now);
        Assert.Equal(ClipEditOutcomeKind.InPlace, (await service.SaveEditAsync(Edit(text.Id, "https://example.com/bc-test"))).Kind);
        Assert.Equal(ClipKind.Link, store.GetEntry(text.Id)!.Kind);

        var rich = (await service.AddAsync(TestData.Rich("BC-TEST formatted", "<b>BC-TEST formatted</b>")))!;
        Assert.Equal(ClipKind.RichText, rich.Kind);
        Assert.Equal(ClipEditOutcomeKind.InPlace, (await service.SaveEditAsync(Edit(rich.Id, "BC-TEST formatted, edited"))).Kind);
        var plain = store.GetEntry(rich.Id)!;
        Assert.Equal(ClipKind.Text, plain.Kind);
        Assert.False(plain.HasRichFormats);
        Assert.Equal([ClipFormatNames.UnicodeText], store.GetFormats(rich.Id).Select(f => f.Name));
    }

    [Fact]
    public async Task InPlace_FileList()
    {
        var files = (await service.AddAsync(TestData.Files("C:\\BC-TEST\\a.txt", "C:\\BC-TEST\\b.txt")))!;
        var outcome = await service.SaveEditAsync(EditFiles(files.Id, "C:\\BC-TEST\\a.txt", "C:\\BC-TEST\\c.txt"));
        Assert.Equal(ClipEditOutcomeKind.InPlace, outcome.Kind);
        var edited = store.GetEntry(files.Id)!;
        Assert.Equal(ClipKind.Files, edited.Kind);
        Assert.Contains("c.txt", edited.Preview, StringComparison.Ordinal);
        var formats = store.GetFormats(files.Id);
        Assert.Equal(["C:\\BC-TEST\\a.txt", "C:\\BC-TEST\\c.txt"], DropFilesCodec.Decode(formats.Single(f => f.Name == ClipFormatNames.HDrop).Data));
        Assert.Contains(formats, f => f.Name == ClipFormatNames.PreferredDropEffect);
    }

    [Fact]
    public async Task InPlace_TheReplacedTextStaysOutOfImports()
    {
        var card = await AddAsync("BC-TEST before the edit", TestData.Now);
        await service.SaveEditAsync(Edit(card.Id, "BC-TEST after the edit"));

        int imported = await service.ImportAsync([TestData.Text("BC-TEST before the edit", TestData.Now.AddHours(2), ClipOrigin.WindowsHistory)]);
        Assert.Equal(0, imported);
        Assert.Single(store.Query(new ClipQuery(), TestContext.Current.CancellationToken));

        var again = await AddAsync("BC-TEST before the edit", TestData.Now.AddHours(3));
        Assert.NotEqual(card.Id, again.Id);
        Assert.Equal(2, store.Query(new ClipQuery(), TestContext.Current.CancellationToken).Count);
    }

    [Fact]
    public async Task InPlace_UnchangedText_WritesNothing()
    {
        var rich = (await service.AddAsync(TestData.Rich("BC-TEST keep my bold", "<b>BC-TEST keep my bold</b>")))!;
        events.Clear();
        var outcome = await service.SaveEditAsync(Edit(rich.Id, "BC-TEST keep my bold"));
        Assert.Equal(ClipEditOutcomeKind.Unchanged, outcome.Kind);
        Assert.True(outcome.Saved);
        Assert.Equal(rich.Id, outcome.Entry!.Id);
        Assert.True(store.GetEntry(rich.Id)!.HasRichFormats);
        Assert.Null(store.GetEntry(rich.Id)!.EditedUtc);
        Assert.Empty(events);
    }

    [Fact]
    public async Task InPlace_IntoAnotherCardsText_Merges()
    {
        var older = await AddAsync("BC-TEST the same words", TestData.Now);
        var edited = await AddAsync("BC-TEST almost the same words", TestData.Now.AddMinutes(10));
        Assert.True(store.SetPinned(edited.Id, true, TestData.Now.AddMinutes(11)));
        var group = store.CreateGroup("Ideas", "\uE8EC", TestData.Now);
        Assert.True(store.AddToGroup(edited.Id, group.Id, TestData.Now));
        events.Clear();

        var outcome = await service.SaveEditAsync(Edit(edited.Id, "BC-TEST the same words"));

        Assert.Equal(ClipEditOutcomeKind.Merged, outcome.Kind);
        Assert.Equal(older.Id, outcome.Entry!.Id);
        Assert.Equal(edited.Id, outcome.RemovedId);
        Assert.Null(store.GetEntry(edited.Id));
        var holder = store.GetEntry(older.Id)!;
        Assert.True(holder.IsPinned);
        Assert.Equal([group.Id], holder.GroupIds);
        Assert.Equal(edited.LastUsedUtc, holder.LastUsedUtc);
        Assert.Equal(EditTime, holder.EditedUtc);
        Assert.Equal([ClipChangeKind.Removed, ClipChangeKind.Updated], events.Select(e => e.Kind));
        Assert.Equal(0, await service.ImportAsync([TestData.Text("BC-TEST almost the same words", TestData.Now.AddHours(2), ClipOrigin.WindowsHistory)]));
    }

    // ---- Saving: a new card ----

    [Fact]
    public async Task AsCopy_LeavesTheOriginal_CopyKeepsSourcePinAndGroups()
    {
        var card = await AddAsync("BC-TEST template v1", TestData.Now);
        Assert.True(store.SetPinned(card.Id, true, TestData.Now));
        var group = store.CreateGroup("Snippets", "\uE8EC", TestData.Now);
        Assert.True(store.AddToGroup(card.Id, group.Id, TestData.Now));
        events.Clear();

        var outcome = await service.SaveEditAsync(Edit(card.Id, "BC-TEST template v2", asCopy: true));

        Assert.Equal(ClipEditOutcomeKind.Copied, outcome.Kind);
        var copy = outcome.Entry!;
        Assert.NotEqual(card.Id, copy.Id);
        Assert.Equal(ClipOrigin.Edited, copy.Origin);
        Assert.Equal(TestData.Notepad.DisplayName, copy.SourceAppName);
        Assert.True(copy.IsPinned);
        Assert.Equal([group.Id], copy.GroupIds);
        Assert.Equal(EditTime, copy.EditedUtc);
        Assert.Equal(EditTime, copy.LastUsedUtc);
        Assert.Equal("BC-TEST template v1", UnicodeTextCodec.Decode(store.GetFormats(card.Id).Single().Data));
        Assert.Equal(ClipChangeKind.Added, Assert.Single(events).Kind);
        Assert.Equal(copy.Id, store.Query(new ClipQuery(), TestContext.Current.CancellationToken)[0].Id);
    }

    [Fact]
    public async Task NotepadPlusPlusTab_EditIsACopy_TheTabKeepsUpdatingTheOriginal()
    {
        var tab = store.RecordDocument(Tab("BC-TEST shopping: milk, eggs, bread", TestData.Now), Classify("BC-TEST shopping: milk, eggs, bread"), isImport: false).Entry!;
        Assert.Equal(ClipOrigin.NotepadPlusPlusTab, tab.Origin);

        var source = new SourceAppInfo("notepad++", NotepadPlusPlusExe, NotepadPlusPlusSources.DisplayName);
        var outcome = await service.SaveEditAsync(Edit(tab.Id, "BC-TEST my own list: tea", source: source, title: "new 3"));

        Assert.Equal(ClipEditOutcomeKind.Copied, outcome.Kind);
        var copy = outcome.Entry!;
        Assert.NotEqual(tab.Id, copy.Id);
        Assert.Equal("new 3", copy.SourceTitle);
        Assert.Contains(store.Query(new ClipQuery { Filter = ClipFilter.NotepadPlusPlus }, TestContext.Current.CancellationToken), e => e.Id == copy.Id);

        // Notepad++ writes the tab's next version: it lands on the original, in place; the edit stays as the user saved it.
        var next = store.RecordDocument(Tab("BC-TEST shopping: milk, eggs, bread, butter", TestData.Now.AddHours(2)), Classify("BC-TEST shopping: milk, eggs, bread, butter"), isImport: false);
        Assert.Equal(TrackedDocumentOutcomeKind.Updated, next.Kind);
        Assert.Equal(tab.Id, next.Entry!.Id);
        Assert.Equal("BC-TEST shopping: milk, eggs, bread, butter", UnicodeTextCodec.Decode(store.GetFormats(tab.Id).Single().Data));
        Assert.Equal("BC-TEST my own list: tea", UnicodeTextCodec.Decode(store.GetFormats(copy.Id).Single().Data));
    }

    [Fact]
    public async Task TrackedPlainCopy_IsSavedAsACopy()
    {
        var copied = await AddAsync("BC-TEST shared text", TestData.Now);
        var mapped = store.RecordDocument(Tab("BC-TEST shared text", TestData.Now.AddMinutes(1)), Classify("BC-TEST shared text"), isImport: false);
        Assert.Equal(copied.Id, mapped.Entry!.Id);
        Assert.True(store.IsTracked(copied.Id));

        var outcome = await service.SaveEditAsync(Edit(copied.Id, "BC-TEST shared text, edited"));
        Assert.Equal(ClipEditOutcomeKind.Copied, outcome.Kind);
        Assert.Equal("BC-TEST shared text", UnicodeTextCodec.Decode(store.GetFormats(copied.Id).Single().Data));
    }

    [Fact]
    public async Task EditMergedIntoATabsCard_TheTabsNextChangeLeavesIt()
    {
        const string text = "BC-TEST the tab's words";
        const string grown = text + ", and more";
        var tab = store.RecordDocument(Tab(text, TestData.Now), Classify(text), isImport: false).Entry!;
        var copy = await AddAsync("BC-TEST the tab words", TestData.Now.AddMinutes(1));
        var outcome = await service.SaveEditAsync(Edit(copy.Id, text));
        Assert.Equal(ClipEditOutcomeKind.Merged, outcome.Kind);
        Assert.Equal(tab.Id, outcome.Entry!.Id);

        var next = store.RecordDocument(Tab(grown, TestData.Now.AddHours(2)), Classify(grown), isImport: false);
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, next.Kind);
        Assert.Equal(tab.Id, next.PreviousEntryId);
        Assert.NotEqual(tab.Id, next.Entry!.Id);
        Assert.Equal(text, UnicodeTextCodec.Decode(store.GetFormats(tab.Id).Single().Data));
    }

    [Fact]
    public void EditWrittenInPlaceOntoATabsCard_TheTabsNextChangeLeavesIt()
    {
        const string text = "BC-TEST the tab's first words";
        const string edited = "BC-TEST the user's own words";
        const string grown = edited + ", and the tab's next words";
        var tab = store.RecordDocument(Tab(text, TestData.Now), Classify(text), isImport: false).Entry!;
        var edit = Edit(tab.Id, edited).Capture;
        var written = store.ReplaceContent(tab.Id, edit, ContentClassifier.Classify(edit)!);
        Assert.Equal(ClipEditOutcomeKind.InPlace, written?.Outcome.Kind);

        var next = store.RecordDocument(Tab(grown, TestData.Now.AddHours(2)), Classify(grown), isImport: false);
        Assert.Equal(TrackedDocumentOutcomeKind.NewCopy, next.Kind);
        Assert.Equal(edited, UnicodeTextCodec.Decode(store.GetFormats(tab.Id).Single().Data));
    }

    [Fact]
    public async Task WinRCommand_EditIsACopyWithoutARunTime()
    {
        var run = (await service.AddAsync(TestData.Text("BC-TEST notepad C:\\BC-TEST\\a.txt", TestData.Now, ClipOrigin.RunDialog, source: new SourceAppInfo("Win+R", null, "Win+R"))))!;
        Assert.True(run.HasRunHistory);

        var outcome = await service.SaveEditAsync(Edit(run.Id, "BC-TEST notepad C:\\BC-TEST\\b.txt", source: new SourceAppInfo("Win+R", null, "Win+R")));

        Assert.Equal(ClipEditOutcomeKind.Copied, outcome.Kind);
        Assert.False(outcome.Entry!.HasRunHistory);
        Assert.Equal(run.Id, Assert.Single(store.Query(new ClipQuery { Filter = ClipFilter.Run }, TestContext.Current.CancellationToken)).Id);
    }

    [Fact]
    public async Task UnstoredPrompt_BecomesACardInItsTab()
    {
        var outcome = await service.SaveEditAsync(Edit(null, "BC-TEST refactor the parser, keep tests green", source: PromptAgents.SourceOf(PromptAgent.ClaudeCode)));
        Assert.Equal(ClipEditOutcomeKind.Copied, outcome.Kind);
        Assert.Equal(ClipOrigin.Edited, outcome.Entry!.Origin);
        Assert.Contains(store.Query(new ClipQuery { Filter = ClipFilter.ClaudeCode }, TestContext.Current.CancellationToken), e => e.Id == outcome.Entry.Id);
    }

    [Fact]
    public async Task AsCopy_IntoAnExistingText_MovesThatCardUp()
    {
        var existing = await AddAsync("BC-TEST already here", TestData.Now);
        var card = await AddAsync("BC-TEST something else", TestData.Now.AddMinutes(1));
        events.Clear();

        var outcome = await service.SaveEditAsync(Edit(card.Id, "BC-TEST already here", asCopy: true));

        Assert.Equal(ClipEditOutcomeKind.Copied, outcome.Kind);
        Assert.Equal(existing.Id, outcome.Entry!.Id);
        Assert.Equal(EditTime, outcome.Entry.LastUsedUtc);
        Assert.Equal(ClipChangeKind.Updated, Assert.Single(events).Kind);
        Assert.Equal(2, store.Query(new ClipQuery(), TestContext.Current.CancellationToken).Count);
    }

    [Fact]
    public async Task DeletedCard_IsSavedAsANewCard()
    {
        var card = await AddAsync("BC-TEST soon deleted", TestData.Now);
        await service.DeleteAsync([card.Id]);
        var outcome = await service.SaveEditAsync(Edit(card.Id, "BC-TEST rescued text"));
        Assert.Equal(ClipEditOutcomeKind.Copied, outcome.Kind);
        Assert.NotEqual(card.Id, outcome.Entry!.Id);
        Assert.Equal(ClipOrigin.Edited, outcome.Entry.Origin);
    }

    [Fact]
    public async Task EditIntoADeletedText_IsSaved()
    {
        var deleted = await AddAsync("BC-TEST deleted words", TestData.Now);
        await service.DeleteAsync([deleted.Id]);
        var card = await AddAsync("BC-TEST other words", TestData.Now.AddMinutes(1));

        var inPlace = await service.SaveEditAsync(Edit(card.Id, "BC-TEST deleted words"));
        Assert.Equal(ClipEditOutcomeKind.InPlace, inPlace.Kind);

        var copy = await service.SaveEditAsync(Edit(null, "BC-TEST other words"));
        Assert.Equal(ClipEditOutcomeKind.Copied, copy.Kind);
        Assert.Equal(2, store.Query(new ClipQuery(), TestContext.Current.CancellationToken).Count);
    }

    // ---- Rules ----

    [Fact]
    public async Task PauseAndIgnoredApps_DoNotApply()
    {
        var card = await AddAsync("BC-TEST paused edit", TestData.Now);
        rules = new CaptureRules
        {
            Retention = RetentionPolicy.Unlimited,
            IsPaused = true,
            IgnoredProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { TestData.Notepad.ProcessName },
        };

        Assert.Equal(ClipEditOutcomeKind.InPlace, (await service.SaveEditAsync(Edit(card.Id, "BC-TEST paused edit, saved"))).Kind);
        Assert.Equal(ClipEditOutcomeKind.Copied, (await service.SaveEditAsync(Edit(card.Id, "BC-TEST paused copy", asCopy: true))).Kind);
    }

    [Fact]
    public async Task Refusals_WriteNothing()
    {
        var secret = await AddAsync("BC-TEST secret phrase", TestData.Now);
        Assert.NotNull(await service.ForgetAsync(secret.Id));
        var card = await AddAsync("BC-TEST ordinary text", TestData.Now.AddMinutes(1));
        var before = UnicodeTextCodec.Decode(store.GetFormats(card.Id).Single().Data);

        var forgotten = await service.SaveEditAsync(Edit(card.Id, "  BC-TEST secret phrase\r\n"));
        Assert.Equal(ClipEditOutcomeKind.Forgotten, forgotten.Kind);
        Assert.False(forgotten.Saved);
        Assert.Equal(0L, store.GetForgotten().Single().BlockedCount);

        Assert.Equal(ClipEditOutcomeKind.Empty, (await service.SaveEditAsync(Edit(card.Id, " \r\n\t "))).Kind);

        rules = new CaptureRules { Retention = RetentionPolicy.Unlimited, MaxItemBytes = 16 };
        Assert.Equal(ClipEditOutcomeKind.TooLarge, (await service.SaveEditAsync(Edit(card.Id, "BC-TEST far too long for the limit"))).Kind);

        Assert.Equal(before, UnicodeTextCodec.Decode(store.GetFormats(card.Id).Single().Data));
        Assert.Single(store.Query(new ClipQuery(), TestContext.Current.CancellationToken));
    }

    // ---- Helpers ----

    private async Task<ClipEntry> AddAsync(string text, DateTimeOffset at) => (await service.AddAsync(TestData.Text(text, at)))!;

    private static ClipEditRequest Edit(long? id, string text, bool asCopy = false, SourceAppInfo? source = null, string? title = null) =>
        new(new ClipCapture
        {
            Formats = ClipEdits.TextFormats(text),
            CapturedAtUtc = EditTime,
            Origin = ClipOrigin.Edited,
            Source = source ?? TestData.Notepad,
            SourceTitle = title,
        }, id, asCopy);

    private static ClipEditRequest EditFiles(long id, params string[] paths) =>
        new(new ClipCapture { Formats = ClipEdits.FileFormats(paths), CapturedAtUtc = EditTime, Origin = ClipOrigin.Edited, Source = TestData.Notepad }, id, AsCopy: false);

    private static TrackedDocument Tab(string text, DateTimeOffset at) =>
        new(NotepadPlusPlusSources.DocumentScope, TabKey, "new 3", NotepadPlusPlusSources.TabCapture(text, "new 3", at, NotepadPlusPlusExe));

    private static ClassifiedClip Classify(string text) => ContentClassifier.Classify(NotepadPlusPlusSources.TabCapture(text, null, TestData.Now, NotepadPlusPlusExe))!;

    private static ClipEntry Entry(ClipKind kind, string? formats = null, ClipOrigin origin = ClipOrigin.Captured, DateTimeOffset? run = null) =>
        Entry(kind, formats is null ? [ClipFormatNames.UnicodeText] : [formats], origin, run);

    private static ClipEntry Entry(ClipKind kind, string first, string second) => Entry(kind, [first, second], ClipOrigin.Captured, null);

    private static ClipEntry Entry(ClipKind kind, string[] formats, ClipOrigin origin, DateTimeOffset? run) => new()
    {
        Id = 1,
        Kind = kind,
        Preview = "BC-TEST",
        ContentHash = "T:test",
        Origin = origin,
        FormatNames = formats,
        LastRunUtc = run,
    };
}
