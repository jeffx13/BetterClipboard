using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Shells;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class PsReadLineHistoryTests
{
    [Fact]
    public void ParseRecords_SplitsAtEveryLineBreakKind()
    {
        Assert.Equal(["BC-TEST a", "BC-TEST b", "BC-TEST c", "BC-TEST d"],
            PsReadLineHistory.ParseRecords("BC-TEST a\r\nBC-TEST b\nBC-TEST c\rBC-TEST d\r\n"));
    }

    [Fact]
    public void ParseRecords_JoinsBacktickContinuations()
    {
        var records = PsReadLineHistory.ParseRecords("BC-TEST before\r\nif ($true) {`\n'BC-TEST-3'`\n}\r\nBC-TEST after\r\n");
        Assert.Equal(["BC-TEST before", "if ($true) {\n'BC-TEST-3'\n}", "BC-TEST after"], records);
    }

    [Fact]
    public void ParseRecords_DropsAnUnfinishedContinuation()
    {
        Assert.Equal(["BC-TEST done"], PsReadLineHistory.ParseRecords("BC-TEST done\r\nBC-TEST half`\n"));
        Assert.Equal(["BC-TEST done"], PsReadLineHistory.ParseRecords("BC-TEST done\r\nBC-TEST half`"));
    }

    [Fact]
    public void ParseRecords_SkipsBlankRecordsAndReadsAnUnterminatedLastLine()
    {
        Assert.Equal(["BC-TEST a", "BC-TEST b"], PsReadLineHistory.ParseRecords("\r\nBC-TEST a\r\n   \r\n\r\nBC-TEST b"));
        Assert.Empty(PsReadLineHistory.ParseRecords(string.Empty));
    }

    [Fact]
    public void Decode_SkipsTheBomAndReplacesInvalidBytes()
    {
        Assert.Equal("BC-TEST ü", PsReadLineHistory.Decode([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("BC-TEST ü")]));
        Assert.Equal("BC-TEST �", PsReadLineHistory.Decode([.. Encoding.UTF8.GetBytes("BC-TEST "), 0xC3]));
    }

    [Fact]
    public void NewestFirst_ListsEachCommandOnceAtItsNewestPlace()
    {
        var result = PsReadLineHistory.NewestFirst(["BC-TEST a", "BC-TEST b", "BC-TEST a", "BC-TEST c", "BC-TEST b"]);
        Assert.Equal([("BC-TEST b", 2), ("BC-TEST c", 1), ("BC-TEST a", 2)], result);
    }

    [Fact]
    public void SourceName_NamesTheHost()
    {
        Assert.Equal("PowerShell", PsReadLineHistory.SourceName("ConsoleHost_history.txt"));
        Assert.Equal("PowerShell in VS Code", PsReadLineHistory.SourceName("Visual Studio Code Host_history.txt"));
        Assert.Equal("PowerShell (Other Host)", PsReadLineHistory.SourceName("Other Host_history.txt"));
    }
}

public sealed class ShellCommandTests
{
    [Fact]
    public void ClipboardText_UsesCrlf_AndTheKeysFollowIt()
    {
        var command = new ShellCommand(ShellKind.PowerShell, "if (1) {\n'BC-TEST'\r}\r\nx", 2, null, "PowerShell");
        Assert.Equal("if (1) {\r\n'BC-TEST'\r\n}\r\nx", command.ClipboardText);
        Assert.Equal(ContentHasher.ForText(command.ClipboardText), command.ContentHash);
        Assert.Equal(ForgetFingerprint.ForText(command.ClipboardText), command.Fingerprint);
        Assert.Equal(ContentClassifier.Classify(TestData.Text(command.ClipboardText))!.ContentHash, command.ContentHash);
        Assert.Same("BC-TEST one line", ShellCommand.ToClipboardText("BC-TEST one line"));
    }

