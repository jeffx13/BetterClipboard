namespace BetterClipboard.Core.Content;

/// <summary>How much of a stored text a newer version no longer has. What was added does not count, only what is gone.</summary>
public static class TextLoss
{
    public const long DefaultWorkBudget = 40_000_000;

    private const int ShingleLength = 16;

    /// <summary>Keeps the estimate at a few megabytes for a text of 64 MB.</summary>
    private const int ShingleSampleRate = 8;

    public static TextLossResult Measure(string stored, string current, long allowedLoss = long.MaxValue, long workBudget = DefaultWorkBudget)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workBudget);
        allowedLoss = Math.Max(0, allowedLoss);

        // Skip what both share at the ends: typing changes one place, so the middle is usually a few characters wide.
        int prefix = CommonPrefix(stored, current);
        int suffix = CommonSuffix(stored, current, prefix);
        var a = stored.AsSpan(prefix, stored.Length - prefix - suffix);
        var b = current.AsSpan(prefix, current.Length - prefix - suffix);
        if (a.IsEmpty)
        {
            return new TextLossResult(0, IsExact: true, ExceedsAllowed: false);
        }

        if (b.IsEmpty)
        {
            return new TextLossResult(a.Length, IsExact: true, ExceedsAllowed: a.Length > allowedLoss);
        }

        // lost = (n − m + D) / 2 ≤ allowed means D ≤ 2 · allowed − n + m, and D is at least |n − m|.
        long n = a.Length, m = b.Length;
        long dLimit = Math.Min(n + m, allowedLoss >= long.MaxValue / 4 ? n + m : (2 * allowedLoss) - n + m);
        if (dLimit < Math.Abs(n - m))
        {
            // The difference in length alone loses more than allowed: report that lower bound.
            return new TextLossResult(Math.Max(n - m, allowedLoss + 1), IsExact: false, ExceedsAllowed: true);
        }

        long? distance = EditDistance(a, b, dLimit, workBudget, out bool budgetSpent);
        if (distance is { } d)
        {
            long lost = (n - m + d) / 2;
            return new TextLossResult(lost, IsExact: true, ExceedsAllowed: lost > allowedLoss);
        }

        if (!budgetSpent)
        {
            // The search ended past dLimit within its budget: the loss is larger than allowed (and at least allowed + 1).
            return new TextLossResult(allowedLoss + 1, IsExact: false, ExceedsAllowed: true);
        }

        long estimate = EstimateLoss(a, b);
        return new TextLossResult(estimate, IsExact: false, ExceedsAllowed: estimate > allowedLoss);
    }

    private static int CommonPrefix(string a, string b) => a.AsSpan().CommonPrefixLength(b.AsSpan());

    private static int CommonSuffix(string a, string b, int prefix)
    {
        int limit = Math.Min(a.Length, b.Length) - prefix;
        int i = 0;
        while (i < limit && a[a.Length - 1 - i] == b[b.Length - 1 - i])
        {
            i++;
        }

        return i;
    }

    /// <returns>Null when the distance is over the limit or the budget is spent.</returns>
    private static long? EditDistance(ReadOnlySpan<char> a, ReadOnlySpan<char> b, long dLimit, long workBudget, out bool budgetSpent)
    {
        budgetSpent = false;
        int n = a.Length, m = b.Length;

        // Grows with the distance reached: most searches end after a few steps, and the limit can be millions.
        int capacity = (int)Math.Min(dLimit, 1024);
        int[] v = new int[(2 * capacity) + 3];
        int offset = capacity + 1;
        long work = 0;
        for (long d = 0; d <= dLimit; d++)
        {
            if (d > capacity - 1)
            {
                // Double the frontier, re-centred, keeping the values of the diagonals reached so far.
                int newCapacity = (int)Math.Min(dLimit + 1, (long)capacity * 2);
                var grown = new int[(2 * newCapacity) + 3];
                Array.Copy(v, 0, grown, newCapacity - capacity, v.Length);
                v = grown;
                offset = newCapacity + 1;
                capacity = newCapacity;
            }

            int di = (int)d;
            for (int k = -di; k <= di; k += 2)
            {
                int x = k == -di || (k != di && v[offset + k - 1] < v[offset + k + 1])
                    ? v[offset + k + 1]
                    : v[offset + k - 1] + 1;
                int y = x - k;
                int snakeStart = x;
                while (x < n && y < m && a[x] == b[y])
                {
                    x++;
                    y++;
                }

                v[offset + k] = x;

                // Each diagonal costs one step plus the characters its snake walked over.
                work += 1 + (x - snakeStart);
                if (x >= n && y >= m)
                {
                    return d;
                }
            }

            if (work > workBudget)
            {
                budgetSpent = true;
                return null;
            }
        }

        return null;
    }

    /// <summary>Compares a sample of 16-character windows, each counted as often as it occurs.</summary>
    private static long EstimateLoss(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        var counts = new Dictionary<ulong, int>();
        int sampledA = 0;
        foreach (var hash in SampledShingles(a))
        {
            counts[hash] = counts.GetValueOrDefault(hash) + 1;
            sampledA++;
        }

        if (sampledA == 0)
        {
            // Too short or too uniform to sample: treat the whole middle as changed (it is the safe side: a new copy).
            return a.Length;
        }

        int common = 0;
        foreach (var hash in SampledShingles(b))
        {
            if (counts.TryGetValue(hash, out int count) && count > 0)
            {
                counts[hash] = count - 1;
                common++;
            }
        }

        double keptShare = (double)common / sampledA;
        return (long)Math.Round(a.Length * (1 - keptShare));
    }

    private static List<ulong> SampledShingles(ReadOnlySpan<char> text)
    {
        const ulong Base = 1_000_003;
        var sampled = new List<ulong>(Math.Max(0, text.Length / ShingleSampleRate));
        if (text.Length < ShingleLength)
        {
            return sampled;
        }

        ulong power = 1;
        for (int i = 1; i < ShingleLength; i++)
        {
            power *= Base;
        }

        ulong hash = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (i >= ShingleLength)
            {
                // Drop the character leaving the window before adding the new one (wrapping arithmetic is intended).
                hash -= text[i - ShingleLength] * power;
            }

            hash = (hash * Base) + text[i];
            if (i >= ShingleLength - 1)
            {
                // Mix before sampling: the low bits of a polynomial hash follow the last character too closely.
                ulong mixed = hash ^ (hash >> 29);
                mixed *= 0xBF58476D1CE4E5B9;
                mixed ^= mixed >> 32;
                if (mixed % ShingleSampleRate == 0)
                {
                    sampled.Add(mixed);
                }
            }
        }

        return sampled;
    }
}

public readonly record struct TextLossResult(long LostCharacters, bool IsExact, bool ExceedsAllowed);
