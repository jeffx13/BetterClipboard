using System.Diagnostics;
using BetterClipboard.Core.Integrations;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Integrations;
using BetterClipboard.Windows.Shell;
using Microsoft.Win32;

namespace BetterClipboard.Windows.Tests;

/// <summary>
/// A list of its own below HKCU, never the real one. Its parent key is its own, too, because the watch of a missing list looks
/// there.
/// </summary>
internal sealed class ScratchRunMru : IDisposable
{
    public const int Capacity = 26;

    public const string RootPath = @"Software\BetterClipboard-Tests";

    private readonly string parentPath = $@"{RootPath}\{Guid.NewGuid():N}";

    public ScratchRunMru()
    {
        KeyPath = $@"{parentPath}\RunMRU";
        Registry.CurrentUser.CreateSubKey(parentPath, writable: true).Dispose();
    }

    public string KeyPath { get; }

    public void Write(params string[] commands)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
        var letters = string.Empty;
        for (int i = 0; i < commands.Length; i++)
        {
            var letter = ((char)('a' + i)).ToString();
            key.SetValue(letter, commands[i] + @"\1");
            letters += letter;
        }

        key.SetValue("MRUList", letters);
    }

    public void Run(string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
        var order = key.GetValue("MRUList") as string ?? string.Empty;
        int index = order.ToList().FindIndex(l => string.Equals(key.GetValue(l.ToString()) as string, command + @"\1", StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            order = order[index] + order.Remove(index, 1);
        }
        else
        {
            char letter = order.Length < ScratchRunMru.Capacity ? Enumerable.Range('a', 26).Select(c => (char)c).First(c => !order.Contains(c)) : order[^1];
            key.SetValue(letter.ToString(), command + @"\1");
            order = letter + (order.Length < ScratchRunMru.Capacity ? order : order[..^1]);
        }

        key.SetValue("MRUList", order);
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(parentPath, throwOnMissingSubKey: false);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(RootPath, writable: false);
            if (root is { SubKeyCount: 0, ValueCount: 0 })
            {
                Registry.CurrentUser.DeleteSubKey(RootPath, throwOnMissingSubKey: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Another test created a key under it meanwhile; the last one out removes it.
        }
    }
}

public sealed class RunMruReaderTests : IDisposable
{
    private readonly ScratchRunMru scratch = new();

    public void Dispose() => scratch.Dispose();

    [Fact]
    public void MissingKey_ReadsEmpty()
    {
        var state = RunMruReader.Read(scratch.KeyPath);
        Assert.Empty(state.Commands);
        Assert.Null(state.LastWriteUtc);
    }

    [Fact]
    public void Read_ReturnsTheListAndItsTime()
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-2);
        scratch.Write("BC-TEST c", "BC-TEST b", "BC-TEST a");
        scratch.Run("BC-TEST a");

        var state = RunMruReader.Read(scratch.KeyPath);
        Assert.Equal(["BC-TEST a", "BC-TEST c", "BC-TEST b"], state.Commands);
        Assert.InRange(state.LastWriteUtc!.Value, before, DateTimeOffset.UtcNow.AddSeconds(2));
    }

    [Fact]
    public async Task ReadSettled_WaitsForAFreshWrite_Only()
    {
        // Timed from before the write. The margin allows for the key's last-write time being stamped up to one clock tick (15.6
        // ms) early.
        var sinceWrite = Stopwatch.StartNew();
        scratch.Write("BC-TEST settle");
        var state = await RunMruReader.ReadSettledAsync(scratch.KeyPath, TestContext.Current.CancellationToken);
        sinceWrite.Stop();
        Assert.Equal(["BC-TEST settle"], state.Commands);
        Assert.True(sinceWrite.Elapsed >= TimeSpan.FromMilliseconds(120), $"returned {sinceWrite.Elapsed.TotalMilliseconds:0} ms after the write");

        Assert.True(RunMruReader.ReadSettledAsync(scratch.KeyPath, TestContext.Current.CancellationToken).IsCompleted, "A list at rest is read at once.");
    }

    [Fact]
    public async Task Watcher_ReportsCreationAndWrites_UntilDisposed()
    {
        int changes = 0;
        var watcher = new RunMruWatcher(scratch.KeyPath, () => Interlocked.Increment(ref changes));
        await Task.Delay(200, TestContext.Current.CancellationToken); // let the thread arm its first watch
        Assert.Equal(0, Volatile.Read(ref changes));

        scratch.Write("BC-TEST created");
        await Wait.UntilAsync(() => Volatile.Read(ref changes) >= 1);

        int afterCreate = Volatile.Read(ref changes);
        scratch.Run("BC-TEST written");
        await Wait.UntilAsync(() => Volatile.Read(ref changes) > afterCreate);

        watcher.Dispose();
        int afterDispose = Volatile.Read(ref changes);
        scratch.Run("BC-TEST unseen");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(afterDispose, Volatile.Read(ref changes));
    }
}

