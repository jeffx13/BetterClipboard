using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Integrations;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class RunMruTests
{
    private static readonly Dictionary<string, string> Values = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = @"notepad\1",
        ["b"] = @"cmd /c echo BC-TEST\1",
        ["c"] = @"C:\BC-TEST\folder\1",
    };

    [Fact]
    public void Parse_FollowsMruListOrder_AndStripsTheShowCommand()
    {
        Assert.Equal([@"C:\BC-TEST\folder", "notepad", "cmd /c echo BC-TEST"], RunMru.Parse("cab", Values.GetValueOrDefault));
        Assert.Empty(RunMru.Parse(null, Values.GetValueOrDefault));
        Assert.Empty(RunMru.Parse(string.Empty, Values.GetValueOrDefault));
    }

    [Fact]
    public void Parse_SkipsWhatTheDialogWouldNotShow()
    {
        var values = new Dictionary<string, string>(Values, StringComparer.OrdinalIgnoreCase)
        {
            ["d"] = @"   \1",
            ["e"] = @"NOTEPAD\1",
            ["f"] = "  spaced BC-TEST  ",
        };

        Assert.Equal(["notepad", "cmd /c echo BC-TEST", "spaced BC-TEST"], RunMru.Parse("axb?dZef", values.GetValueOrDefault));
    }

    [Fact]
    public void StripShowCommand_RemovesOnlyTheSuffix()
    {
        Assert.Equal("calc", RunMru.StripShowCommand(@"calc\1"));
        Assert.Equal("calc", RunMru.StripShowCommand(@"calc\12"));
        Assert.Equal(@"calc\123", RunMru.StripShowCommand(@"calc\123"));
        Assert.Equal("calc", RunMru.StripShowCommand("calc"));
        Assert.Equal(@"C:\BC-TEST", RunMru.StripShowCommand(@"C:\BC-TEST\1"));
    }

    [Fact]
    public void Fingerprint_KnownAnswers_CaseInsensitive()
    {
        Assert.Equal("dd606b024c328553", RunMru.Fingerprint("notepad"));
        Assert.Equal("dd606b024c328553", RunMru.Fingerprint("NotePad"));
        Assert.Equal("ef8ee5d78919e240", RunMru.Fingerprint("cmd /c echo BC-TEST"));
        Assert.Equal("747ea8422bae717e", RunMru.Fingerprint("écho BC-TEST"));
        Assert.Equal("dbbc38d727b823f9", RunMru.Fingerprint("פנקס BC-TEST"));
        Assert.NotEqual(RunMru.Fingerprint("notepad"), RunMru.Fingerprint("notepad2"));
    }

    [Theory]
    [InlineData("abc", "abc", "")] // nothing ran (or the newest ran again: invisible by design)
    [InlineData("abc", "dabc", "d")] // a new command, list not full
    [InlineData("abc", "dab", "d")] // a new command evicting the oldest (full list)
    [InlineData("abc", "cab", "c")] // an older command ran again
    [InlineData("abc", "edab", "ed")] // two new commands
    [InlineData("abc", "bdac", "bd")] // a new command, then an older one again
    [InlineData("abc", "", "")] // the list was cleared
    [InlineData("abc", "ac", "")] // an entry deleted by hand
    [InlineData("", "ba", "ba")] // the first runs into an empty list
    [InlineData("ab", "ab", "")] // ran b then a again: back in the old order, so invisible (documented limit)
    public void RunsSince_ReportsTheMovedPrefix(string previous, string current, string expected)
    {
        var commands = current.Select(Command).ToArray();
        var snapshot = previous.Select(letter => RunMru.Fingerprint(Command(letter))).ToArray();
        Assert.Equal(expected.Select(Command), RunMru.RunsSince(snapshot, commands));
    }

    [Fact]
    public void RunsSince_IgnoresLetterCase()
    {
        Assert.Empty(RunMru.RunsSince([RunMru.Fingerprint("NOTEPAD")], ["notepad"]));
    }

    [Fact]
    public void Snapshot_RoundTrips_AndTellsFirstLookApart()
    {
        var stored = RunMru.FormatSnapshot(["notepad", "cmd /c echo BC-TEST"]);
        Assert.Equal("v1:dd606b024c328553,ef8ee5d78919e240", stored);
        Assert.True(RunMru.TryParseSnapshot(stored, out var fingerprints));
        Assert.Equal(["dd606b024c328553", "ef8ee5d78919e240"], fingerprints);

        Assert.Equal("v1:", RunMru.FormatSnapshot([]));
        Assert.True(RunMru.TryParseSnapshot("v1:", out var empty));
        Assert.Empty(empty);

        Assert.False(RunMru.TryParseSnapshot(null, out _));
        Assert.False(RunMru.TryParseSnapshot(string.Empty, out _)); // switched off
        Assert.False(RunMru.TryParseSnapshot("v0:dd606b024c328553", out _));
    }

    [Fact]
    public void PlanCaptures_ImportsFirst_ThenOnlyRuns()
    {
        var newest = TestData.Now;
        string[] list = ["BC-TEST c", "BC-TEST b", "BC-TEST a"];

        var first = RunMru.PlanCaptures(null, list, newest);
        Assert.Equal(["BC-TEST a", "BC-TEST b", "BC-TEST c"], first.Select(TextOf));
        Assert.Equal([newest.AddSeconds(-2), newest.AddSeconds(-1), newest], first.Select(c => c.CapturedAtUtc));
        Assert.All(first, c => Assert.Equal(ClipOrigin.RunDialogHistory, c.Origin));
        Assert.All(first, c => Assert.Equal(RunMru.Source, c.Source));

        var snapshot = list.Select(RunMru.Fingerprint).ToArray();
        string[] now = ["BC-TEST e", "BC-TEST d", "BC-TEST c", "BC-TEST b"];
        var runs = RunMru.PlanCaptures(snapshot, now, newest);
        Assert.Equal(["BC-TEST d", "BC-TEST e"], runs.Select(TextOf));
        Assert.Equal([newest.AddMilliseconds(-1), newest], runs.Select(c => c.CapturedAtUtc));
        Assert.All(runs, c => Assert.Equal(ClipOrigin.RunDialog, c.Origin));

        Assert.Empty(RunMru.PlanCaptures(snapshot, list, newest));
    }

    [Fact]
    public void CreateCapture_IsPlainText()
    {
        var capture = RunMru.CreateCapture("cmd /c echo BC-TEST", TestData.Now, observedRun: true);
        Assert.Equal([ClipFormatNames.UnicodeText], capture.Formats.Select(f => f.Name));
        Assert.Equal("cmd /c echo BC-TEST", TextOf(capture));
        Assert.Equal("Win+R", capture.Source!.DisplayName);
        Assert.Null(capture.Source.ExecutablePath);
        Assert.Throws<ArgumentException>(() => RunMru.CreateCapture("  ", TestData.Now, observedRun: false));
    }

    private static string Command(char letter) => $"BC-TEST {letter}";

    internal static string TextOf(ClipCapture capture) => UnicodeTextCodec.Decode(capture.Formats.Single(f => f.Name == ClipFormatNames.UnicodeText).Data);
}