    [Fact]
    public void Constructor_RefusesBlankTextAndZeroCount()
    {
        Assert.ThrowsAny<ArgumentException>(() => new ShellCommand(ShellKind.Cmd, "  ", 1, null, "Command Prompt"));
        Assert.ThrowsAny<ArgumentException>(() => new ShellCommand(ShellKind.Cmd, "BC-TEST", 1, null, " "));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShellCommand(ShellKind.Cmd, "BC-TEST", 0, null, "Command Prompt"));
    }
}

public sealed class CmdHistoryTests
{
    private static readonly DateTimeOffset Now = TestData.Now;

    [Theory]
    [InlineData("a|b", "a|b", "")]               // nothing typed (or the same command again: conhost stores it once)
    [InlineData("a|b", "a|b|c", "c")]            // a new command
    [InlineData("a|b|c", "b|c|d", "d")]          // full: the oldest fell off the front
    [InlineData("a|b", "a|b|a", "a")]            // an older command typed again is appended again
    [InlineData("a|b|c", "b|c|a", "a")]          // HistoryNoDup: moved to the end
    [InlineData("a|b", "", "")]                  // cleared (Alt+F7)
    [InlineData("a|b", "c", "c")]                // cleared, then a new command
    [InlineData("a|b", "a", "a")]                // cleared, then an older one again
    [InlineData("", "a|b", "a|b")]               // an empty history before
    [InlineData("a|b|c", "a|x|y", "x|y")]        // nothing explains it: only what was not there before
    public void NewSince_FindsWhatWasTyped(string previous, string current, string expected)
    {
        static string[] Split(string s) => s.Length == 0 ? [] : s.Split('|');
        Assert.Equal(Split(expected), CmdHistory.NewSince(Split(previous), Split(current)));
    }

    [Fact]
    public void Remember_CountsOnlyWhatWasTypedAgain()
    {
        IReadOnlyList<KeptCommand> kept = [new("BC-TEST a", 3, Now.AddHours(-1))];
        var first = CmdHistory.Remember(kept, ["BC-TEST a", "BC-TEST b"], typedAgain: false, Now);
        Assert.Equal([new KeptCommand("BC-TEST b", 1, Now), new KeptCommand("BC-TEST a", 3, Now.AddHours(-1))], first);

        var again = CmdHistory.Remember(first, ["BC-TEST a", "BC-TEST c"], typedAgain: true, Now.AddMinutes(1));
        Assert.Equal(
            [new KeptCommand("BC-TEST c", 1, Now.AddMinutes(1)), new KeptCommand("BC-TEST a", 4, Now.AddMinutes(1).AddMilliseconds(-1)), new KeptCommand("BC-TEST b", 1, Now)],
            again);
    }

    [Fact]
    public void Remember_AWindowSeenFirst_KeepsItsOrderAgainstWhatIsKept()
    {
        string[] window = ["BC-TEST 1", "BC-TEST 2", "BC-TEST 3", "BC-TEST 4", "BC-TEST 5", "BC-TEST 6"];
        var seenAt = Now.AddHours(-1);
        var trimmed = CmdHistory.Remember([], window[4..], typedAgain: true, seenAt);
        Assert.Equal(["BC-TEST 6", "BC-TEST 5"], trimmed.Select(k => k.Text));

        // The ones not kept come in below the kept ones, in the window's order, each counted once.
        var unlimited = CmdHistory.Remember(trimmed, window, typedAgain: false, Now);
        Assert.Equal(["BC-TEST 6", "BC-TEST 5", "BC-TEST 4", "BC-TEST 3", "BC-TEST 2", "BC-TEST 1"], unlimited.Select(k => k.Text));
        Assert.All(unlimited, k => Assert.Equal(1, k.Count));
        Assert.Equal(trimmed[1].LastSeen.AddMilliseconds(-1), unlimited[2].LastSeen);

        // A command typed while the window was not read comes first: it is the window's newest.
        Assert.Equal(
            [new KeptCommand("BC-TEST 7", 1, Now), trimmed[0]],
            CmdHistory.Remember(trimmed, [.. window, "BC-TEST 7"], typedAgain: false, Now).Take(2));

        // After Delete stored, a command typed since stays above the window's older ones.
        IReadOnlyList<KeptCommand> sinceDelete = [new("BC-TEST 7", 1, seenAt.AddMinutes(5))];
        Assert.Equal(
            ["BC-TEST 7", "BC-TEST 6", "BC-TEST 5", "BC-TEST 4", "BC-TEST 3", "BC-TEST 2", "BC-TEST 1"],
            CmdHistory.Remember(sinceDelete, [.. window, "BC-TEST 7"], typedAgain: false, Now).Select(k => k.Text));
    }