public sealed class RunHistoryIntegrationTests : IAsyncLifetime
{
    private readonly TempDirectory temp = new();
    private readonly ScratchRunMru scratch = new();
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
        scratch.Dispose();
        temp.Dispose();
    }

    [Fact]
    public async Task FirstActivation_ImportsWhatWindowsRemembers()
    {
        scratch.Write("BC-TEST c", "BC-TEST b", "BC-TEST a");
        await using var integration = new RunHistoryIntegration(history, scratch.KeyPath);
        await integration.SetEnabledAsync(true);

        var runs = await RunsAsync();
        Assert.Equal(["BC-TEST c", "BC-TEST b", "BC-TEST a"], runs.Select(e => e.Preview));
        Assert.All(runs, e => Assert.Equal(ClipOrigin.RunDialogHistory, e.Origin));
        Assert.True(RunMru.TryParseSnapshot(await history.GetStateValueAsync(RunHistoryIntegration.SnapshotStateName), out var snapshot));
        Assert.Equal(3, snapshot.Count);
    }

    [Fact]
    public async Task LiveRuns_AreRecorded_AndReRunsMoveUp()
    {
        scratch.Write("BC-TEST c", "BC-TEST b", "BC-TEST a");
        await using var integration = new RunHistoryIntegration(history, scratch.KeyPath);
        await integration.SetEnabledAsync(true);

        scratch.Run("BC-TEST new");
        await Wait.UntilAsync(() => RunsAsync().Result.FirstOrDefault()?.Preview == "BC-TEST new");
        Assert.Equal(ClipOrigin.RunDialog, (await RunsAsync())[0].Origin);

        scratch.Run("BC-TEST a");
        await Wait.UntilAsync(() => RunsAsync().Result.FirstOrDefault()?.Preview == "BC-TEST a");
        Assert.Equal(["BC-TEST a", "BC-TEST new", "BC-TEST c", "BC-TEST b"], (await RunsAsync()).Select(e => e.Preview));
    }

    [Fact]
    public async Task Restart_FindsRunsMadeMeanwhile()
    {
        scratch.Write("BC-TEST a");
        await using (var first = new RunHistoryIntegration(history, scratch.KeyPath))
        {
            await first.SetEnabledAsync(true);
        }

        scratch.Run("BC-TEST away 1");
        scratch.Run("BC-TEST away 2");
        await using var second = new RunHistoryIntegration(history, scratch.KeyPath);
        await second.SetEnabledAsync(true);

        var runs = await RunsAsync();
        Assert.Equal(["BC-TEST away 2", "BC-TEST away 1", "BC-TEST a"], runs.Select(e => e.Preview));
        Assert.Equal([ClipOrigin.RunDialog, ClipOrigin.RunDialog, ClipOrigin.RunDialogHistory], runs.Select(e => e.Origin));
    }

    [Fact]
    public async Task OffThenOn_StartsOver_WithoutDuplicates()
    {
        scratch.Write("BC-TEST b", "BC-TEST a");
        await using var integration = new RunHistoryIntegration(history, scratch.KeyPath);
        await integration.SetEnabledAsync(true);

        await integration.SetEnabledAsync(false);
        Assert.Equal(string.Empty, await history.GetStateValueAsync(RunHistoryIntegration.SnapshotStateName));

        scratch.Run("BC-TEST while off");
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.Equal(2, (await RunsAsync()).Count);

        await integration.SetEnabledAsync(true);
        var runs = await RunsAsync();
        Assert.Equal(3, runs.Count);
        Assert.Equal(ClipOrigin.RunDialogHistory, runs.Single(e => e.Preview == "BC-TEST while off").Origin);
    }

    [Fact]
    public async Task Paused_RunsAreSkippedForGood()
    {
        rules = rules with { IsPaused = true };
        scratch.Write("BC-TEST remembered");
        await using var integration = new RunHistoryIntegration(history, scratch.KeyPath);
        await integration.SetEnabledAsync(true);
        Assert.Single(await RunsAsync());

        var before = await history.GetStateValueAsync(RunHistoryIntegration.SnapshotStateName);
        scratch.Run("BC-TEST paused");
        await Wait.UntilAsync(() => history.GetStateValueAsync(RunHistoryIntegration.SnapshotStateName).Result != before);

        rules = rules with { IsPaused = false };
        await integration.RescanAsync();
        Assert.Equal(["BC-TEST remembered"], (await RunsAsync()).Select(e => e.Preview));
    }

    [Fact]
    public async Task MissingList_FirstRunIsARun()
    {
        await using var integration = new RunHistoryIntegration(history, scratch.KeyPath);
        await integration.SetEnabledAsync(true);
        Assert.Equal("v1:", await history.GetStateValueAsync(RunHistoryIntegration.SnapshotStateName));

        scratch.Run("BC-TEST first ever");
        await Wait.UntilAsync(() => RunsAsync().Result.Count == 1);
        Assert.Equal(ClipOrigin.RunDialog, (await RunsAsync())[0].Origin);
    }

    [Fact]
    public async Task FullList_KeepsWhatWindowsEvicts()
    {
        scratch.Write(Enumerable.Range(1, ScratchRunMru.Capacity).Select(i => $"BC-TEST {i:00}").Reverse().ToArray());
        await using var integration = new RunHistoryIntegration(history, scratch.KeyPath);
        await integration.SetEnabledAsync(true);
        Assert.Equal(ScratchRunMru.Capacity, (await RunsAsync()).Count);

        scratch.Run("BC-TEST 27");
        scratch.Run("BC-TEST 28");
        await Wait.UntilAsync(() => RunsAsync().Result.Count == ScratchRunMru.Capacity + 2);

        Assert.Equal(ScratchRunMru.Capacity, RunMruReader.Read(scratch.KeyPath).Commands.Count);
        Assert.DoesNotContain("BC-TEST 01", RunMruReader.Read(scratch.KeyPath).Commands);
        Assert.Contains(await RunsAsync(), e => e.Preview == "BC-TEST 01");
        Assert.Equal(["BC-TEST 28", "BC-TEST 27"], (await RunsAsync()).Take(2).Select(e => e.Preview));
    }

    [Fact]
    public async Task RescanRacingTheWatch_RecordsOnce()
    {
        scratch.Write("BC-TEST a");
        await using var integration = new RunHistoryIntegration(history, scratch.KeyPath);
        await integration.SetEnabledAsync(true);

        scratch.Run("BC-TEST raced");
        await Task.WhenAll(integration.RescanAsync(), integration.RescanAsync());
        await Wait.UntilAsync(() => RunsAsync().Result.Count == 2);
        await Task.Delay(500, TestContext.Current.CancellationToken); // the watch's own rescan lands meanwhile
        Assert.Equal(1, (await RunsAsync()).Single(e => e.Preview == "BC-TEST raced").UseCount);
    }

    [Fact]
    public async Task RecordRun_MovesTheCommandUp()
    {
        scratch.Write("BC-TEST b", "BC-TEST a");
        await using var integration = new RunHistoryIntegration(history, scratch.KeyPath);
        await integration.SetEnabledAsync(true);
        var before = (await RunsAsync()).Single(e => e.Preview == "BC-TEST a");

        var entry = await integration.RecordRunAsync("BC-TEST a");
        Assert.Equal(before.Id, entry!.Id);
        Assert.True(entry.LastRunUtc > before.LastRunUtc);
        Assert.Equal("BC-TEST a", (await RunsAsync())[0].Preview);
        Assert.Equal(["BC-TEST b", "BC-TEST a"], RunMruReader.Read(scratch.KeyPath).Commands);
    }

    private Task<IReadOnlyList<ClipEntry>> RunsAsync() =>
        history.QueryAsync(new ClipQuery { Filter = ClipFilter.Run, PinnedFirst = false, Limit = 1000 });
}