public sealed class RunHistoryStoreTests : IDisposable
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly ClipStore store;

    public RunHistoryStoreTests()
    {
        store = temp.OpenStore();
    }

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Run_SetsRunTime_AndJoinsTheRunFilter()
    {
        var copy = Add(TestData.Text("BC-TEST copied"), bump: true);
        var run = Add(RunMru.CreateCapture("BC-TEST cmd", TestData.Now.AddMinutes(1), observedRun: true), bump: true);

        Assert.Null(copy.LastRunUtc);
        Assert.False(copy.HasRunHistory);
        Assert.Equal(TestData.Now.AddMinutes(1), run.LastRunUtc);
        Assert.Equal(ClipOrigin.RunDialog, run.Origin);
        Assert.Equal("Win+R", run.SourceAppName);
        Assert.Equal([run.Id], store.Query(new ClipQuery { Filter = ClipFilter.Run }).Select(e => e.Id));
    }

    [Fact]
    public void Import_MarksAnExistingCopy_WithoutReordering()
    {
        var copy = Add(TestData.Text("BC-TEST notepad"), bump: true);
        var other = Add(TestData.Text("BC-TEST other", TestData.Now.AddMinutes(1)), bump: true);
        var imported = Add(RunMru.CreateCapture("BC-TEST notepad", TestData.Now.AddMinutes(2), observedRun: false), bump: false);

        Assert.Equal(copy.Id, imported.Id);
        Assert.Equal(TestData.Now, imported.LastUsedUtc);
        Assert.Equal(TestData.Now.AddMinutes(2), imported.LastRunUtc);
        Assert.Equal(ClipOrigin.Captured, imported.Origin);
        Assert.Equal([other.Id, copy.Id], store.Query(new ClipQuery { PinnedFirst = false }).Select(e => e.Id));
        Assert.Equal([copy.Id], store.Query(new ClipQuery { Filter = ClipFilter.Run }).Select(e => e.Id));
    }

    [Fact]
    public void Run_BumpsAnExistingCopy()
    {
        var copy = Add(TestData.Text("BC-TEST calc"), bump: true);
        var run = Add(RunMru.CreateCapture("BC-TEST calc", TestData.Now.AddMinutes(5), observedRun: true), bump: true);

        Assert.Equal(copy.Id, run.Id);
        Assert.Equal(TestData.Now.AddMinutes(5), run.LastUsedUtc);
        Assert.Equal(TestData.Now.AddMinutes(5), run.LastRunUtc);
        Assert.Equal(2, run.UseCount);
    }

    [Fact]
    public void RunTime_NeverMovesBack_AndSurvivesCopies()
    {
        var run = Add(RunMru.CreateCapture("BC-TEST regedit", TestData.Now.AddMinutes(5), observedRun: true), bump: true);
        var reimported = Add(RunMru.CreateCapture("BC-TEST regedit", TestData.Now, observedRun: false), bump: false);
        var copied = Add(TestData.Text("BC-TEST regedit", TestData.Now.AddMinutes(9)), bump: true);

        Assert.Equal(run.Id, copied.Id);
        Assert.Equal(TestData.Now.AddMinutes(5), reimported.LastRunUtc);
        Assert.Equal(TestData.Now.AddMinutes(5), copied.LastRunUtc);
        Assert.Equal(TestData.Now.AddMinutes(9), copied.LastUsedUtc);
    }

    [Fact]
    public void Tombstones_StopImports_NotNewRuns()
    {
        var run = Add(RunMru.CreateCapture("BC-TEST gone", TestData.Now, observedRun: true), bump: true);
        Assert.True(store.Delete(run.Id, TestData.Now.AddMinutes(1)));

        var import = RunMru.CreateCapture("BC-TEST gone", TestData.Now, observedRun: false);
        Assert.Null(store.Upsert(import, ContentClassifier.Classify(import)!, null, bumpIfExists: false));

        var again = Add(RunMru.CreateCapture("BC-TEST gone", TestData.Now.AddMinutes(2), observedRun: true), bump: true);
        Assert.Equal(TestData.Now.AddMinutes(2), again.LastRunUtc);
    }

    private ClipEntry Add(ClipCapture capture, bool bump) =>
        store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: bump)!.Entry;
}