    [Fact]
    public void ReaderMemory_FingerprintsCompareAndRoundTrip()
    {
        Assert.Equal("cec5334840dcf924", CmdHistory.Fingerprint("BC-TEST a"));
        Assert.Equal("1bf64bb91de7fb85", CmdHistory.Fingerprint("BC-TEST שלום\tx"));
        Assert.NotEqual(CmdHistory.Fingerprint("BC-TEST a"), CmdHistory.Fingerprint("bc-test a"));

        static List<string> Prints(params string[] commands) => commands.Select(CmdHistory.Fingerprint).ToList();
        Assert.Equal(["BC-TEST c"], CmdHistory.NewSinceRead(Prints("BC-TEST a", "BC-TEST b"), ["BC-TEST a", "BC-TEST b", "BC-TEST c"]));
        Assert.Equal(["BC-TEST c"], CmdHistory.NewSinceRead(Prints("BC-TEST a", "BC-TEST b"), ["BC-TEST b", "BC-TEST c"]));
        Assert.Empty(CmdHistory.NewSinceRead(Prints("BC-TEST a", "BC-TEST b"), ["BC-TEST a", "BC-TEST b"]));
        Assert.Equal(["BC-TEST a"], CmdHistory.NewSinceRead(Prints("BC-TEST a", "BC-TEST b"), ["BC-TEST a", "BC-TEST b", "BC-TEST a"]));

        var memory = new Dictionary<(uint ProcessId, long StartTicks), IReadOnlyList<string>>
        {
            [(4321, 638_000_000_000_000_000)] = Prints("BC-TEST a", "BC-TEST b"),
            [(12, 638_000_000_000_000_001)] = [],
        };
        var text = CmdHistory.FormatWindows(memory);
        Assert.StartsWith("12\t638000000000000001\t\n4321\t", text, StringComparison.Ordinal);
        var read = CmdHistory.ParseWindows(text);
        Assert.Equal(2, read.Count);
        Assert.Equal(memory[(4321, 638_000_000_000_000_000)], read[(4321, 638_000_000_000_000_000)]);
        Assert.Empty(read[(12, 638_000_000_000_000_001)]);

        // A process id that is no number, a fingerprint that is none, a window given twice: each loses only its line.
        var damaged = "x\t1\t\n7\t8\tnot-a-print\n9\t10\t" + CmdHistory.Fingerprint("BC-TEST a") + "\n9\t10\t\n";
        var survived = CmdHistory.ParseWindows(damaged);
        Assert.Equal([(9u, 10L)], survived.Keys);
        Assert.Single(survived[(9, 10)]);
        Assert.Empty(CmdHistory.ParseWindows(null));
        Assert.Empty(CmdHistory.ParseWindows(string.Empty));
    }

    [Fact]
    public void Remember_KeepsEveryOneLineCommand()
    {
        var kept = CmdHistory.Remember([], ["  ", "BC-TEST x\ny", new string('x', CmdHistory.MaxCommandLength + 1), "BC-TEST ok"], typedAgain: true, Now);
        Assert.Equal(["BC-TEST ok"], kept.Select(k => k.Text));

        var many = Enumerable.Range(0, 1005).Select(i => $"BC-TEST {i}").ToList();
        var all = CmdHistory.Remember([], many, typedAgain: true, Now);
        Assert.Equal(1005, all.Count);
        Assert.Equal("BC-TEST 1004", all[0].Text);
        Assert.Equal(1005, CmdHistory.ParseKept(CmdHistory.FormatKept(all)).Count);
    }

