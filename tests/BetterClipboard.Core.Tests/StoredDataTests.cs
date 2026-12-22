using BetterClipboard.Core.Content;
using BetterClipboard.Core.Everything;
using BetterClipboard.Core.Integrations;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.NotepadPlusPlus;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Shells;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class StoredDataTests : IAsyncLifetime
{
    private static readonly SourceAppInfo NotepadPlusPlus = NotepadPlusPlusSources.Source(@"C:\Program Files\Notepad++\notepad++.exe");

    private static readonly SourceAppInfo EverythingApp = new("Everything", @"C:\Program Files\Everything\Everything.exe", "Everything");

    private readonly TempDirectory temp = TestData.NewTempDirectory();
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
    public void Parts_AreWellFormed()
    {
        foreach (var source in StoredData.Sources)
        {
            var parts = StoredData.PartsOf(source);
            Assert.NotEmpty(parts);
            Assert.Equal(parts.Count, parts.Select(p => p.Id).Distinct().Count());
            Assert.All(parts, part => Assert.NotEqual(part.Id, StoredText.LabelOf(part.Id)));
            Assert.False(string.IsNullOrWhiteSpace(StoredText.NoteOf(source)));
            Assert.False(string.IsNullOrWhiteSpace(StoredText.SwitchTitleOf(source)));

            var entryParts = parts.Where(p => p.Kind == StoredPartKind.Entries && p.Id != StoredData.ProtectedPartId).ToList();
            Assert.All(entryParts, part =>
            {
                Assert.True(part.SelectedByDefault);
                Assert.All(part.Selections, s => Assert.Equal(StoredProtection.Unprotected, s.Protection));
            });
            var protectedPart = Assert.Single(parts, p => p.Id == StoredData.ProtectedPartId);
            Assert.False(protectedPart.SelectedByDefault);
            Assert.Equal(
                entryParts.SelectMany(p => p.Selections).Select(s => s with { Protection = StoredProtection.Protected }),
                protectedPart.Selections);
            Assert.All(parts.Where(p => p.Kind == StoredPartKind.HiddenList), part => Assert.False(part.SelectedByDefault));
            Assert.All(parts.Where(p => p.Kind is StoredPartKind.HiddenList or StoredPartKind.KeptCommands), part => Assert.NotNull(part.StateName));
            Assert.All(parts.Where(p => p.Kind == StoredPartKind.PromptArchive), part => Assert.NotNull(part.Agent));
        }
    }

    [Fact]
    public void EntryParts_TogetherAreTheTab()
    {
        Seed();
        foreach (var source in StoredData.Sources.Where(s => s is not (StoredSource.NotepadPlusPlusTabs or StoredSource.NotepadPlusPlusFiles)))
        {
            var tab = TabIds(StoredData.TabOf(source));
            Assert.NotEmpty(tab);
            Assert.Equal(tab.Count, store.CountStored(EntrySelections(source)));
        }

        var notepad = EntrySelections(StoredSource.NotepadPlusPlusTabs).Concat(EntrySelections(StoredSource.NotepadPlusPlusFiles)).ToList();
        Assert.Equal(TabIds(ClipFilter.NotepadPlusPlus).Count, store.CountStored(notepad));
    }

    [Fact]
    public void Delete_DefaultTicks_KeepsPinsGroupsAndOtherTabs_AndTombstones()
    {
        long shot = Add(TestData.ShareXShot(1, TestData.Now));
        long copy = Add(TestData.Text("BC-TEST copied by ShareX", TestData.Now.AddMinutes(1), source: TestData.ShareX));
        long pinned = Add(TestData.ShareXShot(2, TestData.Now.AddMinutes(2)));
        Assert.True(store.SetPinned(pinned, pinned: true, TestData.Now));
        long grouped = Add(TestData.ShareXShot(3, TestData.Now.AddMinutes(3)));
        var group = store.CreateGroup("Work", GroupIconCatalog.All[0].Glyph, TestData.Now);
        Assert.True(store.AddToGroup(grouped, group.Id, TestData.Now));
        long other = Add(TestData.Text("BC-TEST Notepad copy", TestData.Now.AddMinutes(4), source: TestData.Notepad));

        var ticked = StoredData.PartsOf(StoredSource.ShareX).Where(p => p.SelectedByDefault).SelectMany(p => p.Selections).ToList();
        Assert.Equal(2, store.DeleteStored(ticked, TestData.Now.AddMinutes(10)));
        Assert.Null(store.GetEntry(shot));
        Assert.Null(store.GetEntry(copy));
        Assert.NotNull(store.GetEntry(pinned));
        Assert.NotNull(store.GetEntry(grouped));
        Assert.NotNull(store.GetEntry(other));

        // ShareX's origin is import-like: a catch-up of the same file is suppressed; a live copy lifts the tombstone.
        Assert.Null(store.Upsert(TestData.ShareXShot(1, TestData.Now.AddMinutes(11)), Classify(TestData.ShareXShot(1)), null, bumpIfExists: true));
        var live = new ClipCapture
        {
            Formats = TestData.ShareXShot(1).Formats,
            CapturedAtUtc = TestData.Now.AddMinutes(12),
            Origin = ClipOrigin.Captured,
            Source = TestData.ShareX,
        };
        Assert.NotNull(store.Upsert(live, Classify(live), null, bumpIfExists: true));
    }

    /// <summary>A pinned copy without a source path makes ShareX's filter NULL, not false.</summary>
    [Fact]
    public void Delete_ProtectedPart_TakesPinsAndGroups_NeverOtherTabs()
    {
        long pinned = Add(TestData.ShareXShot(2, TestData.Now));
        Assert.True(store.SetPinned(pinned, pinned: true, TestData.Now));
        long grouped = Add(TestData.ShareXShot(3, TestData.Now.AddMinutes(1)));
        var group = store.CreateGroup("Work", GroupIconCatalog.All[0].Glyph, TestData.Now);
        Assert.True(store.AddToGroup(grouped, group.Id, TestData.Now));
        long pinnedElsewhere = Add(TestData.Text("BC-TEST pinned, no path", TestData.Now.AddMinutes(2), source: new SourceAppInfo("tool", null, "Tool")));
        Assert.True(store.SetPinned(pinnedElsewhere, pinned: true, TestData.Now));

        var protectedPart = StoredData.PartsOf(StoredSource.ShareX).Single(p => p.Id == StoredData.ProtectedPartId);
        Assert.Equal(2, store.DeleteStored(protectedPart.Selections, TestData.Now.AddMinutes(10)));
        Assert.NotNull(store.GetEntry(pinnedElsewhere));
        Assert.Single(store.GetGroups(), g => g.Id == group.Id);
    }

    [Fact]
    public void Delete_Nothing()
    {
        Add(TestData.ShareXShot(1, TestData.Now));
        Assert.Equal(0, store.DeleteStored([], TestData.Now));
        Assert.Equal(0, store.DeleteStored(StoredData.PartsOf(StoredSource.Codex).Where(p => p.Kind == StoredPartKind.Entries).SelectMany(p => p.Selections).ToList(), TestData.Now));
        Assert.Equal(1, store.GetStats().Count);
    }

    [Fact]
    public async Task Service_CountsEachPart()
    {
        Seed();
        store.SetStateValue(CmdHistory.KeptStateName, CmdHistory.FormatKept([
            new KeptCommand("dir BC-TEST", 2, TestData.Now.AddMinutes(1)),
            new KeptCommand("cd BC-TEST", 1, TestData.Now.AddMinutes(3)),
        ]));
        store.SetStateValue(ShellTab.HiddenStateName(ShellKind.Cmd), ShellTab.FormatHidden([new HiddenCommand("hash-a", 1), new HiddenCommand("hash-b", 2)]));
        store.SetStateValue(EverythingTab.HiddenStateName, EverythingTab.FormatHidden(new Dictionary<string, DateTimeOffset>
        {
            [@"C:\BC-TEST\old.txt"] = TestData.Now,
            [@"C:\BC-TEST\new.txt"] = TestData.Now.AddHours(1),
        }));
        var history = await StartAsync();
        await IngestAsync(history, PromptAgent.ClaudeCode, ("BC-TEST first prompt", 1), ("BC-TEST second prompt", 2), ("BC-TEST first prompt", 3));

        var stored = await history.CountStoredAsync();
        Assert.Equal([("cmd.list", 2L), ("cmd.kept", 1L), ("cmd.hidden", 2L)], Parts(StoredSource.Cmd));
        Assert.Contains(("everything.hidden", 2L), Parts(StoredSource.Everything));
        Assert.Contains(("claude.archive", 2L), Parts(StoredSource.ClaudeCode));
        Assert.Equal(TabIds(ClipFilter.ShareX).Count, stored[StoredSource.ShareX].Sum(part => part.Count));
        Assert.Equal(StoredData.Sources, stored.Keys);

        IEnumerable<(string, long)> Parts(StoredSource source) => stored[source].Select(part => (part.Part.Id, part.Count));
    }

    [Fact]
    public async Task Service_Delete()
    {
        Seed();
        store.SetStateValue(CmdHistory.KeptStateName, CmdHistory.FormatKept([new KeptCommand("dir BC-TEST", 1, TestData.Now)]));
        store.SetStateValue(ShellTab.HiddenStateName(ShellKind.Cmd), ShellTab.FormatHidden([new HiddenCommand("hash-a", 1)]));
        var history = await StartAsync();
        await IngestAsync(history, PromptAgent.Codex, ("BC-TEST codex prompt", 1));
        int resets = 0;
        var cleared = new List<PromptAgent>();
        history.Changed += (_, e) => resets += e.Kind == ClipChangeKind.Reset ? 1 : 0;
        history.PromptsChanged += (_, agent) => cleared.Add(agent);

        await history.DeleteStoredAsync([.. StoredData.PartsOf(StoredSource.Cmd).Where(part => part.SelectedByDefault)]);
        Assert.Empty(TabIds(ClipFilter.Cmd));
        Assert.Empty(CmdHistory.ParseKept(store.GetStateValue(CmdHistory.KeptStateName)));
        Assert.Single(ShellTab.ParseHidden(store.GetStateValue(ShellTab.HiddenStateName(ShellKind.Cmd))));
        Assert.Equal(1, resets);

        await history.DeleteStoredAsync([.. StoredData.PartsOf(StoredSource.Codex).Where(part => part.Kind == StoredPartKind.PromptArchive)]);
        Assert.Equal([PromptAgent.Codex], cleared);
        Assert.Equal(0, store.GetPromptStats(PromptAgent.Codex).Sends);

        Assert.Contains(ClipFilter.Run, await history.FindFilledAsync(ClipFilter.Run, ClipFilter.Snipping));
        await history.DeleteStoredAsync(StoredData.PartsOf(StoredSource.RunHistory));
        Assert.Equal([ClipFilter.Snipping], await history.FindFilledAsync(ClipFilter.Run, ClipFilter.Snipping));
    }

    private void Seed()
    {
        var at = TestData.Now;
        var group = store.CreateGroup("Work", GroupIconCatalog.All[0].Glyph, at);
        int minute = 0;
        DateTimeOffset Next() => at.AddMinutes(++minute);

        Add(TestData.ShareXShot(1, Next()));
        Add(TestData.Text("BC-TEST copied by ShareX", Next(), source: TestData.ShareX));
        Pin(Add(TestData.ShareXShot(2, Next())));
        Add(new ClipCapture
        {
            Formats = [new ClipFormatData(ClipFormatNames.Png, Enumerable.Repeat((byte)7, 64).ToArray())],
            CapturedAtUtc = Next(),
            Origin = ClipOrigin.WindowsScreenshot,
            Source = WindowsScreenshots.WinPrtScnSource,
        });
        Add(TestData.Text("BC-TEST snipped text", Next(), source: WindowsScreenshots.SnippingToolSource(@"C:\Program Files\WindowsApps\Microsoft.ScreenSketch\SnippingTool\SnippingTool.exe")));
        Add(TestData.Text("BC-TEST unsaved tab", Next(), ClipOrigin.NotepadPlusPlusTab, source: NotepadPlusPlus));
        Add(TestData.Text(@"C:\BC-TEST\opened.txt", Next(), ClipOrigin.NotepadPlusPlusFile, source: NotepadPlusPlus));
        Group(Add(TestData.Text("BC-TEST copied in Notepad++", Next(), source: NotepadPlusPlus)), group.Id);
        Add(TestData.Text(@"C:\BC-TEST\pick.txt", Next(), ClipOrigin.Everything, source: EverythingApp));
        Add(TestData.Text("BC-TEST copied in Everything", Next(), source: EverythingApp));
        Add(RunMru.CreateCapture("BC-TEST notepad", Next(), observedRun: true));
        Add(RunMru.CreateCapture("BC-TEST calc", Next(), observedRun: false));
        Pin(Add(RunMru.CreateCapture("BC-TEST winver", Next(), observedRun: true)));
        Add(TestData.Text("Get-ChildItem BC-TEST", Next(), ClipOrigin.PowerShell, source: ShellSources.For(ShellKind.PowerShell)));
        Add(TestData.Text("dir BC-TEST kept", Next(), ClipOrigin.Cmd, source: ShellSources.For(ShellKind.Cmd)));
        Add(TestData.Text("BC-TEST kept prompt", Next(), ClipOrigin.ClaudeCode, source: PromptAgents.SourceOf(PromptAgent.ClaudeCode)));
        Add(TestData.Text("BC-TEST /copy output", Next(), source: PromptAgents.SourceOf(PromptAgent.ClaudeCode)));
        Add(TestData.Text("BC-TEST kept codex prompt", Next(), ClipOrigin.Codex, source: PromptAgents.SourceOf(PromptAgent.Codex)));
        Add(TestData.Text("BC-TEST plain copy", Next(), source: TestData.Notepad));
        Pin(Add(TestData.Text("BC-TEST pinned plain copy", Next(), source: new SourceAppInfo("tool", null, "Tool"))));
        Group(Add(TestData.Text("BC-TEST grouped plain copy", Next())), group.Id);

        void Pin(long id) => Assert.True(store.SetPinned(id, pinned: true, at));
        void Group(long id, long groupId) => Assert.True(store.AddToGroup(id, groupId, at));
    }

    private static List<StoredSelection> EntrySelections(StoredSource source) =>
        StoredData.PartsOf(source).Where(p => p.Kind == StoredPartKind.Entries).SelectMany(p => p.Selections).ToList();

    private List<long> TabIds(ClipFilter filter) =>
        store.Query(new ClipQuery { Filter = filter, Limit = 10_000, PinnedFirst = false }).Select(e => e.Id).Order().ToList();

    private long Add(ClipCapture capture) =>
        store.Upsert(capture, Classify(capture), null, bumpIfExists: capture.Origin != ClipOrigin.RunDialogHistory)!.Entry.Id;

    private static ClassifiedClip Classify(ClipCapture capture) => ContentClassifier.Classify(capture)!;

    private async Task<ClipHistoryService> StartAsync()
    {
        service = new ClipHistoryService(store, null, () => new CaptureRules { Retention = RetentionPolicy.Unlimited });
        service.Start();
        await service.PruneAsync();
        return service;
    }

    private static Task IngestAsync(ClipHistoryService history, PromptAgent agent, params (string Text, int Minute)[] prompts)
    {
        var kind = agent == PromptAgent.Codex ? PromptSourceKind.CodexHistory : PromptSourceKind.ClaudeHistory;
        return history.IngestPromptsAsync(new PromptBatch
        {
            Agent = agent,
            Kind = kind,
            FileKey = Guid.NewGuid().ToString("N"),
            Path = "BC-TEST",
            Checkpoint = new TailCheckpoint { Offset = 1, Length = 1 },
            Prompts = prompts.Select((p, i) => new AgentPrompt(kind, $"bc-test-{agent}-{i}", "s", null, TestData.Now.AddMinutes(p.Minute), p.Text)).ToList(),
        });
    }
}
