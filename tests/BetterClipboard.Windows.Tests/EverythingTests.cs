using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using BetterClipboard.Core.Everything;
using BetterClipboard.Windows.Integrations;
using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Tests;

public sealed class EverythingClientTests
{
    internal static readonly ProgramCheck Real = new(@"C:\BC-TEST\Everything.exe", null);

    internal static readonly ProgramCheck Impostor = new(@"C:\BC-TEST\impostor.exe", "its program is impostor.exe");

    [Fact]
    public async Task AnImpostor_IsNeverAskedAnything()
    {
        using var fake = new FakeEverything();
        uint? checkedProcess = null;
        using var client = new EverythingClient([fake.Instance], process =>
        {
            checkedProcess = process;
            return Impostor;
        });

        var status = client.GetStatus();

        Assert.Equal((EverythingState.Untrusted, (string?)null), (status.State, status.ExecutablePath));
        Assert.Equal((uint)Environment.ProcessId, checkedProcess);
        Assert.False(client.RunCommandLine(status, "-s \"x\""));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.QueryAsync(status, "runcount:", TimeSpan.FromSeconds(1)));
        Assert.Equal(0, fake.StateQuestions);
        Assert.Empty(fake.CopyData);
    }

    [Fact]
    public void GetStatus_TellsWhetherItsIndexIsLoaded()
    {
        using var fake = new FakeEverything { Loaded = 0 };
        using var client = NewClient(fake);

        Assert.Equal(EverythingState.Loading, client.GetStatus().State);

        fake.Loaded = 1;
        Assert.Equal(new EverythingStatus(EverythingState.Ready, fake.Instance, fake.Handle, (uint)Environment.ProcessId, Real.ExecutablePath, null), client.GetStatus());
    }

    [Fact]
    public async Task GetStatus_DoesNotWaitForAHungWindow()
    {
        using var fake = new FakeEverything();
        using var client = NewClient(fake);
        fake.Hang();

        var status = await Task.Run(client.GetStatus, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(EverythingState.NotResponding, status.State);
    }

    [Fact]
    public async Task Query_AsksForAllOpenedFiles_AndReadsTheAnswer()
    {
        var opened = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
        EverythingPick[] picks = [new(@"C:\BC-TEST\a.txt", false, 2, opened), new(@"C:\BC-TEST\folder", true, 1, opened.AddMinutes(-5))];
        using var fake = new FakeEverything { Answer = _ => (FakeEverything.Reply(picks), TimeSpan.Zero) };
        using var client = NewClient(fake);

        Assert.Equal(picks, await client.QueryAsync(client.GetStatus(), "runcount: path:\"BC-TEST\"", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        var query = Assert.Single(fake.Queries);
        Assert.Equal("runcount: path:\"BC-TEST\"", query.Search);
        Assert.Equal((FakeEverything.Fields, FakeEverything.LastOpenedFirst, uint.MaxValue, 0u, 0u), (query.Fields, query.Sort, query.MaxResults, query.Offset, query.SearchFlags));
    }

    [Fact]
    public async Task Query_ANewerOneCancelsTheOlder_AndALateAnswerIsDropped()
    {
        var slowPick = new EverythingPick(@"C:\BC-TEST\slow.txt", false, 1, null);
        var fastPick = new EverythingPick(@"C:\BC-TEST\fast.txt", false, 1, null);
        using var fake = new FakeEverything
        {
            Answer = query => query.Search switch
            {
                "slow" => (FakeEverything.Reply([slowPick]), TimeSpan.FromMilliseconds(300)),
                "fast" => (FakeEverything.Reply([fastPick]), TimeSpan.Zero),
                _ => (null, TimeSpan.Zero),
            },
        };
        using var client = NewClient(fake);
        var status = client.GetStatus();
        var token = TestContext.Current.CancellationToken;

        var slow = client.QueryAsync(status, "slow", TimeSpan.FromSeconds(30), token);
        Assert.Equal([fastPick], await client.QueryAsync(status, "fast", TimeSpan.FromSeconds(30), token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow);

        // The slow answer arrives while this one waits and must not count as its own.
        var silent = client.QueryAsync(status, "silent", TimeSpan.FromSeconds(1.5), token);
        await Wait.UntilAsync(() => fake.Queries.SingleOrDefault(query => query.Search == "slow") is { } asked && fake.SentReplies.Contains(asked.ReplyId));
        await Assert.ThrowsAsync<TimeoutException>(() => silent);
    }

    [Fact]
    public async Task Query_RefusedNotReadyOrGarbled_Fails()
    {
        using var fake = new FakeEverything { AcceptQueries = false };
        using var client = NewClient(fake);
        Task Query() => client.QueryAsync(client.GetStatus(), "runcount:", TimeSpan.FromSeconds(30));

        await Assert.ThrowsAsync<IOException>(Query);

        fake.Loaded = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(Query);
        Assert.Single(fake.Queries);

        fake.Loaded = 1;
        fake.AcceptQueries = true;
        fake.Answer = _ => (new byte[7], TimeSpan.Zero);
        await Assert.ThrowsAsync<FormatException>(Query);
    }

    [Fact]
    public void RunCommandLine_SendsIt()
    {
        using var fake = new FakeEverything();
        using var client = NewClient(fake);
        const string Line = "-s \"\\\"C:\\BC-TEST\\שלום.txt\\\"\"";

        Assert.True(client.RunCommandLine(client.GetStatus(), Line));

        var (command, data) = Assert.Single(fake.CopyData);
        Assert.Equal((nuint)EverythingIpc.CopyDataCommandLineUtf8, command);
        Assert.Equal(EverythingIpc.EncodeCommandLine(Line), data);
        Assert.False(client.RunCommandLine(EverythingStatus.NotRunning, Line));
    }

    [Fact]
    public async Task Dispose_EndsTheWaiting()
    {
        using var fake = new FakeEverything { Answer = _ => (null, TimeSpan.Zero) };
        var client = NewClient(fake);
        var waiting = client.QueryAsync(client.GetStatus(), "runcount:", TimeSpan.FromSeconds(30));

        client.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    internal static EverythingClient NewClient(FakeEverything fake) => new([fake.Instance], _ => Real);
}

public sealed class EverythingIntegrationTests : IDisposable
{
    private static readonly DateTimeOffset Opened = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public async Task TheListIsLive_WhileEverythingAnswers()
    {
        EverythingPick[] picks = [new(@"C:\BC-TEST\report 2026.txt", false, 1, Opened)];
        using var fake = new FakeEverything { Answer = _ => (FakeEverything.Reply(picks), TimeSpan.Zero) };
        using var integration = NewIntegration(fake, EverythingClientTests.Real);
        int changes = 0;
        integration.StatusChanged += (_, _) => Interlocked.Increment(ref changes);

        Assert.Equal(picks, await integration.GetPicksAsync("report 2026", TestContext.Current.CancellationToken));

        Assert.Equal("runcount: path:\"report\" path:\"2026\"", Assert.Single(fake.Queries).Search);
        Assert.True(integration.IsAvailable);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task TheListIsTheSavedOne_WhileEverythingIsLoadingGarbledOrGone()
    {
        var fake = new FakeEverything { Loaded = 0 };
        string program = temp.Write("Everything.exe", "BC-TEST stand-in");
        string file = temp.Write("a.txt", "BC-TEST");
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, "sub")).FullName;
        const string Remote = @"\\BC-TEST-nohost\share\remote.txt";
        WriteRunHistory(fake.Instance, (file, 3, Opened), (folder, 2, Opened.AddMinutes(-1)), (Remote, 1, Opened.AddMinutes(-2)), (Path.Combine(temp.Path, "gone.txt"), 9, Opened.AddMinutes(-3)));
        EverythingPick[] saved = [new(file, false, 3, Opened), new(folder, true, 2, Opened.AddMinutes(-1)), new(Remote, false, 1, Opened.AddMinutes(-2))];
        using var integration = NewIntegration(fake, new ProgramCheck(program, null));
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(saved, await integration.GetPicksAsync(null, token));
        Assert.Empty(fake.Queries);

        fake.Loaded = 1;
        fake.Answer = _ => (new byte[3], TimeSpan.Zero);
        Assert.Equal(saved, await integration.GetPicksAsync(null, token));
        Assert.Single(fake.Queries);

        fake.Dispose();
        Assert.Equal([saved[2]], await integration.GetPicksAsync("REMOTE", token));
        Assert.Equal((EverythingState.NotRunning, false, true), (integration.State, integration.IsAvailable, integration.CanStart));
    }

    [Fact]
    public async Task AnImpostor_IsNeverAsked_AndItsFilesAreNeverRead()
    {
        using var fake = new FakeEverything();
        WriteRunHistory(fake.Instance, (Path.Combine(temp.Path, "bait.txt"), 1, Opened));
        using var integration = NewIntegration(fake, new ProgramCheck(Path.Combine(temp.Path, "Everything.exe"), "its program is signed by BC-TEST impostor"));

        Assert.Empty(await integration.GetPicksAsync(null, TestContext.Current.CancellationToken));

        Assert.Empty(fake.Queries);
        Assert.Equal((EverythingState.Untrusted, false, false), (integration.State, integration.IsAvailable, integration.CanStart));
    }

    private static EverythingIntegration NewIntegration(FakeEverything fake, ProgramCheck program) =>
        new(new EverythingClient([fake.Instance], _ => program), () => null);

    private void WriteRunHistory(string instance, params (string Path, int Count, DateTimeOffset Opened)[] rows) =>
        temp.Write($"Run History-{instance}.csv", "Filename,Run Count,Last Run Date\r\n" + string.Concat(rows.Select(row => $"\"{row.Path}\",{row.Count},{row.Opened.ToFileTime()}\r\n")));
}

public sealed class SignedProgramTests : IDisposable
{
    private readonly TempDirectory temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void AnotherName_IsRefused()
    {
        Assert.Equal("its program is impostor.exe", SignedProgram.Everything.CheckFile(@"C:\BC-TEST\missing\impostor.exe").Problem);
        Assert.False(SignedProgram.Everything.CheckFile(@"C:\BC-TEST\missing\Everything.dll").IsTrusted);
        Assert.False(SignedProgram.Everything.CheckProcess((uint)Environment.ProcessId).IsTrusted);
        Assert.False(SignedProgram.NotepadPlusPlus.CheckProcess((uint)Environment.ProcessId).IsTrusted);
    }

    [Fact]
    public void AMissingOrUnsignedProgram_IsRefused()
    {
        string copy = Path.Combine(temp.Path, "Everything.exe");
        Assert.Equal("its program could not be read", SignedProgram.Everything.CheckFile(copy).Problem);

        File.Copy(Environment.ProcessPath!, copy);
        Assert.Equal("its program has no valid signature", SignedProgram.Everything.CheckFile(copy).Problem);
    }

    [Fact]
    public void AnotherPublisher_IsRefused()
    {
        string copy = Path.Combine(temp.Path, "Everything64.exe");
        File.Copy(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "coreclr.dll"), copy);

        Assert.Equal("its program is signed by Microsoft Corporation", SignedProgram.Everything.CheckFile(copy).Problem);
    }
}

public sealed class EverythingLocatorTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\Everything\\\"", null, null, @"C:\Program Files\Everything\Everything.exe")]
    [InlineData(null, "\"D:\\Apps\\Everything 1.5a\\Everything.exe\",0", null, @"D:\Apps\Everything 1.5a\Everything.exe")]
    [InlineData(null, @"F:\Everything\Everything.exe, -101", null, @"F:\Everything\Everything.exe")]
    [InlineData(null, null, "\"E:\\Tools\\Everything\\Uninstall.exe\" /S", @"E:\Tools\Everything\Everything.exe")]
    public void Find_UsesEveryHint(string? folder, string? icon, string? uninstall, string expected) =>
        Assert.Equal(expected, EverythingLocator.Find([new("Everything 1.4.1.1032 (x64)", folder, icon, uninstall)], path => path == expected));

    [Fact]
    public void Find_SkipsOtherProductsAndImpostors()
    {
        const string Real = @"C:\Program Files\Everything\Everything.exe";
        EverythingLocator.UninstallEntry[] entries =
        [
            new("Notepad++ (64-bit x64)", @"C:\Program Files\Everything", null, null),
            new("Everything Lookalike", @"C:\BC-TEST\Lookalike", null, null),
            new("Everything 1.4.1.1032 (x64)", @"C:\Program Files\Everything", null, null),
        ];

        Assert.Equal(Real, EverythingLocator.Find(entries, path => path == Real));
        Assert.Null(EverythingLocator.Find(entries[..2], path => path == Real));
    }
}