    [Fact]
    public void KeptList_RoundTripsAndToleratesDamage()
    {
        IReadOnlyList<KeptCommand> kept = [new("BC-TEST a\tb", 2, Now), new("BC-TEST c", 1, Now.AddDays(-1))];
        Assert.Equal(kept, CmdHistory.ParseKept(CmdHistory.FormatKept(kept)));

        var damaged = "junk\nx\t1\tBC-TEST bad ticks\n" + CmdHistory.FormatKept(kept) + "1\t0\tBC-TEST zero count\n";
        Assert.Equal(kept, CmdHistory.ParseKept(damaged));
        Assert.Empty(CmdHistory.ParseKept(null));
        Assert.Empty(CmdHistory.ParseKept(string.Empty));
    }
}

public sealed class ShellTabTests
{
    [Fact]
    public void Merge_NewestFirst_PinnedOnTopWhenAsked()
    {
        var older = Entry(1, "BC-TEST kept old", TestData.Now.AddHours(-2));
        var pinned = Entry(2, "BC-TEST kept pinned", TestData.Now.AddHours(-3), pinned: true);
        var newer = Entry(3, "BC-TEST kept new", TestData.Now);
        var live = new[] { CmdCommand("BC-TEST live 1", TestData.Now.AddMinutes(-1)), CmdCommand("BC-TEST live 2", TestData.Now.AddHours(-2.5)) };

        var rows = ShellTab.Merge([older, pinned, newer], live, [], new HashSet<string>(), pinnedFirst: true);
        Assert.Equal(["#2", "#3", "BC-TEST live 1", "#1", "BC-TEST live 2"], Describe(rows));
        Assert.Equal(TestData.Now.AddHours(-2), rows[3].Time);

        var unpinnedOrder = ShellTab.Merge([older, pinned, newer], live, [], new HashSet<string>(), pinnedFirst: false);
        Assert.Equal(["#3", "BC-TEST live 1", "#1", "BC-TEST live 2", "#2"], Describe(unpinnedOrder));
    }

    [Fact]
    public void Merge_Cmd_AKeptCommandTypedAgain_TakesItsNewerTime()
    {
        var kept = Entry(1, "BC-TEST dir", TestData.Now.AddDays(-3));
        var live = new[] { CmdCommand("BC-TEST cls", TestData.Now.AddMinutes(-1)), CmdCommand("BC-TEST dir", TestData.Now.AddMinutes(-2)), CmdCommand("BC-TEST ver", TestData.Now.AddHours(-1)) };

        var rows = ShellTab.Merge([kept], live, [], new HashSet<string>(), pinnedFirst: true);
        Assert.Equal(["BC-TEST cls", "#1", "BC-TEST ver"], Describe(rows));
        Assert.Equal(TestData.Now.AddMinutes(-2), rows[1].Time);
    }

    [Fact]
    public void Merge_PowerShell_KeptCommandsAtTheirPlace()
    {
        var keptLongAgo = Entry(1, "BC-TEST git status", TestData.Now.AddDays(-7));
        var usedJustNow = Entry(2, "BC-TEST dotnet test", TestData.Now);
        var live = new[] { Command("BC-TEST cd src"), Command("BC-TEST git status"), Command("BC-TEST dotnet test"), Command("BC-TEST ls") };

        var rows = ShellTab.Merge([keptLongAgo, usedJustNow], live, [], new HashSet<string>(), pinnedFirst: true, newestTypedUtc: TestData.Now.AddMinutes(-5));
        Assert.Equal(["#2", "BC-TEST cd src", "#1", "BC-TEST ls"], Describe(rows));
        Assert.Equal(TestData.Now.AddDays(-7), rows[2].Time);
        Assert.Null(rows[1].Time);

        // A command typed after the use: the kept card waits at its command's place in PowerShell's history.
        var typedSince = ShellTab.Merge([keptLongAgo, usedJustNow], live, [], new HashSet<string>(), pinnedFirst: true, newestTypedUtc: TestData.Now.AddMinutes(1));
        Assert.Equal(["BC-TEST cd src", "#1", "#2", "BC-TEST ls"], Describe(typedSince));
    }