public sealed class RunCommandLauncherTests : IDisposable
{
    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly TempDirectory temp = new();
    private string Scratch => temp.Folder("BC-TEST dir with spaces");

    public void Dispose() => temp.Dispose();

    [Theory]
    [InlineData("https://example.com/BC-TEST?a=1 b")]
    [InlineData("shell:startup")]
    [InlineData("ms-settings:display")]
    public void Parse_Uri_IsOpenedWhole(string uri)
    {
        var invocation = RunCommandLauncher.Parse(uri);
        Assert.Equal(uri, invocation.File);
        Assert.Null(invocation.Arguments);
        Assert.Equal(Profile, invocation.WorkingDirectory);
    }

    [Fact]
    public void Parse_ProgramCommand()
    {
        var invocation = RunCommandLauncher.Parse("cmd /c echo BC-TEST");
        Assert.Equal("cmd.exe", Path.GetFileName(invocation.File), ignoreCase: true);
        Assert.True(File.Exists(invocation.File));
        Assert.Equal("/c echo BC-TEST", invocation.Arguments);
        Assert.Equal(Profile, invocation.WorkingDirectory);
    }

    [Fact]
    public void Parse_ExpandsVariables_AndUsesTheProgramsFolder()
    {
        var invocation = RunCommandLauncher.Parse(@"%WINDIR%\System32\cmd.exe /c echo BC-TEST");
        Assert.True(File.Exists(invocation.File));
        Assert.Equal("/c echo BC-TEST", invocation.Arguments);
        Assert.Equal(Path.GetDirectoryName(invocation.File), invocation.WorkingDirectory, ignoreCase: true);
    }