public sealed class RunHistoryServiceTests : IAsyncLifetime
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private CaptureRules rules = new() { Retention = RetentionPolicy.Unlimited };
    private ClipHistoryService history = null!;

    public ValueTask InitializeAsync()
    {
        var store = temp.OpenStore();
        history = new ClipHistoryService(store, null, () => rules);
        history.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await history.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public async Task Pause_SkipsRuns_IgnoredSkipsBoth()
    {
        rules = rules with { IsPaused = true };
        Assert.Null(await history.AddAsync(RunMru.CreateCapture("BC-TEST paused run", TestData.Now, observedRun: true)));
        Assert.Equal(1, await history.ImportAsync([RunMru.CreateCapture("BC-TEST remembered", TestData.Now, observedRun: false)]));

        rules = rules with { IsPaused = false, IgnoredProcessNames = new HashSet<string>(["Win+R"], StringComparer.OrdinalIgnoreCase) };
        Assert.Null(await history.AddAsync(RunMru.CreateCapture("BC-TEST ignored run", TestData.Now, observedRun: true)));
        Assert.Equal(0, await history.ImportAsync([RunMru.CreateCapture("BC-TEST ignored import", TestData.Now, observedRun: false)]));
    }

    [Fact]
    public async Task ForgottenCommand_IsKeptOut()
    {
        var run = (await history.AddAsync(RunMru.CreateCapture("BC-TEST secret", TestData.Now, observedRun: true)))!;
        Assert.NotNull(await history.ForgetAsync(run.Id));

        Assert.Equal(0, await history.ImportAsync([RunMru.CreateCapture("BC-TEST secret", TestData.Now.AddMinutes(1), observedRun: false)]));
        Assert.Equal(0, (await history.GetForgottenAsync()).Single().BlockedCount);
        Assert.Null(await history.AddAsync(RunMru.CreateCapture("BC-TEST secret", TestData.Now.AddMinutes(2), observedRun: true)));
        Assert.Equal(1, (await history.GetForgottenAsync()).Single().BlockedCount);
    }

    [Fact]
    public async Task CommandLine_ListsRuns()
    {
        await history.AddAsync(TestData.Text("BC-TEST unrelated"));
        var imported = (await history.AddAsync(RunMru.CreateCapture("BC-TEST imported", TestData.Now.AddMinutes(1), observedRun: false)))!;
        var ran = (await history.AddAsync(RunMru.CreateCapture("BC-TEST ran", TestData.Now.AddMinutes(2), observedRun: true)))!;
        var processor = new CliCommandProcessor(history, new NoClipboard(), new NoExporter(), () => new AppSettings(), () => null, "9.9.9");

        foreach (var filter in new[] { "run", "runs" })
        {
            var response = await processor.ExecuteAsync(new CliRequest { Command = CliCommands.List, Filter = filter }, TestContext.Current.CancellationToken);
            Assert.Equal([ran.Id, imported.Id], response.Items!.Select(i => i.Id));
            Assert.Equal(["run", "run-history"], response.Items!.Select(i => i.Origin));
            Assert.Equal([TestData.Now.AddMinutes(2), TestData.Now.AddMinutes(1)], response.Items!.Select(i => i.LastRun!.Value));
        }

        var all = await processor.ExecuteAsync(new CliRequest { Command = CliCommands.List }, TestContext.Current.CancellationToken);
        Assert.Null(all.Items!.Single(i => i.Preview == "BC-TEST unrelated").LastRun);
        Assert.Contains("\"lastRun\"", CliJson.Serialize(all), StringComparison.Ordinal);
        Assert.Equal("run", CliArguments.Parse(["list", "-f", "Run"], TestData.Now).Request!.Filter);
    }

    private sealed class NoClipboard : IClipboardWriter
    {
        public Task WriteAsync(IReadOnlyList<ClipFormatData> formats) => throw new InvalidOperationException("No clipboard in this test.");
    }

    private sealed class NoExporter : IImageExporter
    {
        public Task<byte[]?> ToPngAsync(IReadOnlyList<ClipFormatData> formats, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }
}