public sealed class EverythingCommandLineTests
{
    [Theory]
    [InlineData(@"C:\BC-TEST\a b.txt", @"C:\BC-TEST\a b.txt")]
    [InlineData(@"D:\", @"D:\")]
    [InlineData(@"C:\BC-TEST\dir\", @"C:\BC-TEST\dir")]
    [InlineData(@"\\BC-TEST-server\share\x y\", @"\\BC-TEST-server\share\x y")]
    [InlineData(@"C:\BC-TEST\שלום עולם (1).txt", @"C:\BC-TEST\שלום עולם (1).txt")]
    public void ShowCommandLine_IsOneArgument(string path, string searched)
    {
        nint arguments = CommandLineToArgvW("Everything.exe " + EverythingQuery.ShowCommandLine(path), out int count);
        try
        {
            Assert.Equal(["Everything.exe", "-s", $"\"{searched}\""], Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(arguments, i * nint.Size))));
        }
        finally
        {
            LocalFree(arguments);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}

/// <summary>Against a real Everything, as an instance of its own that indexes one folder and shows nothing.</summary>
public sealed class RealEverythingTests
{
    public const string ProgramVariable = "BETTERCLIPBOARD_EVERYTHING_EXE";

    private const uint ExitCommand = 4;

    private const uint SaveRunHistoryCommand = 408;

    private const uint IncrementRunCount = 24;

    [Fact]
    public async Task TheListIsLive_ThenTheSavedOne()
    {
        string? original = Environment.GetEnvironmentVariable(ProgramVariable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(original) || !File.Exists(original), $"Set {ProgramVariable} to a portable Everything.exe to run this.");
        using var temp = new TempDirectory();
        string instance = FakeEverything.NewInstanceName();
        var token = TestContext.Current.CancellationToken;
        string bin = Directory.CreateDirectory(Path.Combine(temp.Path, "bin")).FullName;
        string tree = Directory.CreateDirectory(Path.Combine(temp.Path, "tree")).FullName;
        string program = Path.Combine(bin, "Everything.exe");
        File.Copy(original!, program);
        string a = Path.Combine(tree, "a.txt");
        string b = Path.Combine(tree, "b note.txt");
        File.WriteAllText(a, "BC-TEST a");
        File.WriteAllText(b, "BC-TEST b");
        Assert.Null(SignedProgram.Everything.CheckFile(program).Problem);

        // Through the shell, so that it does not inherit this process's handles.
        using var everything = Process.Start(new ProcessStartInfo(program)
        {
            UseShellExecute = true,
            ArgumentList = { "-instance", instance, "-startup", "-config", WriteConfig(temp.Path, bin, tree), "-db", Path.Combine(temp.Path, "test.db") },
            WorkingDirectory = bin,
        })!;
        try
        {
            using var client = new EverythingClient([instance]);
            using var integration = new EverythingIntegration(client, () => null);
            await Wait.UntilAsync(() => client.GetStatus().State == EverythingState.Ready);
            var status = client.GetStatus();

            // Ready does not mean yet that the files can be found, and opening one it does not know is not counted.
            await Wait.UntilAsync(async () => (await client.QueryAsync(status, $"path:wfn:\"{b}\"", TimeSpan.FromSeconds(2), token)).Count == 1);
            using (var sender = new MessageWindowThread("BCTEST.RunCount"))
            {
                Assert.Equal(1, CountOpening(status.Window, sender.Handle, a));
                Assert.Equal(2, CountOpening(status.Window, sender.Handle, a));
                await Task.Delay(50, token);
                Assert.Equal(1, CountOpening(status.Window, sender.Handle, b));
            }

            var live = await integration.GetPicksAsync(null, token);
            Assert.Equal([(b, 1u), (a, 2u)], live.Select(pick => (pick.FullPath, pick.RunCount)));
            Assert.All(live, pick => Assert.NotNull(pick.LastOpened));
            Assert.Equal([a], (await integration.GetPicksAsync("A.TXT", token)).Select(pick => pick.FullPath));
            Assert.Equal([b], (await integration.GetPicksAsync("b note", token)).Select(pick => pick.FullPath));

            // Everything 1.4 saves the list when a search window closes, and this one never had any.
            Send(status.Window, SaveRunHistoryCommand);
            Send(status.Window, ExitCommand);
            Assert.True(everything.WaitForExit(15_000), "The private instance did not exit.");
            Assert.Equal(live, await integration.GetPicksAsync(null, token));
            Assert.Equal(EverythingState.NotRunning, integration.State);
        }
        finally
        {
            if (!everything.HasExited)
            {
                everything.Kill();
                everything.WaitForExit(5000);
            }
        }
    }

    private static void Send(nint everything, uint command) =>
        NativeMethods.SendMessageTimeout(everything, EverythingIpc.WmIpc, (nint)command, 0, NativeMethods.SMTO_ABORTIFHUNG, 2000, out _);

    private static string WriteConfig(string work, string bin, string tree)
    {
        // Only read from the file next to the program.
        File.WriteAllText(Path.Combine(bin, "Everything.ini"), "[Everything]\r\napp_data=0\r\n");
        string config = Path.Combine(work, "test.ini");
        File.WriteAllLines(config,
        [
            "[Everything]",
            "run_as_admin=0",
            "show_tray_icon=0",
            "check_for_updates_on_startup=0",
            "language=1033",
            "auto_include_fixed_volumes=0",
            "auto_include_removable_volumes=0",
            "auto_include_fixed_refs_volumes=0",
            "auto_include_removable_refs_volumes=0",
            "ntfs_volume_paths=",
            "ntfs_volume_includes=",
            $"folders=\"{tree.Replace("\\", "\\\\", StringComparison.Ordinal)}\"",
            "folder_monitor_changes=1",
        ]);
        return config;
    }

    private static unsafe long CountOpening(nint everything, nint sender, string path)
    {
        fixed (char* text = path)
        {
            var copy = new NativeMethods.COPYDATASTRUCT { dwData = IncrementRunCount, cbData = (uint)(path.Length + 1) * 2, lpData = (nint)text };
            NativeMethods.SendMessageTimeout(everything, NativeMethods.WM_COPYDATA, sender, (nint)(&copy), NativeMethods.SMTO_ABORTIFHUNG, 2000, out nint count);
            return count;
        }
    }
}

/// <summary>A window that answers like Everything's.</summary>
internal sealed class FakeEverything : IDisposable
{
    /// <summary>Path, count of openings and last opening, as in everything_ipc.h.</summary>
    public const uint Fields = 0x4 | 0x400 | 0x800;

    public const uint LastOpenedFirst = 26;

    private readonly MessageWindowThread window;
    private readonly ManualResetEventSlim letGo = new();
    private int stateQuestions;

    public FakeEverything()
    {
        Instance = NewInstanceName();
        window = new MessageWindowThread("FakeEverything", messageOnly: false, className: EverythingIpc.WindowClassFor(Instance)) { MessageHandler = OnMessage };
    }

    public string Instance { get; }

    public nint Handle => window.Handle;

    public volatile int Loaded = 1;

    public volatile bool AcceptQueries = true;

    public volatile Func<ReceivedQuery, (byte[]? Reply, TimeSpan Delay)> Answer = _ => (Reply([]), TimeSpan.Zero);

    public ConcurrentQueue<ReceivedQuery> Queries { get; } = new();

    public ConcurrentQueue<(nuint Command, byte[] Data)> CopyData { get; } = new();

    public ConcurrentQueue<uint> SentReplies { get; } = new();

    public int StateQuestions => Volatile.Read(ref stateQuestions);

    public static string NewInstanceName() => $"BCTEST-{Guid.NewGuid():N}";

    public static byte[] Reply(IReadOnlyList<EverythingPick> picks)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode);
        foreach (uint value in new[] { (uint)picks.Count, (uint)picks.Count, 0u, Fields, LastOpenedFirst })
        {
            writer.Write(value);
        }

        int dataAt = 20 + picks.Count * 8;
        foreach (var pick in picks)
        {
            writer.Write(pick.IsFolder ? 1u : 0u);
            writer.Write(dataAt);
            dataAt += 4 + (pick.FullPath.Length + 1) * 2 + 4 + 8;
        }

        foreach (var pick in picks)
        {
            writer.Write(pick.FullPath.Length);
            writer.Write((pick.FullPath + "\0").ToCharArray());
            writer.Write(pick.RunCount);
            writer.Write(pick.LastOpened?.ToFileTime() ?? 0L);
        }

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Takes no message any more.</summary>
    public void Hang()
    {
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Post(() =>
        {
            blocked.TrySetResult();
            letGo.Wait();
        });
        Assert.True(blocked.Task.Wait(TimeSpan.FromSeconds(30)));
    }

    public void Dispose()
    {
        letGo.Set();
        window.Dispose();
    }

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        if (msg == EverythingIpc.WmIpc)
        {
            Interlocked.Increment(ref stateQuestions);
            return wParam == (nint)EverythingIpc.IsDbLoaded ? Loaded : 0;
        }

        if (msg != NativeMethods.WM_COPYDATA || lParam == 0)
        {
            return null;
        }

        var header = Marshal.PtrToStructure<NativeMethods.COPYDATASTRUCT>(lParam);
        var data = new byte[header.cbData];
        Marshal.Copy(header.lpData, data, 0, data.Length);
        CopyData.Enqueue((header.dwData, data));
        if (header.dwData != EverythingIpc.CopyDataQuery2W)
        {
            return 1;
        }

        var query = ReceivedQuery.Parse(data);
        Queries.Enqueue(query);
        if (!AcceptQueries)
        {
            return 0;
        }

        // Like Everything, never from inside the message that brought the query.
        var (reply, delay) = Answer(query);
        if (reply is not null)
        {
            _ = Task.Delay(delay).ContinueWith(_ => window.Post(() => SendReply(query, reply)), TaskScheduler.Default);
        }

        return 1;
    }

    private unsafe void SendReply(ReceivedQuery query, byte[] reply)
    {
        fixed (byte* data = reply)
        {
            var copy = new NativeMethods.COPYDATASTRUCT { dwData = query.ReplyId, cbData = (uint)reply.Length, lpData = (nint)data };
            NativeMethods.SendMessageTimeout(query.ReplyWindow, NativeMethods.WM_COPYDATA, Handle, (nint)(&copy), NativeMethods.SMTO_ABORTIFHUNG, 2000, out _);
        }

        SentReplies.Enqueue(query.ReplyId);
    }
}

/// <summary>A query as Everything receives it: seven numbers, then the search with a 0 at its end.</summary>
internal sealed record ReceivedQuery(nint ReplyWindow, uint ReplyId, uint SearchFlags, uint Offset, uint MaxResults, uint Fields, uint Sort, string Search)
{
    public static ReceivedQuery Parse(byte[] data)
    {
        uint At(int index) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(index * 4));
        return new((nint)At(0), At(1), At(2), At(3), At(4), At(5), At(6), Encoding.Unicode.GetString(data, 28, data.Length - 30));
    }
}
