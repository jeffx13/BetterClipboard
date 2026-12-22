using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Documents;
using BetterClipboard.Core.NotepadPlusPlus;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Integrations;
using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Tests;

public sealed class NotepadPlusPlusTabWatcherTests : IDisposable
{
    private readonly TempDirectory temp = new();
    private readonly string data;
    private readonly string backup;
    private readonly FakeTarget target = new();
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 11, 8, 10, 0, 0, TimeSpan.Zero));
    private static readonly NotepadPlusPlusTiming Timing = new(QuietTime: TimeSpan.FromMinutes(1), MaxDelay: TimeSpan.FromMinutes(5), Tick: TimeSpan.FromHours(1));
    private int stamps;

    public NotepadPlusPlusTabWatcherTests()
    {
        data = temp.Folder("Notepad++");
        backup = Directory.CreateDirectory(Path.Combine(data, "backup")).FullName;
    }

    public void Dispose() => temp.Dispose();

    [Fact]
    public async Task Start_ReadsTheSessionsUntitledTabs()
    {
        var new1 = WriteBackup("new 1", "BC-TEST first tab");
        var plans = WriteBackup("Plans", "BC-TEST renamed tab");
        var saved = WriteBackup("notes.txt", "BC-TEST unsaved changes of a saved file");
        WriteBackup("new 9", "BC-TEST orphan");
        WriteSession(("new 1", new1), ("Plans", plans), (@"C:\BC-TEST\notes.txt", saved));

        using var watcher = CreateWatcher();
        await watcher.StartAsync(isImport: true);
        var recorded = target.Recorded.ToArray();
        Assert.Equal(2, recorded.Length);
        Assert.All(recorded, r => Assert.True(r.IsImport));
        Assert.Equal(["BC-TEST first tab", "BC-TEST renamed tab"], recorded.Select(r => r.Version.Text).Order());
        Assert.Contains(recorded, r => r.Version.TabName == "Plans" && r.Version.Key == Path.GetFullPath(plans));
    }

    [Fact]
    public async Task Change_IsReadOnceTheTabRests()
    {
        var new1 = WriteBackup("new 1", "BC-TEST v1");
        WriteSession(("new 1", new1));
        using var watcher = CreateWatcher();
        await watcher.StartAsync(isImport: false);
        target.Recorded.Clear();

        File.WriteAllText(new1, "BC-TEST v2");
        await Wait.UntilAsync(() => watcher.PendingCount == 1);
        await watcher.ProcessDueAsync();
        Assert.Empty(target.Recorded);

        clock.Advance(Timing.QuietTime);
        await watcher.ProcessDueAsync();
        var read = Assert.Single(target.Recorded);
        Assert.Equal("BC-TEST v2", read.Version.Text);
        Assert.False(read.IsImport);
        target.Recorded.Clear();

        // Saves every 20 s for longer than the longest wait: read once, at the longest wait.
        for (int i = 0; i < 20 && target.Recorded.IsEmpty; i++)
        {
            File.WriteAllText(new1, $"BC-TEST typing {i}");
            await Wait.UntilAsync(() => watcher.PendingCount == 1);
            clock.Advance(TimeSpan.FromSeconds(20));
            await watcher.ProcessDueAsync();
        }

        var late = Assert.Single(target.Recorded);
        Assert.StartsWith("BC-TEST typing", late.Version.Text);
    }

    [Fact]
    public async Task Rename_FollowsTheBackup()
    {
        var new1 = WriteBackup("new 1", "BC-TEST rename me");
        WriteSession(("new 1", new1));
        using var watcher = CreateWatcher();
        await watcher.StartAsync(isImport: false);

        var renamed = Path.Combine(backup, "Ideas" + Path.GetFileName(new1)[Path.GetFileName(new1).LastIndexOf('@')..]);
        File.Move(new1, renamed);
        await Wait.UntilAsync(() => !target.Renames.IsEmpty);
        var rename = Assert.Single(target.Renames);
        Assert.Equal((Path.GetFullPath(new1), Path.GetFullPath(renamed), "Ideas"), rename);
    }

    [Fact]
    public async Task Session_ClosedTabsGoNewTabsAreRead()
    {
        var new1 = WriteBackup("new 1", "BC-TEST stays");
        var new2 = WriteBackup("new 2", "BC-TEST closed");
        WriteSession(("new 1", new1), ("new 2", new2));
        using var watcher = CreateWatcher();
        await watcher.StartAsync(isImport: false);
        target.Recorded.Clear();

        var new3 = WriteBackup("new 3", "BC-TEST added");
        WriteSession(("new 1", new1), ("new 3", new3));

        // The session's rewrite is noticed by the folder watch; the next pass reads it again.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (target.Forgotten.IsEmpty && DateTime.UtcNow < deadline)
        {
            await watcher.ProcessDueAsync();
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        Assert.Equal([Path.GetFullPath(new2)], target.Forgotten.Single());

        clock.Advance(Timing.QuietTime);
        await watcher.ProcessDueAsync();
        Assert.Contains(target.Recorded, r => r.Version.Text == "BC-TEST added");
    }

    [Fact]
    public void Read_NeverLocksNotepadPlusPlusOut()
    {
        var new1 = WriteBackup("new 1", "BC-TEST shared");
        using var reader = new FileStream(new1, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        File.WriteAllText(new1, "BC-TEST written while read");
        File.Delete(new1);
        Assert.False(File.Exists(new1));
    }

    private NotepadPlusPlusTabWatcher CreateWatcher() =>
        new([data], target, () => 64L * 1024 * 1024, 1252, clock, Timing);

    private string WriteBackup(string tabName, string text)
    {
        // A valid, distinct stamp per tab (10:mm:ss), as Notepad++ writes the local time of the tab's first backup.
        int n = stamps++;
        var path = Path.Combine(backup, $"{tabName}@2026-11-08_10{n / 60:D2}{n % 60:D2}");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    private void WriteSession(params (string FileName, string Backup)[] tabs)
    {
        var files = string.Concat(tabs.Select(t => $"<File encoding=\"-1\" filename=\"{t.FileName}\" backupFilePath=\"{t.Backup}\" />"));
        File.WriteAllText(Path.Combine(data, "session.xml"), $"<?xml version=\"1.0\" encoding=\"UTF-8\" ?><NotepadPlus><Session activeView=\"0\"><mainView activeIndex=\"0\">{files}</mainView><subView activeIndex=\"0\" /></Session></NotepadPlus>");
    }

    private sealed class FakeTarget : INotepadPlusPlusTabTarget
    {
        public ConcurrentQueue<(NotepadPlusPlusTabVersion Version, bool IsImport)> Recorded { get; } = new();

        public ConcurrentQueue<(string Old, string New, string Title)> Renames { get; } = new();

        public ConcurrentQueue<string[]> Forgotten { get; } = new();

        public Task RecordAsync(IReadOnlyList<NotepadPlusPlusTabVersion> versions, bool isImport)
        {
            foreach (var version in versions)
            {
                Recorded.Enqueue((version, isImport));
            }

            return Task.CompletedTask;
        }

        public Task RenameAsync(string oldKey, string newKey, string newTitle)
        {
            Renames.Enqueue((oldKey, newKey, newTitle));
            return Task.CompletedTask;
        }

        public Task ForgetAsync(IReadOnlyCollection<string> keys)
        {
            Forgotten.Enqueue([.. keys]);
            return Task.CompletedTask;
        }
    }
}

public sealed class NotepadPlusPlusIntegrationTests : IAsyncLifetime
{
    private readonly TempDirectory temp = new();
    private string data = null!;
    private string small = null!;
    private string big = null!;
    private ClipStore store = null!;
    private ClipHistoryService history = null!;

    public ValueTask InitializeAsync()
    {
        data = temp.Folder("Notepad++");
        var backup = Directory.CreateDirectory(Path.Combine(data, "backup")).FullName;
        small = Path.Combine(backup, "new 1@2026-11-08_100000");
        big = Path.Combine(backup, "new 2@2026-11-08_100100");
        File.WriteAllText(small, "BC-TEST small change: alpha beta gamma");
        File.WriteAllText(big, "BC-TEST big change: " + new string('x', 80));
        File.WriteAllText(Path.Combine(data, "session.xml"),
            $"<NotepadPlus><Session><mainView><File encoding=\"-1\" filename=\"new 1\" backupFilePath=\"{small}\" /><File encoding=\"-1\" filename=\"new 2\" backupFilePath=\"{big}\" /></mainView></Session></NotepadPlus>");
        store = temp.OpenStore();
        history = new ClipHistoryService(store, null, () => new CaptureRules { Retention = RetentionPolicy.Unlimited });
        history.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await history.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public async Task FirstImport_CatchUp_Off()
    {
        await using (var integration = Create())
        {
            await integration.SetEnabledAsync(keepTabs: true, recordFiles: false);
        }

        var first = store.Query(new ClipQuery { Filter = ClipFilter.NotepadPlusPlus }, TestContext.Current.CancellationToken);
        Assert.Equal(2, first.Count);
        Assert.Equal(["new 1", "new 2"], first.Select(e => e.SourceTitle).Order());
        Assert.Equal("1", store.GetStateValue(NotepadPlusPlusIntegration.ImportedStateName));
        long smallId = first.Single(e => e.SourceTitle == "new 1").Id;

        // While BetterClipboard did not run: a small change and a big one.
        File.WriteAllText(small, "BC-TEST small change: alpha beta gamma delta");
        File.WriteAllText(big, "BC-TEST rewritten");
        await using (var integration = Create())
        {
            await integration.SetEnabledAsync(keepTabs: true, recordFiles: false);
            var after = store.Query(new ClipQuery { Filter = ClipFilter.NotepadPlusPlus }, TestContext.Current.CancellationToken);
            Assert.Equal(3, after.Count);
            var updated = store.GetEntry(smallId)!;
            Assert.NotNull(updated.EditedUtc);
            Assert.Equal("BC-TEST small change: alpha beta gamma delta", UnicodeTextCodec.Decode(store.GetFormats(smallId).Single().Data));
            Assert.Equal(2, after.Count(e => e.SourceTitle == "new 2"));

            await integration.SetEnabledAsync(keepTabs: false, recordFiles: false);
        }

        Assert.True(string.IsNullOrEmpty(store.GetStateValue(NotepadPlusPlusIntegration.ImportedStateName)));
        Assert.Equal(3, store.Query(new ClipQuery { Filter = ClipFilter.NotepadPlusPlus }, TestContext.Current.CancellationToken).Count);
    }

    private NotepadPlusPlusIntegration Create() =>
        new(history, () => 64L * 1024 * 1024, () => new NotepadPlusPlusLocation(null, [data], KeepsUnsavedTabs: true));
}

/// <summary>Against a fake Notepad++ in this process: a window that answers its plugin messages.</summary>
public sealed class NotepadPlusPlusClientTests
{
    [Fact]
    public void Client_ReadsDocumentsAndPaths()
    {
        using var fake = new FakeNotepadPlusPlus();
        fake.SetDocuments(main: [(101, @"C:\BC-TEST\a.txt"), (102, "new 1")], sub: [(103, @"\\server\share\BC-TEST.txt")], current: 102);
        var window = Assert.Single(NotepadPlusPlusClient.FindWindows(fake.ClassName));
        using var client = NotepadPlusPlusClient.TryOpen(window.Window, window.ProcessId, Trusted, out var problem)!;
        Assert.Null(problem);
        Assert.Equal(3, client.OpenCount());
        var documents = client.Documents()!.Value;
        Assert.Equal([101L, 102L, 103L], documents.Ids);
        Assert.Equal(102, documents.Current);
        Assert.Equal(@"C:\BC-TEST\a.txt", client.PathOf(101));
        Assert.Equal(@"\\server\share\BC-TEST.txt", client.PathOf(103));
        Assert.Null(client.PathOf(999));
        Assert.NotNull(client.StartTime());
        Assert.False(string.IsNullOrEmpty(client.CommandLine()));
    }

    [Fact]
    public void Client_RefusesAnUntrustedOwner()
    {
        using var fake = new FakeNotepadPlusPlus();
        var window = Assert.Single(NotepadPlusPlusClient.FindWindows(fake.ClassName));
        Assert.Null(NotepadPlusPlusClient.TryOpen(window.Window, window.ProcessId, _ => new ProgramCheck(null, "BC-TEST impostor"), out var problem));
        Assert.Equal("BC-TEST impostor", problem);
        Assert.False(SignedProgram.NotepadPlusPlus.CheckFile(Environment.ProcessPath!).IsTrusted);
    }

    [Fact]
    public async Task FileWatcher_HandsOverOpenedFiles()
    {
        using var fake = new FakeNotepadPlusPlus();
        fake.SetDocuments(main: [(1, @"C:\BC-TEST\restored.txt")], sub: [], current: 1);
        var opened = new ConcurrentQueue<string>();
        using var watcher = new NotepadPlusPlusFileWatcher((path, _, _) => { opened.Enqueue(path); return Task.CompletedTask; }, Trusted, fake.ClassName);
        watcher.Start();
        await watcher.ScanNowAsync();
        Assert.Empty(opened);

        fake.SetDocuments(main: [(1, @"C:\BC-TEST\restored.txt"), (2, @"C:\BC-TEST\opened.txt"), (3, "new 1")], sub: [], current: 2);
        await watcher.ScanNowAsync();
        Assert.Equal([@"C:\BC-TEST\opened.txt"], opened);

        fake.SetDocuments(main: [(1, @"C:\BC-TEST\restored.txt"), (2, @"C:\BC-TEST\opened.txt"), (3, "new 1")], sub: [], current: 1);
        await watcher.ScanNowAsync();
        Assert.Single(opened);

        fake.SetDocuments(main: [(1, @"C:\BC-TEST\restored.txt"), (3, "new 1")], sub: [], current: 1);
        await watcher.ScanNowAsync();
        fake.SetDocuments(main: [(1, @"C:\BC-TEST\restored.txt"), (3, "new 1"), (2, @"C:\BC-TEST\opened.txt")], sub: [], current: 2);
        await watcher.ScanNowAsync();
        Assert.Equal(2, opened.Count);
    }

    [Theory]
    [InlineData("\"C:\\npp\\notepad++.exe\" -settingsDir=\"D:\\BC-TEST settings\" a.txt", "D:\\BC-TEST settings")]
    [InlineData("C:\\npp\\notepad++.exe -settingsDir=D:\\BC-TEST -nosession", "D:\\BC-TEST")]
    [InlineData("C:\\npp\\notepad++.exe -nosession", null)]
    [InlineData(null, null)]
    public void Locator_SettingsDirArgument(string? commandLine, string? expected) =>
        Assert.Equal(expected, NotepadPlusPlusLocator.SettingsDirArgument(commandLine));

    [Fact]
    public void Locator_PortableKeepsItsOwnFolder()
    {
        using var temp = new TempDirectory();
        string exe = Path.Combine(temp.Path, "notepad++.exe");
        Assert.NotEqual(temp.Path, NotepadPlusPlusLocator.SettingsFolderOf(exe, null));
        File.WriteAllText(Path.Combine(temp.Path, "doLocalConf.xml"), string.Empty);
        Assert.Equal(temp.Path, NotepadPlusPlusLocator.SettingsFolderOf(exe, null));
        Assert.Equal(@"D:\BC-TEST", NotepadPlusPlusLocator.SettingsFolderOf(exe, "x -settingsDir=D:\\BC-TEST"));
    }

    [Fact]
    public void OwnerVerifier_TrustsTheRealNotepadPlusPlus()
    {
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Notepad++", "notepad++.exe");
        Assert.SkipUnless(File.Exists(installed), "Notepad++ is not installed here.");
        Assert.Null(SignedProgram.NotepadPlusPlus.CheckFile(installed).Problem);
    }

    /// <summary>This process owns the fake.</summary>
    private static ProgramCheck Trusted(uint processId) => new(Environment.ProcessPath, null);

    private sealed class FakeNotepadPlusPlus : IDisposable
    {
        private readonly MessageWindowThread thread;
        private readonly Lock gate = new();
        private (long Id, string Path)[] main = [];
        private (long Id, string Path)[] sub = [];
        private long current;

        public FakeNotepadPlusPlus()
        {
            ClassName = "BC-TEST Notepad++ " + Guid.NewGuid().ToString("N");
            thread = new MessageWindowThread("BC-TEST Notepad++", messageOnly: false, className: ClassName) { MessageHandler = Answer };
            ShowWindow(thread.Handle, 8);
        }

        public string ClassName { get; }

        public void SetDocuments((long Id, string Path)[] main, (long Id, string Path)[] sub, long current)
        {
            lock (gate)
            {
                this.main = main;
                this.sub = sub;
                this.current = current;
            }

            SetWindowText(thread.Handle, $"BC-TEST {current} - Notepad++");
        }

        public void Dispose() => thread.Dispose();

        private nint? Answer(uint message, nint wParam, nint lParam)
        {
            lock (gate)
            {
                switch (message)
                {
                    case NativeMethods.NPPM_GETNBOPENFILES:
                        return lParam switch { 0 => main.Length + sub.Length, 1 => main.Length, 2 => sub.Length, _ => 0 };
                    case NativeMethods.NPPM_GETBUFFERIDFROMPOS:
                        var view = lParam == 0 ? main : sub;
                        return wParam >= 0 && wParam < view.Length ? (nint)view[wParam].Id : 0;
                    case NativeMethods.NPPM_GETCURRENTBUFFERID:
                        return (nint)current;
                    case NativeMethods.NPPM_GETFULLPATHFROMBUFFERID:
                        var document = main.Concat(sub).FirstOrDefault(d => d.Id == wParam);
                        if (document.Path is null)
                        {
                            return -1;
                        }

                        if (lParam != 0)
                        {
                            // The "remote" buffer lives in this very process: copy like Notepad++'s lstrcpy, terminator included.
                            Marshal.Copy((document.Path + "\0").ToCharArray(), 0, lParam, document.Path.Length + 1);
                        }

                        return document.Path.Length;
                    default:
                        return null;
                }
            }
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(nint hWnd, int nCmdShow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SetWindowTextW")]
        private static extern bool SetWindowText(nint hWnd, string text);
    }
}

/// <summary>Its timers never fire: the tests call the work themselves.</summary>
internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset now = start;

    public void Advance(TimeSpan by) => now += by;

    public override DateTimeOffset GetUtcNow() => now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new NeverTimer();

    private sealed class NeverTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