    [Fact]
    public void Parse_PathsWithSpaces_QuotesAndFolders()
    {
        var file = Path.Combine(Scratch, "BC-TEST tool.txt");
        File.WriteAllText(file, "BC-TEST");

        var unquoted = RunCommandLauncher.Parse($"{file} --flag one");
        Assert.Equal((file, "--flag one", Scratch), (unquoted.File, unquoted.Arguments, unquoted.WorkingDirectory));

        var quoted = RunCommandLauncher.Parse($"\"{file}\" arg");
        Assert.Equal((file, "arg"), (quoted.File, quoted.Arguments));

        var folder = RunCommandLauncher.Parse(Scratch);
        Assert.Equal((Scratch, (string?)null, Scratch), (folder.File, folder.Arguments, folder.WorkingDirectory));
    }

    [Fact]
    public void Parse_RelativeAndDrive()
    {
        Assert.Equal(Profile, RunCommandLauncher.Parse(".").File);
        Assert.Equal(Path.GetDirectoryName(Profile), RunCommandLauncher.Parse("..").File);
        var drive = Path.GetPathRoot(Environment.SystemDirectory)!; // "C:\"
        Assert.Equal(drive, RunCommandLauncher.Parse(drive.TrimEnd('\\')).File);
    }

    [Fact]
    public void Parse_LastResort_SplitsAtTheFirstSpace()
    {
        var name = $"bc-test-no-such-program-{Guid.NewGuid():N}";
        var invocation = RunCommandLauncher.Parse($"{name} some args");
        Assert.Equal((name, "some args", Profile), (invocation.File, invocation.Arguments, invocation.WorkingDirectory));
    }

    [Fact]
    public void Parse_RefusesBlankAndMultiLine()
    {
        Assert.Throws<ArgumentException>(() => RunCommandLauncher.Parse("  "));
        Assert.Throws<ArgumentException>(() => RunCommandLauncher.Parse("cmd\r\ncalc"));
        Assert.Throws<ArgumentException>(() => RunCommandLauncher.Parse("cmd\ncalc"));
    }

