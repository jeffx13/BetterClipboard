using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

public sealed class CardSelectionTests
{
    private static readonly long[] Order = [10, 20, 30, 40, 50];

    private static long[] Marked(CardSelection selection) => [.. Order.Where(selection.Contains)];

    private static CardSelection Resting(long id)
    {
        var selection = new CardSelection();
        selection.Reset(id);
        return selection;
    }

    [Fact]
    public void CtrlClickMarksTheRestingCardAndTheClickedOneButNotTheRestingOnAlone()
    {
        var selection = Resting(20);
        Assert.Equal(20, selection.Toggle(Order, 20, 20));
        Assert.False(selection.IsMultiple);

        Assert.Equal(40, selection.Toggle(Order, 20, 40));
        Assert.Equal([20L, 40L], Marked(selection));
    }

    [Fact]
    public void ToggleOutDownToOneCollapsesToThatCard()
    {
        var selection = Resting(20);
        selection.Toggle(Order, 20, 40);
        selection.Toggle(Order, 40, 50);
        Assert.Equal([20L, 40L, 50L], Marked(selection));

        Assert.Equal(50, selection.Toggle(Order, 50, 50));
        Assert.Equal([20L, 40L], Marked(selection));

        Assert.Equal(20, selection.Toggle(Order, 40, 40));
        Assert.False(selection.IsMultiple);
        Assert.Equal(0, selection.Count);
        Assert.Equal(20, selection.Anchor);
    }

    [Fact]
    public void ShiftRangeRunsFromTheAnchorAndReplacesTheLastRange()
    {
        var selection = Resting(30);
        selection.ExtendTo(Order, 30, 50);
        Assert.Equal([30L, 40L, 50L], Marked(selection));

        selection.ExtendTo(Order, 50, 40);
        Assert.Equal([30L, 40L], Marked(selection));

        selection.ExtendTo(Order, 40, 10);
        Assert.Equal([10L, 20L, 30L], Marked(selection));

        selection.ExtendTo(Order, 10, 30);
        Assert.False(selection.IsMultiple);
        Assert.Equal(30, selection.Anchor);
    }

    [Theory]
    [InlineData(null, 20, 40, new[] { 20L, 30L, 40L })]
    [InlineData(99L, 30, 10, new[] { 10L, 20L, 30L })]
    public void ShiftWithoutAnAnchorInTheListStartsAtTheRestingCard(long? anchor, long resting, long target, long[] expected)
    {
        var selection = new CardSelection();
        selection.Reset(anchor);
        selection.ExtendTo(Order, resting, target);
        Assert.Equal(expected, Marked(selection));
        Assert.Equal(resting, selection.Anchor);
    }

    [Fact]
    public void MarksFollowTheListsOrderAndResetEndsThem()
    {
        var selection = Resting(50);
        selection.Toggle(Order, 50, 10);
        selection.Toggle(Order, 10, 30);
        Assert.Equal([10L, 30L, 50L], Marked(selection));

        selection.Reset(40);
        Assert.False(selection.IsMultiple);
        Assert.False(selection.Contains(10));
        Assert.Equal(40, selection.Anchor);
    }

    [Fact]
    public void PruneDropsCardsThatLeft()
    {
        var selection = Resting(10);
        selection.ExtendTo(Order, 10, 30);
        Assert.False(selection.Prune(Order));

        Assert.True(selection.Prune([10, 20, 40]));
        Assert.Equal([10L, 20L], Marked(selection));

        Assert.True(selection.Prune([20, 40]));
        Assert.False(selection.IsMultiple);
        Assert.False(selection.Prune([20]));
    }

    [Fact]
    public void JoinTextsJoinsWithLineBreaksAndSkipsCardsWithoutText()
    {
        Assert.Equal("one\r\ntwo\r\nthree", CardSelection.JoinTexts(["one", null, "two\r\n", "", "three\n\n"]));
        Assert.Equal(string.Empty, CardSelection.JoinTexts([null, "", "\r\n"]));
    }
}
