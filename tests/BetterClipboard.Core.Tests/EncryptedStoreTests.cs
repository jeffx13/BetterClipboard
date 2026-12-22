using System.Security.Cryptography;
using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Security;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class EncryptedStoreTests : IDisposable
{
    private const string Marker = "TopSecretClipboardMarker-7f3a";

    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly List<ClipStore> opened = [];

    public void Dispose()
    {
        opened.ForEach(store => store.Dispose());
        temp.Dispose();
    }

    [Fact]
    public void Store_WritesNothingReadable()
    {
        var store = temp.OpenStore(NewKey());
        Add(store, Marker + " שלום עולם");
        AssertUnreadable(temp.Path); // fresh writes are in SQLite's side files
        store.Dispose();
        AssertUnreadable(temp.Path);
    }

    [Fact]
    public void Store_OpensAndSearchesWithItsKeyOnly()
    {
        byte[] key = NewKey();
        Add(temp.OpenStore(key), "The Windows Clipboard forgets");
        Assert.Equal("The Windows Clipboard forgets", temp.OpenStore(key).Query(new ClipQuery { SearchText = "BOARD" }).Single().Preview);

        Assert.Throws<HistoryUnreadableException>(() => temp.OpenStore(NewKey()));
        Assert.Throws<HistoryUnreadableException>(() => temp.OpenStore());
        File.Move(temp.DatabasePath, temp.DatabasePath + ".moved"); // no failed attempt still holds it
    }

    [Fact]
    public void Store_RefusesAKeyOfAnotherLength() => Assert.Throws<ArgumentException>(() => new ClipStore(temp.DatabasePath, new byte[16]));

    [Fact]
    public void History_IsMadeOnceForEachPc()
    {
        var first = Open("one");
        Assert.True(first.CreatedKey);
        Assert.Null(first.SetAside);
        Add(first.Store, Marker);
        first.Store.Dispose();
        AssertUnreadable(first.StoreDirectory);

        var again = Open("one");
        Assert.False(again.CreatedKey);
        Assert.Equal(Marker, again.Store.Query(new ClipQuery()).Single().Preview);

        var other = Open("two");
        Assert.NotEqual(first.StoreDirectory, other.StoreDirectory);
        Assert.Empty(other.Store.Query(new ClipQuery()));
    }

    [Fact]
    public void History_WithALostKey_IsSetAsideAndStartsAnew()
    {
        Add(Open("one").Store, Marker);
        CloseAll();
        var sealedElsewhere = Open("one", new FakeKeyProtector { FailUnprotect = true });
        AssertStartedAnew(sealedElsewhere);

        CloseAll();
        File.Delete(Path.Combine(sealedElsewhere.StoreDirectory, MachineBoundHistory.KeyFileName));
        var missing = Open("one"); // in the same second
        AssertStartedAnew(missing);
        Assert.NotEqual(sealedElsewhere.SetAside, missing.SetAside);

        static void AssertStartedAnew(MachineBoundHistoryResult result)
        {
            Assert.True(result.CreatedKey);
            Assert.NotEmpty(result.Reason!);
            Assert.True(File.Exists(Path.Combine(result.SetAside!, MachineBoundHistory.DatabaseFileName)));
            Assert.Empty(result.Store.Query(new ClipQuery()));
        }
    }

    [Fact]
    public void History_WithAKeyInUse_IsNotGivenUp()
    {
        var first = Open("one");
        Add(first.Store, Marker);
        CloseAll();
        using (new FileStream(Path.Combine(first.StoreDirectory, MachineBoundHistory.KeyFileName), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<IOException>(() => Open("one"));
        }

        var later = Open("one");
        Assert.Null(later.SetAside);
        Assert.Equal(Marker, later.Store.Query(new ClipQuery()).Single().Preview);
    }

    private MachineBoundHistoryResult Open(string pc, FakeKeyProtector? protector = null)
    {
        var binding = MachineBinding.Derive(Uuid.V5(Guid.Empty, pc).ToString(), "S-1-5-21-1-2-3-1001");
        var result = MachineBoundHistory.Open(new AppPaths(temp.Path), protector ?? new FakeKeyProtector(), binding, TestData.Now);
        opened.Add(result.Store);
        return result;
    }

    private void CloseAll() => opened.ForEach(store => store.Dispose());

    private static byte[] NewKey() => RandomNumberGenerator.GetBytes(ClipStore.KeyLength);

    private static void Add(ClipStore store, string text)
    {
        var capture = TestData.Text(text);
        store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true);
    }

    private static void AssertUnreadable(string folder)
    {
        byte[][] secrets = [Encoding.UTF8.GetBytes(Marker), Encoding.Unicode.GetBytes(Marker), Encoding.UTF8.GetBytes("שלום")];
        foreach (string file in Directory.GetFiles(folder, "history.db*"))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            Assert.All(secrets, secret => Assert.True(bytes.AsSpan().IndexOf(secret) < 0, $"{Path.GetFileName(file)} is readable."));
        }
    }
}