    [Fact]
    public void Merge_ShowsEveryCommand()
    {
        // Command Prompt commands: they carry the times the merge places stored entries among (PowerShell's carry none).
        var live = Enumerable.Range(0, 3000)
            .Select(i => new ShellCommand(ShellKind.Cmd, $"BC-TEST {i}", 1, TestData.Now.AddMinutes(-i), ShellSources.CmdName))
            .ToList();
        var stored = new[] { Entry(1, "BC-TEST kept", TestData.Now.AddMinutes(-2500.5)), Entry(2, "BC-TEST old", TestData.Now.AddDays(-30)) };

        var rows = ShellTab.Merge(stored, live, [], new HashSet<string>(), pinnedFirst: false);
        Assert.Equal(3002, rows.Count);
        Assert.Equal(3000, rows.Count(r => r.Item is not null));

        // Each stored entry where its time falls: past the old cap of 500 commands, and after every command.
        Assert.Equal(2501, rows.ToList().FindIndex(r => r.Entry?.Id == 1));
        Assert.Equal(3001, rows.ToList().FindIndex(r => r.Entry?.Id == 2));
    }

    [Fact]
    public void Merge_DropsStoredForgottenAndRepeatedCommands()
    {
        var stored = Entry(1, "BC-TEST kept", TestData.Now);
        var forgotten = Command("BC-TEST forgotten");
        var live = new[] { Command("BC-TEST kept"), forgotten, Command("BC-TEST shown"), Command("BC-TEST shown") };

        var rows = ShellTab.Merge([stored], live, [], new HashSet<string> { forgotten.Fingerprint }, pinnedFirst: false);
        Assert.Equal([1L], rows.Where(r => r.Entry is not null).Select(r => r.Entry!.Id));
        Assert.Equal(["BC-TEST shown"], rows.Where(r => r.Item is not null).Select(r => r.Item!.Text));
    }

    [Fact]
    public void Hide_LastsUntilTypedAgain()
    {
        var twice = Command("BC-TEST hidden", count: 2);
        var hidden = ShellTab.Hide([], twice.ContentHash, twice.Count);
        Assert.Empty(ShellTab.Merge([], [twice], hidden, new HashSet<string>(), false));

        var thrice = Command("BC-TEST hidden", count: 3);
        Assert.Single(ShellTab.Merge([], [thrice], hidden, new HashSet<string>(), false));
    }

    [Fact]
    public void Hidden_RoundTripsNewestFirst()
    {
        IReadOnlyList<HiddenCommand> hidden = [];
        for (int i = 0; i < 1003; i++)
        {
            hidden = ShellTab.Hide(hidden, $"hash{i}", i + 1);
        }

        Assert.Equal(1003, hidden.Count);
        Assert.Equal(new HiddenCommand("hash1002", 1003), hidden[0]);
        Assert.Equal(hidden, ShellTab.ParseHidden(ShellTab.FormatHidden(hidden)));

        // Hiding a hash again moves it to the front with the new count.
        var again = ShellTab.Hide(hidden, "hash5", 99);
        Assert.Equal(new HiddenCommand("hash5", 99), again[0]);
        Assert.Single(again, h => h.ContentHash == "hash5");

        Assert.Equal([new HiddenCommand("ok", 2)], ShellTab.ParseHidden("x\tbad\n0\tzero\n\tnohash\n2\tok\n"));
        Assert.Equal("pwsh.hidden", ShellTab.HiddenStateName(ShellKind.PowerShell));
        Assert.Equal("cmd.hidden", ShellTab.HiddenStateName(ShellKind.Cmd));
    }