    [Fact]
    public async Task RunQuietly_StartsOrReportsWhyNot()
    {
        var output = Path.Combine(Scratch, "out.txt");
        var started = await RunCommandLauncher.RunAsync($"cmd /c echo BC-TEST>\"{output}\"", asAdministrator: false);
        Assert.Equal(RunCommandOutcome.Started, started.Outcome);
        await Wait.UntilAsync(() => File.Exists(output) && TryRead(output).Contains("BC-TEST", StringComparison.Ordinal));

        var missing = await RunCommandLauncher.RunAsync($"bc-test-no-such-program-{Guid.NewGuid():N}", asAdministrator: false);
        Assert.Equal(RunCommandOutcome.Failed, missing.Outcome);
        Assert.Equal(2, missing.Win32Error);
        Assert.Equal("Windows cannot find it.", missing.Describe());
        Assert.Equal("Cancelled at the administrator prompt.", new RunCommandResult(RunCommandOutcome.Cancelled, 1223).Describe());
    }

    [Fact]
    public void CanRunAsAdministrator_Programs()
    {
        var batch = Path.Combine(Scratch, "BC-TEST tool.bat");
        var script = Path.Combine(Scratch, "BC-TEST tool.cmd");
        File.WriteAllText(batch, "@echo BC-TEST");
        File.WriteAllText(script, "@echo BC-TEST");

        Assert.True(RunCommandLauncher.CanRunAsAdministrator("notepad"));
        Assert.True(RunCommandLauncher.CanRunAsAdministrator("cmd /c echo BC-TEST"));
        Assert.True(RunCommandLauncher.CanRunAsAdministrator(@"%WINDIR%\System32\cmd.exe /k"));
        Assert.True(RunCommandLauncher.CanRunAsAdministrator(batch));
        Assert.True(RunCommandLauncher.CanRunAsAdministrator($"\"{script}\" arg"));
        Assert.True(RunCommandLauncher.CanRunAsAdministrator("compmgmt.msc"));
    }

