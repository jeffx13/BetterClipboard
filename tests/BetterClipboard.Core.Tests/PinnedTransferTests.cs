using System.Text;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class PinnedTransferTests : IAsyncLifetime
{
    private const string Password = "correct horse battery staple";

    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly TempDirectory otherTemp = TestData.NewTempDirectory();
    private ClipStore source = null!;
    private ClipStore target = null!;
    private ClipHistoryService history = null!;
    private CliCommandProcessor processor = null!;

    public ValueTask InitializeAsync()
    {
        source = NewStore(temp);
        target = NewStore(otherTemp);
        history = new ClipHistoryService(source, null, () => new CaptureRules { Retention = RetentionPolicy.Unlimited });
        history.Start();
        processor = new CliCommandProcessor(history, new NoClipboard(), null, () => new AppSettings(), () => null, "9.9.9");
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await history.DisposeAsync();
        otherTemp.Dispose();
        temp.Dispose();
    }

    [Fact]
    public void RoundTrip_KeepsFormatsPicturesTitlesGroupsAndOrder()
    {
        var rich = Add(PinnedAt(TestData.Rich("plain text of the rich clip", "<b>bold</b>"), -30));
        var picture = PinnedAt(TestData.Image(7, 300), -20);
        var thumbnail = new byte[] { 1, 2, 3, 4, 5 };
        var pictureEntry = Add(source, picture, new ImageAnalysis(40, 30, thumbnail, "pixel-hash-7"));
        var plain = Add(TestData.Text("zeta plain", TestData.Now.AddMinutes(-10), pin: true));
        Add(TestData.Text("not pinned", TestData.Now));

        Assert.NotNull(source.SetTitle(rich.Id, "My snippet \u4e2d"));
        var work = source.CreateGroup("Work", GroupIconCatalog.All[0].Glyph, TestData.Now);
        var home = source.CreateGroup("Home", GroupIconCatalog.All[1].Glyph, TestData.Now);
        Assert.True(source.AddToGroup(rich.Id, work.Id, TestData.Now));
        Assert.True(source.AddToGroup(rich.Id, home.Id, TestData.Now));
        Assert.True(source.AddToGroup(plain.Id, home.Id, TestData.Now));
        string file = Path.Combine(temp.Path, "pinned.bcpin");
        Assert.Equal(3, PinnedTransfer.Export(source, file, Password));
        var result = Import(target, file, Password, TestData.Now.AddDays(1));

        Assert.Equal(new PinnedImportResult(3, 0), result);
        var imported = TargetClips(new ClipQuery { Filter = ClipFilter.Pinned, Limit = 50 }).OrderBy(e => e.CreatedUtc).ToList();
        Assert.Equal(3, imported.Count);
        Assert.Equal(source.ReadPinned().Clips.Select(c => (c.ContentHash, c.PinnedUtc)), target.ReadPinned().Clips.Select(c => (c.ContentHash, c.PinnedUtc)));
        Assert.All(imported, e => Assert.True(e.IsPinned));

        var importedRich = imported.Single(e => e.ContentHash == rich.ContentHash);
        Assert.Equal(rich.CreatedUtc, importedRich.CreatedUtc);
        Assert.Equal(rich.LastUsedUtc, importedRich.LastUsedUtc);
        Assert.Equal("My snippet \u4e2d", importedRich.Title);
        Assert.Equal(rich.FormatNames, importedRich.FormatNames);
        Assert.Equal(source.GetFormats(rich.Id).Select(f => (f.Name, Convert.ToHexString(f.Data))), target.GetFormats(importedRich.Id).Select(f => (f.Name, Convert.ToHexString(f.Data))));
        Assert.Equal(["Home", "Work"], target.GetGroups().Where(g => importedRich.GroupIds.Contains(g.Id)).Select(g => g.Name).Order());

        var importedPicture = imported.Single(e => e.ContentHash == pictureEntry.ContentHash);
        Assert.Equal((40, 30), (importedPicture.ImageWidth, importedPicture.ImageHeight));
        Assert.Equal(thumbnail, target.GetThumbnail(importedPicture.Id));
        Assert.Equal(source.GetFormats(pictureEntry.Id)[0].Data, target.GetFormats(importedPicture.Id)[0].Data);

        var importedPlain = imported.Single(e => e.ContentHash == plain.ContentHash);
        Assert.Single(importedPlain.GroupIds);
        Assert.Equal(2, target.GetGroups().Count);
        Assert.DoesNotContain(TargetClips(new ClipQuery { Limit = 50 }), e => e.Preview == "not pinned");
    }

    [Fact]
    public void Import_SkipsWhatTheHistoryHolds()
    {
        Add(TestData.Text("one", TestData.Now.AddMinutes(-2), pin: true));
        Add(TestData.Text("two", TestData.Now.AddMinutes(-1), pin: true));
        string file = Export();
        Assert.Equal(new PinnedImportResult(2, 0), Import(target, file, Password, TestData.Now));

        Assert.Equal(new PinnedImportResult(0, 2), Import(target, file, Password, TestData.Now));
        Assert.Equal(2, target.GetStats().Count);

        var existing = TargetClips(new ClipQuery { Limit = 10 }).First(e => e.Preview == "one");
        Assert.True(target.SetPinned(existing.Id, false, TestData.Now));
        Assert.Equal(new PinnedImportResult(0, 1, 1), Import(target, file, Password, TestData.Now));
        Assert.True(target.GetEntry(existing.Id)!.IsPinned);
    }

    [Fact]
    public void Import_LeavesOutWhatIsForgottenForever()
    {
        Add(TestData.Text("BC-TEST password", TestData.Now, pin: true));
        Add(TestData.Text("BC-TEST note", TestData.Now, pin: true));
        target.ForgetText("BC-TEST password", null, TestData.Now);
        Assert.Equal(new PinnedImportResult(1, 0, 0, Forgotten: 1), Import(target, Export(), Password, TestData.Now));
        Assert.Equal("BC-TEST note", TargetClips(new ClipQuery()).Single().Preview);
    }

    [Fact]
    public void AGroupedItem_ComesAlongWithoutAPin()
    {
        var grouped = Add(TestData.Text("BC-TEST only grouped", TestData.Now.AddMinutes(-1)));
        Add(TestData.Text("BC-TEST neither", TestData.Now));
        var work = source.CreateGroup("Work", GroupIconCatalog.All[0].Glyph, TestData.Now);
        source.CreateGroup("Empty", GroupIconCatalog.All[1].Glyph, TestData.Now);
        Assert.True(source.AddToGroup(grouped.Id, work.Id, TestData.Now));
        string file = Export();
        var present = Add(target, TestData.Text("BC-TEST only grouped", TestData.Now));

        Assert.Equal(new PinnedImportResult(0, 0, 1), Import(target, file, Password, TestData.Now));
        target.Delete(present.Id, TestData.Now);
        Assert.Equal(new PinnedImportResult(1, 0), Import(target, file, Password, TestData.Now));

        var only = TargetClips(new ClipQuery()).Single();
        Assert.Equal(("BC-TEST only grouped", false, 1), (only.Preview, only.IsPinned, only.GroupIds.Count));
        Assert.Equal("Work", Assert.Single(target.GetGroups()).Name);
    }

    [Fact]
    public void Import_GivesAPresentClipThePinTitleAndGroups()
    {
        var titled = Add(TestData.Text("titled in the file", TestData.Now.AddMinutes(-2), pin: true));
        var kept = Add(TestData.Text("titled in both", TestData.Now.AddMinutes(-1), pin: true));
        Assert.NotNull(source.SetTitle(titled.Id, "From the file"));
        Assert.NotNull(source.SetTitle(kept.Id, "File's title"));
        var work = source.CreateGroup("Work", GroupIconCatalog.All[0].Glyph, TestData.Now);
        Assert.True(source.AddToGroup(titled.Id, work.Id, TestData.Now));
        string file = Export();

        var present = Add(target, TestData.Text("titled in the file", TestData.Now.AddMinutes(-5)));
        var own = Add(target, TestData.Text("titled in both", TestData.Now.AddMinutes(-4)));
        Assert.NotNull(target.SetTitle(own.Id, "Mine"));
        Assert.Equal((false, false), (present.IsPinned, own.IsPinned));

        Assert.Equal(new PinnedImportResult(0, 0, 2), Import(target, file, Password, TestData.Now));

        var gained = target.GetEntry(present.Id)!;
        Assert.True(gained.IsPinned);
        Assert.Equal("From the file", gained.Title);
        Assert.Equal(["Work"], target.GetGroups().Where(g => gained.GroupIds.Contains(g.Id)).Select(g => g.Name));
        var mine = target.GetEntry(own.Id)!;
        Assert.True(mine.IsPinned);
        Assert.Equal("Mine", mine.Title);
        Assert.Equal(2, target.GetStats().Count);

        Assert.Equal(new PinnedImportResult(0, 2), Import(target, file, Password, TestData.Now));
    }

    [Fact]
    public void Import_LiftsATombstone()
    {
        var entry = Add(TestData.Text("deleted once", TestData.Now, pin: true));
        string file = Export();
        Import(target, file, Password, TestData.Now);
        var imported = TargetClips(new ClipQuery { Limit = 10 }).Single();
        Assert.True(target.Delete(imported.Id, TestData.Now));

        Assert.Equal(1, Import(target, file, Password, TestData.Now).Added);
        Assert.Equal(entry.ContentHash, TargetClips(new ClipQuery { Limit = 10 }).Single().ContentHash);
    }

    [Fact]
    public void WrongPassword_ImportsNothing()
    {
        Add(TestData.Text("secret", TestData.Now, pin: true));
        string file = Export();

        AssertFails(PinnedTransferError.WrongPasswordOrDamaged, () => Import(target, file, "Correct horse battery staple", TestData.Now));
        Assert.Equal(0, target.GetStats().Count);
        AssertFails(PinnedTransferError.NoPassword, () => Import(target, file, string.Empty, TestData.Now));

        string other = Path.Combine(temp.Path, "other.txt");
        File.WriteAllText(other, "just some text, longer than the header of an export file would be, to be sure of it");
        AssertFails(PinnedTransferError.NotAnExport, () => Import(target, other, Password, TestData.Now));
        Assert.Equal(0, target.GetStats().Count);
    }

    [Fact]
    public void DamagedFile_ImportsNothing()
    {
        Add(TestData.Text("a", TestData.Now.AddMinutes(-1), pin: true));
        Add(TestData.Text("b", TestData.Now, pin: true));
        string file = Export();
        byte[] bytes = File.ReadAllBytes(file);

        foreach (int length in new[] { 0, 5, 20, 49, 60, bytes.Length / 2, bytes.Length - 1 })
        {
            string cut = Path.Combine(temp.Path, $"cut{length}.bcpin");
            File.WriteAllBytes(cut, bytes[..length]);
            var error = Assert.Throws<PinnedTransferException>(() => Import(target, cut, Password, TestData.Now)).Error;
            Assert.True(error is PinnedTransferError.NotAnExport or PinnedTransferError.Damaged);
        }

        foreach (int index in new[] { 20, 80, bytes.Length - 1 })
        {
            var changed = (byte[])bytes.Clone();
            changed[index] ^= 0x01;
            string path = Path.Combine(temp.Path, $"changed{index}.bcpin");
            File.WriteAllBytes(path, changed);
            AssertFails(PinnedTransferError.WrongPasswordOrDamaged, () => Import(target, path, Password, TestData.Now));
        }

        Assert.Equal(0, target.GetStats().Count);
        Assert.Equal(2, Import(target, file, Password, TestData.Now).Added);
    }

    [Fact]
    public void File_HasAVersionedHeaderAndHidesItsContent()
    {
        Add(TestData.Text("a distinctive sentence about pelicans", TestData.Now, pin: true));
        byte[] a = File.ReadAllBytes(Export("first.bcpin"));
        byte[] b = File.ReadAllBytes(Export("second.bcpin"));

        Assert.Equal("BCPINNED", Encoding.ASCII.GetString(a, 0, 8));
        Assert.Equal(1, a[8]);
        Assert.True(BitConverter.ToInt32(a, 9) >= 600_000);
        Assert.False(a.AsSpan(13, 16).SequenceEqual(b.AsSpan(13, 16)), "the salt is fresh");
        Assert.False(a.AsSpan(29, 12).SequenceEqual(b.AsSpan(29, 12)), "the nonce is fresh");
        Assert.DoesNotContain("pelicans", Encoding.UTF8.GetString(a), StringComparison.Ordinal);
        Assert.DoesNotContain("pelicans", Encoding.Unicode.GetString(a), StringComparison.Ordinal);

        var newer = (byte[])a.Clone();
        newer[8] = 2;
        AssertFails(PinnedTransferError.UnsupportedVersion, () => PinnedTransfer.Open(newer, Password));
        var cheap = (byte[])a.Clone();
        BitConverter.GetBytes(1_000).CopyTo(cheap, 9);
        AssertFails(PinnedTransferError.Damaged, () => PinnedTransfer.Open(cheap, Password));
    }

    [Fact]
    public async Task Service_ExportsAndImports()
    {
        long kept = (await history.AddAsync(TestData.Text("kept", TestData.Now, pin: true)))!.Id;
        string file = Path.Combine(temp.Path, "service.bcpin");
        File.WriteAllText(file, "old");

        Assert.Equal(1, await history.ExportPinnedAsync(file, Password));
        Assert.Equal(PinnedTransferError.WrongPasswordOrDamaged, (await Assert.ThrowsAsync<PinnedTransferException>(() => history.ImportPinnedAsync(file, "nope"))).Error);
        Assert.Equal(1, (await history.GetStatsAsync()).Count);

        Assert.Equal(new PinnedImportResult(0, 1), await history.ImportPinnedAsync(file, Password));

        // Deleted a moment ago, and it could still be brought back: the import does.
        await history.DeleteLaterAsync([kept], batch: 1);
        Assert.Equal(new PinnedImportResult(0, 0, Updated: 1), await history.ImportPinnedAsync(file, Password));
        await history.DeletePendingAsync();
        Assert.Equal(1, (await history.GetStatsAsync()).Count);
    }

    [Fact]
    public void Arguments_ExportAndImport()
    {
        var export = Parse("export", "pinned.bcpin", "--password-stdin");
        Assert.Equal(CliCommands.Export, export.Request!.Command);
        Assert.Equal("pinned.bcpin", export.Request.Path);
        Assert.True(export.PasswordFromStdin);
        Assert.Null(export.Request.Password);

        var import = Parse("import", "pinned.bcpin");
        Assert.Equal(CliCommands.Import, import.Request!.Command);
        Assert.False(import.PasswordFromStdin);

        Assert.NotNull(Parse("export").Error);
        Assert.NotNull(Parse("import", "a", "b").Error);
        Assert.Contains("never taken from an argument", Parse("export", "f", "--password", "secret").Error, StringComparison.Ordinal);
        Assert.Contains("never taken from an argument", Parse("import", "f", "--password=secret").Error, StringComparison.Ordinal);
        Assert.Contains("--password-stdin", Parse("list", "--password-stdin").Error, StringComparison.Ordinal);
        Assert.Contains("bclip export <FILE>", CliArguments.Help(CliCommands.Export), StringComparison.Ordinal);
        Assert.Contains("export <FILE>", CliArguments.Help(null), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commands_ExportAndImport()
    {
        string file = Path.Combine(temp.Path, "cli.bcpin");
        var empty = await Run(CliCommands.Export, file, Password);
        Assert.Equal(CliErrorCodes.NotFound, empty.ErrorCode);
        Assert.False(File.Exists(file));

        await history.AddAsync(TestData.Text("pinned text", TestData.Now, pin: true));
        var exported = await Run(CliCommands.Export, file, Password);
        Assert.True(exported.Ok, exported.Error);
        Assert.Contains("Exported 1 item", exported.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, exported.Message ?? string.Empty, StringComparison.Ordinal);

        var wrong = await Run(CliCommands.Import, file, "wrong");
        Assert.Equal(CliErrorCodes.TransferFailed, wrong.ErrorCode);
        Assert.Contains("password is wrong", wrong.Error, StringComparison.Ordinal);

        var again = await Run(CliCommands.Import, file, Password);
        Assert.True(again.Ok, again.Error);
        Assert.Contains("1 already in the history", again.Message, StringComparison.Ordinal);

        Assert.Equal(CliErrorCodes.BadRequest, (await Run(CliCommands.Import, "relative.bcpin", Password)).ErrorCode);
        Assert.Equal(CliErrorCodes.BadRequest, (await Run(CliCommands.Import, file, null)).ErrorCode);
        Assert.Equal(CliErrorCodes.TransferFailed, (await Run(CliCommands.Import, Path.Combine(temp.Path, "missing.bcpin"), Password)).ErrorCode);
    }

    private IReadOnlyList<ClipEntry> TargetClips(ClipQuery query) => target.Query(query, TestContext.Current.CancellationToken);

    private string Export(string name = "pinned.bcpin")
    {
        string file = Path.Combine(temp.Path, name);
        PinnedTransfer.Export(source, file, Password);
        return file;
    }

    private static PinnedImportResult Import(ClipStore store, string path, string password, DateTimeOffset now) =>
        PinnedTransfer.Apply(store, PinnedTransfer.Read(path, password), now);

    private static void AssertFails(PinnedTransferError expected, Action action) =>
        Assert.Equal(expected, Assert.Throws<PinnedTransferException>(action).Error);

    private static ClipCapture PinnedAt(ClipCapture capture, int minutes) => new()
    {
        Formats = capture.Formats,
        Source = capture.Source,
        Pin = true,
        CapturedAtUtc = TestData.Now.AddMinutes(minutes),
    };

    private Task<CliResponse> Run(string command, string path, string? password) =>
        processor.ExecuteAsync(new CliRequest { Command = command, Path = path, Password = password }, CancellationToken.None);

    private static CliInvocation Parse(params string[] args) => CliArguments.Parse(args, TestData.Now);

    private static ClipStore NewStore(TempDirectory directory)
    {
        var store = directory.OpenStore();
        return store;
    }

    private ClipEntry Add(ClipCapture capture) => Add(source, capture);

    private static ClipEntry Add(ClipStore store, ClipCapture capture, ImageAnalysis? analysis = null) =>
        store.Upsert(capture, ContentClassifier.Classify(capture)!, analysis, bumpIfExists: true)!.Entry;

    private sealed class NoClipboard : IClipboardWriter
    {
        public Task WriteAsync(IReadOnlyList<ClipFormatData> formats) => throw new InvalidOperationException("No clipboard in this test.");
    }
}
