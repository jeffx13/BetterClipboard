using BetterClipboard.Core.Content;
using BetterClipboard.Core.Documents;

namespace BetterClipboard.Core.Tests;

public sealed class TrackedDocumentRuleTests
{
    private const string Step1 = "Groceries: milk, eggs";

    private const string Step2 = "Groceries: milk, eggs, bread, coffee, apples, rice, pasta";

    private const string Step3 = Step2 + "\nCall Dana about the trip\nBook the dentist for Tuesday\nReturn the library books";

    private const string Step4 = "Groceries: milk, eggs\nCall Dana about the trip\nBook the dentist for Tuesday\nReturn the library books";

    private const string Step5 = "Meeting notes: Q3 budget review\n- hiring plan\n- travel freeze";

    [Theory]
    [MemberData(nameof(LossCases))]
    public void Measure_IsTheStoredTextNotKept(string stored, string current, long lost)
    {
        var result = TextLoss.Measure(stored, current);
        Assert.True(result.IsExact);
        Assert.Equal(lost, result.LostCharacters);
        Assert.False(result.ExceedsAllowed);
    }

    public static TheoryData<string, string, long> LossCases => new()
    {
        { "", "", 0 },
        { "", "anything", 0 },
        { "abc", "", 3 },
        { "abc", "abc", 0 },
        { "hello world", "hello brave new world", 0 },
        { "hello brave new world", "hello world", 10 },
        { "the cat sat", "the dog sat", 3 },
        { "aaaa", "aaa", 1 },
        { "abcdef", "fedcba", 5 },
        { Step1, Step2, 0 },
        { Step2, Step3, 0 },
        { Step3, Step4, 36 },
        { "line one\r\nline two\r\n", "line one\nline two\n", 2 },
        { "😀 smile", "smile", 3 },
    };

    [Fact]
    public void Measure_MatchesTheLongestCommonSubsequence()
    {
        var random = new Random(20261108);
        for (int round = 0; round < 400; round++)
        {
            string a = RandomText(random, random.Next(0, 40));
            string b = Mutate(random, a);
            long expected = a.Length - Lcs(a, b);
            var unbounded = TextLoss.Measure(a, b);
            Assert.True(unbounded.IsExact);
            Assert.Equal(expected, unbounded.LostCharacters);

            long allowed = random.Next(0, 12);
            var bounded = TextLoss.Measure(a, b, allowed);
            Assert.Equal(expected > allowed, bounded.ExceedsAllowed);
            if (!bounded.ExceedsAllowed)
            {
                Assert.Equal(expected, bounded.LostCharacters);
            }
            else
            {
                Assert.True(bounded.LostCharacters > allowed);
            }
        }
    }

    [Fact]
    public void Measure_EstimatesWhenTheBudgetRunsOut()
    {
        var random = new Random(7);
        var words = Enumerable.Range(0, 20_000).Select(_ => RandomWord(random)).ToArray();
        string stored = string.Join(' ', words);

        // Every tenth word rewritten with '#', which the original never has: exactly those words' letters are lost, in 2,000
        // places, far beyond the exact search's budget.
        string current = string.Join(' ', words.Select((w, i) => i % 10 == 0 ? new string('#', w.Length) : w));
        double truth = (double)words.Where((_, i) => i % 10 == 0).Sum(w => w.Length) / stored.Length;
        var estimated = TextLoss.Measure(stored, current);
        Assert.False(estimated.IsExact);

        // Each scattered edit spoils every 16-character window over it, so the estimate errs towards a new copy: about 0.3 here
        // against 0.09.
        double share = (double)estimated.LostCharacters / stored.Length;
        Assert.InRange(share, truth, truth + 0.30);
    }

    [Fact]
    public void Measure_LengthAloneExceedsTheAllowance()
    {
        var result = TextLoss.Measure(new string('x', 1000), "y", allowedLoss: 10);
        Assert.True(result.ExceedsAllowed);
        Assert.True(result.LostCharacters > 10);
    }

    [Fact]
    public void Decide_TheQuestionPageExample_EndsWithThreeEntries()
    {
        var version = TrackedDocumentVersion.Start(Step1);
        int entries = 1;
        string stored = Step1;
        foreach (var (next, expected) in new[] { (Step2, TrackedDocumentChange.UpdateInPlace), (Step3, TrackedDocumentChange.UpdateInPlace), (Step4, TrackedDocumentChange.NewCopy), (Step5, TrackedDocumentChange.NewCopy) })
        {
            var decision = TrackedDocumentRule.Decide(stored, next, version);
            Assert.Equal(expected, decision.Change);
            entries += decision.Change == TrackedDocumentChange.NewCopy ? 1 : 0;
            version = decision.Next;
            stored = next;
        }

        Assert.Equal(3, entries);
    }