    /// <summary>Explorer offers no "Run as administrator" for these, and Win+R's Ctrl+Shift+Enter opens them normally.</summary>
    [Fact]
    public void CanRunAsAdministrator_DocumentsFoldersAndLinks_AreGrayedOut()
    {
        var picture = Path.Combine(Scratch, "BC-TEST console-1403.png");
        var text = Path.Combine(Scratch, "BC-TEST notes.txt");
        var untyped = Path.Combine(Scratch, "BC-TEST untyped");
        File.WriteAllBytes(picture, [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllText(text, "BC-TEST");
        File.WriteAllText(untyped, "BC-TEST");

        Assert.False(RunCommandLauncher.CanRunAsAdministrator(picture));
        Assert.False(RunCommandLauncher.CanRunAsAdministrator(text));
        Assert.False(RunCommandLauncher.CanRunAsAdministrator(untyped));
        Assert.False(RunCommandLauncher.CanRunAsAdministrator(Scratch));
        Assert.False(RunCommandLauncher.CanRunAsAdministrator("https://example.com/BC-TEST"));
        Assert.False(RunCommandLauncher.CanRunAsAdministrator("shell:startup"));
        Assert.False(RunCommandLauncher.CanRunAsAdministrator("ms-settings:display"));

        // Without spaces: a path with spaces that matches nothing is split at its first one, and its first word is left to the
        // run.
        Assert.False(RunCommandLauncher.CanRunAsAdministrator(Path.Combine(Path.GetDirectoryName(Scratch)!, "BC-TEST-gone.png")));
    }

    [Fact]
    public void CanRunAsAdministrator_ShortcutsByTheirTarget()
    {
        var picture = Path.Combine(Scratch, "BC-TEST picture.png");
        File.WriteAllBytes(picture, [0x89, 0x50, 0x4E, 0x47]);
        var notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        var toProgram = Path.Combine(Scratch, "BC-TEST to notepad.lnk");
        var toPicture = Path.Combine(Scratch, "BC-TEST to picture.lnk");
        var toFolder = Path.Combine(Scratch, "BC-TEST to folder.lnk");
        var broken = Path.Combine(Scratch, "BC-TEST not a shortcut.lnk");
        CreateShortcut(toProgram, notepad);
        CreateShortcut(toPicture, picture);
        CreateShortcut(toFolder, Scratch);
        File.WriteAllText(broken, "BC-TEST");

        Assert.Equal(picture, ShellShortcut.ReadTarget(toPicture), ignoreCase: true);
        Assert.Null(ShellShortcut.ReadTarget(broken));
        Assert.True(RunCommandLauncher.CanRunAsAdministrator(toProgram));
        Assert.False(RunCommandLauncher.CanRunAsAdministrator(toPicture));
        Assert.False(RunCommandLauncher.CanRunAsAdministrator(toFolder));
        Assert.Null(RunCommandLauncher.CanRunAsAdministrator(broken));
    }

    private static void CreateShortcut(string path, string target)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = target;
        link.Save();
    }

    [Fact]
    public void CanRunAsAdministrator_UnknownName_IsLeftToTheRun()
    {
        Assert.Null(RunCommandLauncher.CanRunAsAdministrator($"bc-test-no-such-program-{Guid.NewGuid():N} --flag"));
        Assert.Throws<ArgumentException>(() => RunCommandLauncher.CanRunAsAdministrator(" "));
    }

    /// <param name="canRunAsAdministrator">1 can, 0 cannot, -1 unknown.</param>
    /// <param name="elevatedError">0 started, 1223 declined, 1155 no administrator mode, 2 not found.</param>
    [Theory]
    [InlineData(1, 0, "E", false)]
    [InlineData(1, 1223, "E", false)]
    [InlineData(1, 2, "E", false)]
    [InlineData(1, 1155, "EN", true)]
    [InlineData(0, 0, "N", true)]
    [InlineData(-1, 0, "E", false)]
    [InlineData(-1, 1155, "EN", true)]
    [InlineData(-1, 1223, "E", false)]
    public void Run_AsAdministrator_FollowsWindows(int canRunAsAdministrator, int elevatedError, string expected, bool withoutAdministrator)
    {
        var invocation = new RunInvocation(@"C:\BC-TEST\target", null, null);
        var attempts = new System.Text.StringBuilder();
        bool? can = canRunAsAdministrator switch { 1 => true, 0 => false, _ => null };

        var result = RunCommandLauncher.Run(invocation, asAdministrator: true, _ => can, elevate =>
        {
            attempts.Append(elevate ? 'E' : 'N');
            if (!elevate)
            {
                return RunCommandResult.Started;
            }

            return elevatedError switch
            {
                0 => RunCommandResult.Started,
                1223 => new RunCommandResult(RunCommandOutcome.Cancelled, 1223),
                _ => new RunCommandResult(RunCommandOutcome.Failed, elevatedError),
            };
        });

        Assert.Equal(expected, attempts.ToString());
        Assert.Equal(withoutAdministrator, result.WithoutAdministrator);
        var expectedOutcome = expected.EndsWith('N') || elevatedError == 0
            ? RunCommandOutcome.Started
            : elevatedError == 1223 ? RunCommandOutcome.Cancelled : RunCommandOutcome.Failed;
        Assert.Equal(expectedOutcome, result.Outcome);
    }

    [Fact]
    public void Run_NotAsAdministrator_RunsOnceNormally()
    {
        var invocation = new RunInvocation(@"C:\BC-TEST\tool.exe", null, null);
        var attempts = new System.Text.StringBuilder();
        var result = RunCommandLauncher.Run(invocation, asAdministrator: false, _ => throw new InvalidOperationException("Not asked."), elevate =>
        {
            attempts.Append(elevate ? 'E' : 'N');
            return RunCommandResult.Started;
        });

        Assert.Equal("N", attempts.ToString());
        Assert.False(result.WithoutAdministrator);
    }

    /// <returns>Empty while it is locked.</returns>
    private static string TryRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }
}
