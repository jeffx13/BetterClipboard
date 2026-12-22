using System.Collections.ObjectModel;
using System.Collections.Specialized;
using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

public sealed class CollectionPatchTests
{
    [Fact]
    public void Apply_SameList_RaisesNothing()
    {
        var (items, cards) = Make(5);
        var log = Record(items);

        CollectionPatch.Apply(items, cards);

        Assert.Empty(log);
        Assert.Equal(cards, items);
    }

    [Fact]
    public void Apply_NewCopyOnAFullPage_InsertsOneAndRemovesOne()
    {
        var (items, cards) = Make(5);
        var log = Record(items);
        var fresh = new Card("new");
        var wanted = new[] { fresh }.Concat(cards.Take(4)).ToArray();

        CollectionPatch.Apply(items, wanted);

        Assert.Equal(wanted, items);
        Assert.Equal([NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Add], log.Select(e => e.Action));
    }

    [Fact]
    public void Apply_ItemUsedAgain_MovesIt()
    {
        var (items, cards) = Make(5);
        var log = Record(items);
        var wanted = new[] { cards[3], cards[0], cards[1], cards[2], cards[4] };

        CollectionPatch.Apply(items, wanted);

        Assert.Equal(wanted, items);
        Assert.Equal([NotifyCollectionChangedAction.Move], log.Select(e => e.Action));
    }

    [Fact]
    public void Apply_ItemDeleted_RemovesIt()
    {
        var (items, cards) = Make(5);
        var log = Record(items);
        var wanted = new[] { cards[0], cards[1], cards[3], cards[4] };

        CollectionPatch.Apply(items, wanted);

        Assert.Equal(wanted, items);
        Assert.Equal([NotifyCollectionChangedAction.Remove], log.Select(e => e.Action));
    }

    [Fact]
    public void Apply_DisjointAndEmptyLists_EndExactlyAsWanted()
    {
        var (items, _) = Make(4);
        var (_, other) = Make(3);

        CollectionPatch.Apply(items, other);
        Assert.Equal(other, items);

        CollectionPatch.Apply(items, []);
        Assert.Empty(items);

        CollectionPatch.Apply(items, other);
        Assert.Equal(other, items);
    }

    [Fact]
    public void Apply_MatchesByReferenceNotByEquals()
    {
        var old = new Card("a");
        var items = new ObservableCollection<Card> { old };
        var equal = new Card("a");
        Assert.Equal(old, equal);

        CollectionPatch.Apply(items, [equal]);

        Assert.Same(equal, Assert.Single(items));
    }

    [Fact]
    public void Apply_DuplicateInCollection_EndsOnce()
    {
        var a = new Card("a");
        var b = new Card("b");
        var items = new ObservableCollection<Card> { a, b, a };

        CollectionPatch.Apply(items, [b, a]);

        Assert.Equal([b, a], items);
    }

    [Fact]
    public void Apply_BadWantedList_ThrowsAndChangesNothing()
    {
        var (items, cards) = Make(3);
        var before = items.ToArray();

        Assert.Throws<ArgumentException>(() => CollectionPatch.Apply(items, [cards[0], cards[0]]));
        Assert.Throws<ArgumentException>(() => CollectionPatch.Apply(items, [cards[0], null!]));
        Assert.Equal(before, items);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(42)]
    [InlineData(2026)]
    public void Apply_RandomChanges_EndExactlyAsWanted(int seed)
    {
        var random = new Random(seed);
        for (int round = 0; round < 200; round++)
        {
            var pool = Enumerable.Range(0, 30).Select(i => new Card($"c{i}")).ToArray();
            var items = new ObservableCollection<Card>(pool.OrderBy(_ => random.Next()).Take(random.Next(0, 25)));
            var wanted = pool.OrderBy(_ => random.Next()).Take(random.Next(0, 25)).ToArray();
            var log = Record(items);
            int clearAndRefill = items.Count + wanted.Length;

            CollectionPatch.Apply(items, wanted);

            Assert.Equal(wanted, items);
            Assert.True(log.Count <= clearAndRefill, $"round {round}: {log.Count} changes, more than {clearAndRefill}");
        }
    }

    private static (ObservableCollection<Card> Items, Card[] Cards) Make(int count)
    {
        var cards = Enumerable.Range(0, count).Select(i => new Card($"card {i}")).ToArray();
        return (new ObservableCollection<Card>(cards), cards);
    }

    private static List<NotifyCollectionChangedEventArgs> Record(ObservableCollection<Card> items)
    {
        var log = new List<NotifyCollectionChangedEventArgs>();
        items.CollectionChanged += (_, e) => log.Add(e);
        return log;
    }

    /// <summary>Two cards with the same name are equal, but not the same.</summary>
    private sealed record Card(string Name);
}