    [Fact]
    public void Decide_TypingFromNothing_NeverSplits()
    {
        string text = "a";
        var version = TrackedDocumentVersion.Start(text);
        for (int i = 0; i < 300; i++)
        {
            string next = text + (char)('a' + (i % 26));
            var decision = TrackedDocumentRule.Decide(text, next, version);
            Assert.Equal(TrackedDocumentChange.UpdateInPlace, decision.Change);
            version = decision.Next;
            text = next;
        }

        Assert.Equal(0, version.LostCharacters);
        Assert.Equal(301, version.PeakLength);
    }

    [Fact]
    public void Decide_ExactlyAFifth_IsNotMoreThanAFifth()
    {
        string stored = new('x', 100);
        var start = TrackedDocumentVersion.Start(stored);
        Assert.Equal(TrackedDocumentChange.UpdateInPlace, TrackedDocumentRule.Decide(stored, new string('x', 80), start).Change);
        Assert.Equal(TrackedDocumentChange.NewCopy, TrackedDocumentRule.Decide(stored, new string('x', 79), start).Change);
    }

    [Fact]
    public void Decide_SmallDeletionsAddUp()
    {
        string text = string.Concat(Enumerable.Range(0, 100).Select(i => (char)('A' + (i % 26))));
        var version = TrackedDocumentVersion.Start(text);
        var changes = new List<TrackedDocumentChange>();
        for (int step = 0; step < 5; step++)
        {
            string next = text[5..];
            var decision = TrackedDocumentRule.Decide(text, next, version);
            changes.Add(decision.Change);
            version = decision.Next;
            text = next;
        }

        // 5, 10, 15, 20 lost: in place; 25 > 20: a new copy.
        Assert.Equal([TrackedDocumentChange.UpdateInPlace, TrackedDocumentChange.UpdateInPlace, TrackedDocumentChange.UpdateInPlace, TrackedDocumentChange.UpdateInPlace, TrackedDocumentChange.NewCopy], changes);
        Assert.Equal(new TrackedDocumentVersion(0, 75), version);
    }

    [Fact]
    public void Decide_GrowThenDelete_Splits()
    {
        string first = "x";
        string grown = new('x', 10_000);
        var version = TrackedDocumentRule.Decide(first, grown, TrackedDocumentVersion.Start(first)).Next;
        Assert.Equal(10_000, version.PeakLength);
        Assert.Equal(TrackedDocumentChange.NewCopy, TrackedDocumentRule.Decide(grown, new string('x', 1000), version).Change);
    }

    [Fact]
    public void Decide_UnchangedAndPeakAtLeastTheStoredText()
    {
        var version = new TrackedDocumentVersion(3, 10);
        var same = TrackedDocumentRule.Decide("hello", "hello", version);
        Assert.Equal(TrackedDocumentChange.Unchanged, same.Change);
        Assert.Equal(version, same.Next);

        // Peak 10 recorded, but the stored text is 100 long: the allowance is 20, not 2.
        string stored = new('y', 100);
        Assert.Equal(TrackedDocumentChange.UpdateInPlace, TrackedDocumentRule.Decide(stored, new string('y', 85), new TrackedDocumentVersion(0, 10)).Change);
    }

    private static int Lcs(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        foreach (char ch in a)
        {
            for (int j = 0; j < b.Length; j++)
            {
                current[j + 1] = ch == b[j] ? previous[j] + 1 : Math.Max(previous[j + 1], current[j]);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    private static string RandomText(Random random, int length) =>
        new([.. Enumerable.Range(0, length).Select(_ => "abc "[random.Next(4)])]);

    private static string Mutate(Random random, string text)
    {
        var chars = text.ToList();
        int edits = random.Next(0, 8);
        for (int i = 0; i < edits; i++)
        {
            int position = chars.Count == 0 ? 0 : random.Next(chars.Count);
            switch (random.Next(3))
            {
                case 0:
                    chars.Insert(position, "abcd"[random.Next(4)]);
                    break;
                case 1 when chars.Count > 0:
                    chars.RemoveAt(position);
                    break;
                case 2 when chars.Count > 0:
                    chars[position] = "abcd"[random.Next(4)];
                    break;
            }
        }

        return new string([.. chars]);
    }

    private static string RandomWord(Random random) =>
        new([.. Enumerable.Range(0, random.Next(3, 10)).Select(_ => (char)('a' + random.Next(26)))]);
}
