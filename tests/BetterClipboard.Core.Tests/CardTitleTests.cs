using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Search;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;
using Microsoft.Data.Sqlite;

namespace BetterClipboard.Core.Tests;

public sealed class CardTitleTests : IAsyncLifetime
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly ConcurrentQueue<ClipChangedEventArgs> events = new();
    private ClipStore store = null!;
    private ClipHistoryService service = null!;

    public ValueTask InitializeAsync()
    {
        store = temp.OpenStore();
        service = new ClipHistoryService(store, null, () => new CaptureRules { Retention = RetentionPolicy.Unlimited });
        service.Changed += (_, change) => events.Enqueue(change);
        service.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await service.DisposeAsync();
        temp.Dispose();
    }

    [Theory]
    [InlineData("  Weekly   report  ", "Weekly report")]
    [InlineData("line one\r\nline two\tthree", "line one line two three")]
    [InlineData("a\u0007b", "a b")]
    [InlineData("\u202Bשלום\u202C", "שלום")]
    [InlineData("a\u2066b\u2069c", "abc")]
    [InlineData("naïve café \U0001F642", "naïve café \U0001F642")]
    [InlineData("", null)]
    [InlineData("\r\n\t \u202B\u202C\u0007", null)]
    public void Normalize_KeepsOneLineOfVisibleText(string text, string? expected) => Assert.Equal(expected, CardTitles.Normalize(text));

    [Fact]
    public void Normalize_KeepsCharactersWhole()
    {
        Assert.Equal("a\uFFFDb", CardTitles.Normalize("a\uD800b"));

        const string Family = "\U0001F468\u200D\U0001F469\u200D\U0001F467";
        string families = CardTitles.Normalize(string.Concat(Enumerable.Repeat(Family, 120)))!;

        Assert.Equal(string.Concat(Enumerable.Repeat(Family, CardTitles.MaxLength)), families);
        Assert.Equal(new string('a', 99), CardTitles.Normalize(new string('a', 99) + " " + new string('b', 10)));
    }

    [Fact]
    public async Task ATitle_IsKeptBesideTheContent()
    {
        var item = await AddAsync("minutes of the meeting", 0);
        events.Clear();

        var titled = (await service.SetTitleAsync(item.Id, "  Weekly   report "))!;

        Assert.Equal("Weekly report", titled.Title);
        Assert.Equal("Weekly report", Assert.Single(events).Entry!.Title);
        Assert.Equal("Weekly report", Assert.Single(store.Query(new ClipQuery())).Title);
        Assert.Equal((item.ContentHash, item.Preview, item.LastUsedUtc), (titled.ContentHash, titled.Preview, titled.LastUsedUtc));
        using var json = JsonDocument.Parse(CliJson.Serialize(new CliResponse { Ok = true, Item = CliCommandProcessor.ToItem(titled) }));
        Assert.Equal("Weekly report", json.RootElement.GetProperty("item").GetProperty("title").GetString());

        Assert.Null((await service.SetTitleAsync(item.Id, " \r\n "))!.Title);
        Assert.Null(await service.SetTitleAsync(item.Id + 1000, "Work"));
    }

    [Fact]
    public async Task ATitle_SurvivesACopyAgainAndAnEdit()
    {
        var item = await AddAsync("draft of an email", 0);
        store.SetTitle(item.Id, "Email to Dana");

        Assert.Equal("Email to Dana", (await AddAsync("draft of an email", 10)).Title);
        var edited = await service.SaveEditAsync(Edit(item.Id, "final version of an email"));

        Assert.Equal(ClipEditOutcomeKind.InPlace, edited.Kind);
        Assert.Equal("Email to Dana", edited.Entry!.Title);
    }

    /// <summary>An edit can end in a text that another item holds already.</summary>
    [Fact]
    public async Task ATitle_GoesAlongWhenAnEditMerges_UnlessTheOtherItemHasOne()
    {
        var holder = await AddAsync("the same words", 0);
        var first = await AddAsync("almost the same words", 10);
        var second = await AddAsync("nearly the same words", 20);
        store.SetTitle(first.Id, "Keep this");
        store.SetTitle(second.Id, "Another name");

        Assert.Equal(ClipEditOutcomeKind.Merged, (await service.SaveEditAsync(Edit(first.Id, "the same words"))).Kind);
        Assert.Equal("Keep this", store.GetEntry(holder.Id)!.Title);
        await service.SaveEditAsync(Edit(second.Id, "the same words"));
        Assert.Equal("Keep this", store.GetEntry(holder.Id)!.Title);
    }

    [Fact]
    public async Task AnEditedCopy_IsNamedLikeTheOriginal_UnlessTheTextHasItsOwnName()
    {
        var original = await AddAsync("template v1", 0);
        var existing = await AddAsync("template v3", 5);
        store.SetTitle(original.Id, "Template");
        store.SetTitle(existing.Id, "Its own");

        var copy = await service.SaveEditAsync(Edit(original.Id, "template v2", asCopy: true));
        Assert.Equal(ClipEditOutcomeKind.Copied, copy.Kind);
        Assert.Equal("Template", copy.Entry!.Title);
        Assert.Equal("Template", store.GetEntry(original.Id)!.Title);
        await service.SaveEditAsync(Edit(original.Id, "template v3", asCopy: true));
        Assert.Equal("Its own", store.GetEntry(existing.Id)!.Title);
    }

    [Fact]
    public async Task Search_FindsByTheTitleToo()
    {
        var titled = await AddAsync("alpha text", 0);
        var other = await AddAsync("beta text with numbers", 1);
        store.SetTitle(titled.Id, "Quarterly numbers");

        Assert.Equal([titled.Id], Find("NUMBERS quarterly"));
        Assert.Equal([titled.Id], Find("alpha"));
        Assert.Equal([titled.Id], Find("Qu"));
        Assert.Equal([titled.Id], Find("qu numbers"));
        Assert.Equal([titled.Id], Find("quarterly alpha"));
        Assert.Empty(Find("quarterly beta"));
        Assert.Empty(store.Query(new ClipQuery { SearchText = "quarterly", Filter = ClipFilter.Images }));

        // One found by its title does not hide the ones found by their text.
        Assert.Equal([other.Id, titled.Id], Find("numbers"));

        store.SetTitle(titled.Id, null);
        Assert.Empty(Find("quarterly"));
        store.SetTitle(other.Id, "会议记录");
        Assert.Equal([other.Id], Find("会议"));
    }

    [Theory]
    [InlineData("quarterly", SearchOptions.MatchCase, false)]
    [InlineData("Quarterly", SearchOptions.MatchCase, true)]
    [InlineData("Quarter", SearchOptions.WholeWord, false)]
    [InlineData("Quarterly", SearchOptions.WholeWord, true)]
    [InlineData("^Quart", SearchOptions.Regex, true)]
    [InlineData("^numbers", SearchOptions.Regex, false)]
    public async Task Search_InTheTitleFollowsTheOptions(string search, SearchOptions options, bool found)
    {
        var item = await AddAsync("alpha text", 0);
        store.SetTitle(item.Id, "Quarterly numbers");
        Assert.Equal(found ? 1 : 0, Find(search, options).Length);
    }

    private long[] Find(string search, SearchOptions options = SearchOptions.None) =>
        [.. store.Query(new ClipQuery { SearchText = search, SearchOptions = options }).Select(entry => entry.Id)];

    private async Task<ClipEntry> AddAsync(string text, int minutes) => (await service.AddAsync(TestData.Text(text, TestData.Now.AddMinutes(minutes))))!;

    private static ClipEditRequest Edit(long id, string text, bool asCopy = false) => new(
        new ClipCapture { Formats = ClipEdits.TextFormats(text), CapturedAtUtc = TestData.Now.AddHours(1), Origin = ClipOrigin.Edited, Source = TestData.Notepad },
        id, asCopy);
}