    private static ClipEntry Entry(long id, string text, DateTimeOffset lastUsed, bool pinned = false) => new()
    {
        Id = id,
        Kind = ClipKind.Text,
        Preview = text,
        ContentHash = ContentHasher.ForText(text),
        CreatedUtc = lastUsed,
        LastUsedUtc = lastUsed,
        UseCount = 1,
        IsPinned = pinned,
        Origin = ClipOrigin.PowerShell,
    };

    private static ShellCommand Command(string text, int count = 1) => new(ShellKind.PowerShell, text, count, null, "PowerShell");

    private static ShellCommand CmdCommand(string text, DateTimeOffset seen) => new(ShellKind.Cmd, text, 1, seen, "Command Prompt");

    private static List<string> Describe(IEnumerable<MergedTabRow<ShellCommand>> rows) =>
        rows.Select(r => r.Entry is { } entry ? $"#{entry.Id}" : r.Item!.Text).ToList();
}

public sealed class InteractiveConsolesTests
{
    [Fact]
    public void IsInteractive_DecidesByTheFirstNonShellAncestor()
    {
        var processes = new Dictionary<uint, (string Name, uint Parent)>
        {
            [4] = ("explorer.exe", 2),
            [10] = ("cmd.exe", 4),                // Win+R
            [20] = ("WindowsTerminal.exe", 4),
            [21] = ("pwsh.exe", 20),
            [22] = ("cmd.exe", 21),               // cmd typed in a pwsh tab
            [30] = ("node.exe", 4),
            [31] = ("cmd.exe", 30),               // a tool's cmd
            [32] = ("pwsh.exe", 30),
            [33] = ("cmd.exe", 32),               // a tool's cmd through PowerShell
            [40] = ("cmd.exe", 999),              // parent exited
            [50] = ("cmd.exe", 51),
            [51] = ("cmd.exe", 50),               // a cycle through reused ids
            [60] = ("Code.exe", 4),
            [61] = ("cmd.exe", 60),               // VS Code's terminal
        };

        Assert.True(InteractiveConsoles.IsInteractive(10, processes));
        Assert.True(InteractiveConsoles.IsInteractive(22, processes));
        Assert.False(InteractiveConsoles.IsInteractive(31, processes));
        Assert.False(InteractiveConsoles.IsInteractive(33, processes));
        Assert.True(InteractiveConsoles.IsInteractive(40, processes));
        Assert.True(InteractiveConsoles.IsInteractive(50, processes));
        Assert.True(InteractiveConsoles.IsInteractive(61, processes));
        Assert.False(InteractiveConsoles.IsInteractive(12345, processes));
    }
}

