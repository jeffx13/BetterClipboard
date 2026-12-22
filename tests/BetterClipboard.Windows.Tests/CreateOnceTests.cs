using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Tests;

public sealed class CreateOnceTests
{
    /// <summary>As when Win+V is pressed again while the first summon still creates its window.</summary>
    [Fact]
    public void ACallDuringTheCreation_StoresFirst_AndTheOuterInstanceIsDiscarded()
    {
        Instance? field = null;
        Instance? inner = null;
        var discarded = new List<Instance>();

        var outer = CreateOnce.Get(
            ref field,
            () =>
            {
                inner = CreateOnce.Get(ref field, () => new Instance(2), discarded.Add);
                return new Instance(1);
            },
            discarded.Add);

        Assert.NotNull(inner);
        Assert.Same(inner, outer);
        Assert.Same(inner, field);
        Assert.Equal(2, inner.Number);
        Assert.Equal(1, Assert.Single(discarded).Number);
    }

    [Fact]
    public async Task RacingThreads_GetOneInstance_AndTheOthersAreDiscarded()
    {
        const int Racers = 8;
        Instance? field = null;
        int created = 0;
        var discarded = new System.Collections.Concurrent.ConcurrentBag<Instance>();
        using var start = new ManualResetEventSlim();
        using var allCreating = new CountdownEvent(Racers);

        var racers = Enumerable.Range(0, Racers).Select(_ => Task.Run(() =>
        {
            start.Wait(TestContext.Current.CancellationToken);
            return CreateOnce.Get(
                ref field,
                () =>
                {
                    // Every racer is inside its creation before any of them stores: the store is the race.
                    allCreating.Signal();
                    allCreating.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
                    return new Instance(Interlocked.Increment(ref created));
                },
                discarded.Add);
        }, TestContext.Current.CancellationToken)).ToArray();

        start.Set();
        var results = await Task.WhenAll(racers).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.NotNull(field);
        Assert.All(results, result => Assert.Same(field, result));
        Assert.Equal(Racers, created);
        Assert.Equal(Racers - 1, discarded.Count);
        Assert.DoesNotContain(field, discarded);
        Assert.Equal(Racers - 1, discarded.Select(instance => instance.Number).Distinct().Count());
    }

    [Fact]
    public void AFailedCreation_LeavesTheFieldEmpty_ForTheNextCall()
    {
        Instance? field = null;
        var discarded = new List<Instance>();

        Assert.Throws<InvalidOperationException>(() => CreateOnce.Get<Instance>(ref field, () => throw new InvalidOperationException("no window"), discarded.Add));
        Assert.Null(field);

        var later = CreateOnce.Get(ref field, () => new Instance(7), discarded.Add);
        Assert.Same(later, field);
        Assert.Empty(discarded);
    }

    private sealed class Instance(int number)
    {
        public int Number { get; } = number;
    }
}
