using System.Security.Cryptography;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Tests;

public sealed class PictureTextTests : IAsyncLifetime
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private ClipStore store = null!;
    private ClipHistoryService service = null!;
    private int reads;
    private Func<long, CancellationToken, Task<string>> reader = (_, _) => Task.FromResult(string.Empty);

    public ValueTask InitializeAsync()
    {
        Open();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await service.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public void SetPictureText_KeepsUnreadEmptyAndTextApart()
    {
        var picture = AddPicture(1);
        var text = Add(TestData.Text("BC-TEST plain text"));
        Assert.Null(picture.PictureText);

        Assert.Equal(string.Empty, store.SetPictureText(picture.Id, string.Empty)!.PictureText);
        Assert.Equal(string.Empty, store.GetEntry(picture.Id)!.PictureText);
        Assert.Equal("Hello\n你好", store.SetPictureText(picture.Id, "Hello\n你好")!.PictureText);
        Assert.Equal("Hello\n你好", store.GetEntry(picture.Id)!.PictureText);

        Assert.Null(store.SetPictureText(text.Id, "no picture"));
        Assert.Null(store.GetEntry(text.Id)!.PictureText);
        Assert.Null(store.SetPictureText(9999, "gone"));
    }

    [Fact]
    public void FindUnreadPictures_ListsPicturesWithoutText()
    {
        var older = AddPicture(1, TestData.Now.AddMinutes(-5));
        var newer = AddPicture(2, TestData.Now);
        var read = AddPicture(3, TestData.Now.AddMinutes(-1));
        Add(TestData.Text("BC-TEST not a picture"));
        store.SetPictureText(read.Id, string.Empty);

        Assert.Equal([newer.Id, older.Id], store.FindUnreadPictures(10));
        Assert.Equal([newer.Id], store.FindUnreadPictures(1));
    }

    [Fact]
    public async Task Column_AddedToAnOlderStore()
    {
        var picture = AddPicture(1);
        await service.DisposeAsync();
        using (var connection = new SqliteConnection($"Data Source={temp.DatabasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP INDEX ix_clips_picture_unread; DROP INDEX ix_clips_picture_text; ALTER TABLE clips DROP COLUMN picture_text;";
            command.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        Open();

        Assert.Null(store.GetEntry(picture.Id)!.PictureText);
        Assert.Equal([picture.Id], store.FindUnreadPictures(5));
        Assert.Equal("after", store.SetPictureText(picture.Id, "after")!.PictureText);
    }

    [Fact]
    public void PictureText_IsEncryptedLikeTheRest()
    {
        const string Marker = "TopSecretPictureMarker-5c1e";
        string path = Path.Combine(temp.Path, "encrypted.db");
        var encrypted = new ClipStore(path, RandomNumberGenerator.GetBytes(ClipStore.KeyLength));
        encrypted.Initialize();
        encrypted.SetPictureTextSearchable(true);
        var capture = Picture(9, TestData.Now);
        var entry = encrypted.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true)!.Entry;
        encrypted.SetPictureText(entry.Id, Marker + " שלום");

        foreach (bool poolsCleared in new[] { false, true })
        {
            if (poolsCleared)
            {
                SqliteConnection.ClearAllPools();
            }

            foreach (var file in Directory.GetFiles(temp.Path, "encrypted.db*"))
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                var bytes = copy.ToArray();
                Assert.DoesNotContain(Marker, System.Text.Encoding.Latin1.GetString(bytes));
                Assert.DoesNotContain(Marker, System.Text.Encoding.Unicode.GetString(bytes));
            }
        }
    }

    [Fact]
    public void Search_FollowsTheSetting()
    {
        store.SetPictureTextSearchable(true);
        var picture = AddPicture(1);
        var other = AddPicture(2);
        store.SetPictureText(picture.Id, "Quarterly invoice\n你好世界");
        store.SetPictureText(other.Id, "unrelated words");

        Assert.Equal([picture.Id], Ids("invoice"));
        Assert.Equal([picture.Id], Ids("qu"));
        Assert.Equal([picture.Id], Ids("nhsj", SearchOptions.Pinyin));
        Assert.Equal([picture.Id], Ids("invoce", SearchOptions.Fuzzy));

        Assert.Equal(2, store.SetPictureTextSearchable(false));
        Assert.Empty(Ids("invoice"));
        Assert.Empty(Ids("qu"));
        Assert.Empty(Ids("nhsj", SearchOptions.Pinyin));
        Assert.Empty(Ids("invoce", SearchOptions.Fuzzy));
        Assert.Equal("Quarterly invoice\n你好世界", store.GetEntry(picture.Id)!.PictureText);

        var third = AddPicture(3);
        store.SetPictureText(third.Id, "scribbled whiteboard");
        Assert.Empty(Ids("whiteboard"));
        Assert.Equal(3, store.SetPictureTextSearchable(true));
        Assert.Equal([third.Id], Ids("whiteboard"));
        Assert.Equal([picture.Id], Ids("invoice"));
        Assert.Equal(0, store.SetPictureTextSearchable(true));
    }

    [Fact]
    public void LiveCopy_KeepsThePictureTextInTheSearch()
    {
        store.SetPictureTextSearchable(true);
        var picture = AddPicture(1);
        store.SetPictureText(picture.Id, "whiteboard sketch");

        Add(Picture(1, TestData.Now.AddMinutes(3)));

        Assert.Equal([picture.Id], Ids("whiteboard"));
        Assert.Equal("whiteboard sketch", store.GetEntry(picture.Id)!.PictureText);
    }

    [Fact]
    public async Task GetPictureText_ReadsOnceAndStores()
    {
        var withText = await AddPictureAsync(1);
        var blank = await AddPictureAsync(2);
        var updates = new List<long>();
        service.Changed += (_, e) =>
        {
            if (e.Kind == ClipChangeKind.Updated)
            {
                lock (updates)
                {
                    updates.Add(e.EntryId!.Value);
                }
            }
        };
        reader = (id, _) => Task.FromResult(id == withText.Id ? "  Hello 世界 \n" : string.Empty);

        var first = await service.GetPictureTextAsync(withText.Id, TestContext.Current.CancellationToken);
        Assert.Equal(new PictureTextResult(PictureTextOutcome.Text, "Hello 世界"), first);
        Assert.Equal(first, await service.GetPictureTextAsync(withText.Id, TestContext.Current.CancellationToken));
        Assert.Equal("Hello 世界", store.GetEntry(withText.Id)!.PictureText);
        Assert.Equal(1, reads);

        var none = await service.GetPictureTextAsync(blank.Id, TestContext.Current.CancellationToken);
        Assert.Equal(PictureTextOutcome.NothingFound, none.Outcome);
        Assert.Equal(PictureTextOutcome.NothingFound, (await service.GetPictureTextAsync(blank.Id, TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(string.Empty, store.GetEntry(blank.Id)!.PictureText);
        Assert.Equal(2, reads);

        lock (updates)
        {
            Assert.Equal([withText.Id], updates);
        }
    }

    [Fact]
    public async Task GetPictureText_ReportsEachOutcome()
    {
        var picture = await AddPictureAsync(1);
        var text = await service.AddAsync(TestData.Text("BC-TEST not a picture"));

        reader = (_, _) => throw new NotSupportedException("no language");
        var noLanguage = await service.GetPictureTextAsync(picture.Id, TestContext.Current.CancellationToken);
        Assert.Equal(PictureTextResult.NoLanguage, noLanguage);
        Assert.Contains("Language & region", noLanguage.Problem());

        reader = (_, _) => throw new InvalidOperationException("cannot decode");
        var failed = await service.GetPictureTextAsync(picture.Id, TestContext.Current.CancellationToken);
        Assert.Equal(PictureTextResult.Failed, failed);
        Assert.NotNull(failed.Problem());
        Assert.Null(store.GetEntry(picture.Id)!.PictureText);

        Assert.Equal(PictureTextResult.Failed, await service.GetPictureTextAsync(text!.Id, TestContext.Current.CancellationToken));
        Assert.Equal(PictureTextResult.Failed, await service.GetPictureTextAsync(9999, TestContext.Current.CancellationToken));
        var wired = service.PictureReader;
        service.PictureReader = null;
        Assert.Equal(PictureTextResult.Failed, await service.GetPictureTextAsync(picture.Id, TestContext.Current.CancellationToken));
        service.PictureReader = wired;

        var words = new[] { PictureTextResult.NothingFound.Problem(), noLanguage.Problem(), failed.Problem(), PictureTextResult.ReadingMessage() };
        Assert.Equal(4, words.Distinct().Count());
        Assert.All(words, Assert.NotNull);

        reader = (_, _) => Task.FromResult("found");
        Assert.Equal("found", (await service.GetPictureTextAsync(picture.Id, TestContext.Current.CancellationToken)).Text);
    }

    [Fact]
    public async Task GetPictureText_PropagatesCancellation()
    {
        var picture = await AddPictureAsync(1);
        reader = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return string.Empty;
        };
        using var cancel = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetPictureTextAsync(picture.Id, cancel.Token));
        Assert.Null(store.GetEntry(picture.Id)!.PictureText);
    }

    [Fact]
    public async Task SetPictureTextSearchable_RaisesAResetWhenSomethingChanged()
    {
        var picture = await AddPictureAsync(1);
        reader = (_, _) => Task.FromResult("whiteboard");
        await service.SetPictureTextSearchableAsync(true);
        await service.GetPictureTextAsync(picture.Id, TestContext.Current.CancellationToken);
        Assert.Equal([picture.Id], Ids("whiteboard"));

        int resets = 0;
        service.Changed += (_, e) => resets += e.Kind == ClipChangeKind.Reset ? 1 : 0;
        await service.SetPictureTextSearchableAsync(false);
        Assert.Empty(Ids("whiteboard"));
        Assert.Equal(1, resets);
        await service.SetPictureTextSearchableAsync(false);
        Assert.Equal(1, resets);
    }

    [Fact]
    public async Task Backfill_ReadsWhileEnabledAndThePanelIsClosed()
    {
        var old = await AddPictureAsync(1, TestData.Now.AddMinutes(-10));
        var older = await AddPictureAsync(2, TestData.Now.AddMinutes(-20));
        var order = new List<long>();
        reader = (id, _) =>
        {
            lock (order)
            {
                order.Add(id);
            }

            return Task.FromResult($"text of {id}");
        };
        using var backfill = new PictureTextBackfill(service, TimeSpan.Zero);

        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Equal(0, reads);

        backfill.SetPanelOpen(true);
        backfill.SetEnabled(true);
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Equal(0, reads);
        backfill.SetPanelOpen(false);
        await WaitUntilAsync(() => store.FindUnreadPictures(10).Count == 0);
        Assert.Equal([old.Id, older.Id], order);
        Assert.Equal($"text of {old.Id}", store.GetEntry(old.Id)!.PictureText);

        backfill.SetEnabled(false);
        var fresh = await AddPictureAsync(3);
        backfill.Add(fresh.Id);
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Null(store.GetEntry(fresh.Id)!.PictureText);

        backfill.SetEnabled(true);
        await WaitUntilAsync(() => store.GetEntry(fresh.Id)!.PictureText is not null);
    }

    [Fact]
    public async Task Backfill_LetsGoOfAPictureWhenThePanelOpensAndSkipsFailures()
    {
        var slow = await AddPictureAsync(1, TestData.Now.AddMinutes(-1));
        var broken = await AddPictureAsync(2, TestData.Now);
        var other = await AddPictureAsync(3, TestData.Now.AddMinutes(-2));
        var started = new TaskCompletionSource();
        var hold = true;
        var brokenTries = 0;
        reader = async (id, token) =>
        {
            if (id == broken.Id)
            {
                Interlocked.Increment(ref brokenTries);
                throw new InvalidOperationException("cannot decode");
            }

            if (id == slow.Id && Volatile.Read(ref hold))
            {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }

            return $"text of {id}";
        };
        using var backfill = new PictureTextBackfill(service, TimeSpan.Zero);
        backfill.SetEnabled(true);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        backfill.SetPanelOpen(true);
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Null(store.GetEntry(slow.Id)!.PictureText);

        Volatile.Write(ref hold, false);
        backfill.SetPanelOpen(false);
        await WaitUntilAsync(() => store.GetEntry(slow.Id)!.PictureText is not null && store.GetEntry(other.Id)!.PictureText is not null);
        Assert.Null(store.GetEntry(broken.Id)!.PictureText);
        Assert.Equal(1, Volatile.Read(ref brokenTries));
    }

    private void Open()
    {
        store = new ClipStore(temp.DatabasePath);
        store.Initialize();
        service = new ClipHistoryService(store, null, () => new CaptureRules { Retention = RetentionPolicy.Unlimited })
        {
            PictureReader = (id, token) =>
            {
                Interlocked.Increment(ref reads);
                return reader(id, token);
            },
        };
        service.Start();
    }

    private ClipEntry Add(ClipCapture capture) => store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true)!.Entry;

    private static ClipCapture Picture(byte seed, DateTimeOffset at)
    {
        var template = TestData.Image(seed);
        return new ClipCapture { Formats = template.Formats, CapturedAtUtc = at, Source = template.Source };
    }

    private ClipEntry AddPicture(byte seed, DateTimeOffset? at = null) => Add(Picture(seed, at ?? TestData.Now));

    private async Task<ClipEntry> AddPictureAsync(byte seed, DateTimeOffset? at = null) =>
        (await service.AddAsync(Picture(seed, at ?? TestData.Now)))!;

    private long[] Ids(string search, SearchOptions options = SearchOptions.None) =>
        [.. store.Query(new ClipQuery { SearchText = search, SearchOptions = options, RankedAt = TestData.Now }, TestContext.Current.CancellationToken).Select(e => e.Id)];

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The background reading did not get there.");
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