public sealed class ShellStoreTests : IDisposable
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly ClipStore store;

    public ShellStoreTests()
    {
        store = temp.OpenStore();
    }

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Filters_ReturnTheirKeptCommands()
    {
        var copied = Add(TestData.Text("BC-TEST copied"));
        var pwsh = Add(Keep("BC-TEST pwsh", ShellKind.PowerShell));
        var cmd = Add(Keep("BC-TEST cmd", ShellKind.Cmd));
        var bumped = Add(TestData.Text("BC-TEST copied first, kept later"));
        Add(Keep("BC-TEST copied first, kept later", ShellKind.PowerShell));

        Assert.Equal([bumped.Id, pwsh.Id], store.Query(new ClipQuery { Filter = ClipFilter.PowerShell, PinnedFirst = false }).Select(e => e.Id));
        Assert.Equal([cmd.Id], store.Query(new ClipQuery { Filter = ClipFilter.Cmd }).Select(e => e.Id));
        Assert.Equal(ClipOrigin.Captured, store.GetEntry(bumped.Id)!.Origin);
        Assert.Equal(ShellSources.PowerShellName, store.GetEntry(bumped.Id)!.SourceAppName);
        Assert.DoesNotContain(copied.Id, store.Query(new ClipQuery { Filter = ClipFilter.PowerShell }).Select(e => e.Id));
    }

    [Fact]
    public void Keep_LiftsATombstone()
    {
        var entry = Add(TestData.Text("BC-TEST deleted"));
        Assert.True(store.Delete(entry.Id, TestData.Now));
        Assert.Null(store.Upsert(TestData.Text("BC-TEST deleted", origin: ClipOrigin.WindowsHistory), Classify("BC-TEST deleted"), null, bumpIfExists: false));
        Assert.NotNull(store.Upsert(Keep("BC-TEST deleted", ShellKind.Cmd), Classify("BC-TEST deleted"), null, bumpIfExists: true));
    }

    [Fact]
    public void ForgetText_ListsAndDeletesLookAlikes()
    {
        var a = Add(TestData.Text("BC-TEST secret\r\n"));
        var b = Add(TestData.Text("  BC-TEST secret"));
        var other = Add(TestData.Text("BC-TEST secret 2"));

        var result = store.ForgetText("BC-TEST secret", "PowerShell", TestData.Now);
        Assert.Equal([a.Id, b.Id], result.RemovedIds.Order());
        Assert.Equal(new ForgottenItem(result.Item.Id, ClipKind.Text, 14, null, null, null, "PowerShell", TestData.Now, 0, null), result.Item);
        Assert.NotNull(store.GetEntry(other.Id));
        Assert.True(store.IsForgotten(ForgetFingerprint.ForText("BC-TEST secret")!));

        var notStored = store.ForgetText("BC-TEST never stored", null, TestData.Now);
        Assert.Empty(notStored.RemovedIds);
        Assert.Equal(2, store.GetForgotten().Count);
        Assert.ThrowsAny<ArgumentException>(() => store.ForgetText("   ", null, TestData.Now));
    }

    private static ClipCapture Keep(string text, ShellKind shell) =>
        TestData.Text(text, origin: ShellSources.OriginOf(shell), source: ShellSources.For(shell));

    private static ClassifiedClip Classify(string text) => ContentClassifier.Classify(TestData.Text(text))!;

    private ClipEntry Add(ClipCapture capture) =>
        store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true)!.Entry;
}

public sealed class ShellServiceTests : IAsyncLifetime
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private CaptureRules rules = new() { Retention = RetentionPolicy.Unlimited };
    private ClipHistoryService service = null!;
    private int forgottenEvents;

    public ValueTask InitializeAsync()
    {
        var store = temp.OpenStore();
        service = new ClipHistoryService(store, new NoImages(), () => rules);
        service.ForgottenChanged += (_, _) => Interlocked.Increment(ref forgottenEvents);
        service.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await service.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public async Task Keep_RespectsPauseAndIgnoredApps()
    {
        var keep = TestData.Text("BC-TEST kept", origin: ClipOrigin.PowerShell, source: ShellSources.For(ShellKind.PowerShell));
        rules = rules with { IsPaused = true };
        Assert.Null(await service.AddAsync(keep));

        rules = rules with { IsPaused = false, IgnoredProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "powershell" } };
        Assert.Null(await service.AddAsync(keep));

        rules = rules with { IgnoredProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) };
        Assert.NotNull(await service.AddAsync(keep));
    }

    [Fact]
    public async Task ForgetText_KeepsCopiesOut()
    {
        await service.ForgetTextAsync("BC-TEST forgotten command", "Command Prompt");
        Assert.Equal(1, Volatile.Read(ref forgottenEvents));
        Assert.Null(await service.AddAsync(TestData.Text("BC-TEST forgotten command\r\n")));
    }

    private sealed class NoImages : IImageAnalyzer
    {
        public Task<ImageAnalysis?> AnalyzeAsync(ClipCapture capture, CancellationToken cancellationToken) =>
            Task.FromResult<ImageAnalysis?>(null);
    }
}
