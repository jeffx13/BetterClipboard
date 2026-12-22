namespace BetterClipboard.Core.Presentation;

/// <summary>The order of the panel's tabs, and what their menu can do with them.</summary>
public static class TabArrangement
{
    private const string FixedTab = "All";

    public static IReadOnlyList<string> Arrange(IReadOnlyList<string> defaults, IReadOnlyList<string>? stored)
    {
        var result = new List<string>(defaults.Count);
        foreach (var name in stored ?? [])
        {
            if (Canonical(defaults, name) is { } tab && !result.Contains(tab))
            {
                result.Add(tab);
            }
        }

        // In default order, so a missing tab's predecessor is always placed already (stored, or inserted just before).
        for (int i = 0; i < defaults.Count; i++)
        {
            if (!result.Contains(defaults[i]))
            {
                int at = i == 0 ? 0 : result.IndexOf(defaults[i - 1]) + 1;
                result.Insert(at, defaults[i]);
            }
        }

        // Whatever a hand-edited file says, the whole history stays the first tab.
        if (Canonical(defaults, FixedTab) is { } fixedTab && result.IndexOf(fixedTab) > 0)
        {
            result.Remove(fixedTab);
            result.Insert(0, fixedTab);
        }

        return result;
    }

    public static bool CanMove(IReadOnlyList<string> order, string tab, bool toRight, Func<string, bool> isShown) =>
        Target(order, IndexOf(order, tab), toRight, isShown) >= 0;

    public static IReadOnlyList<string> Move(IReadOnlyList<string> order, string tab, bool toRight, Func<string, bool> isShown)
    {
        int from = IndexOf(order, tab);
        int target = Target(order, from, toRight, isShown);
        if (target < 0)
        {
            return order;
        }

        var result = order.ToList();
        result.RemoveAt(from);

        // Moving left, the place before the target; moving right, the one after it, because taking the tab out moved the target
        // down by one.
        result.Insert(target, order[from]);
        return result;
    }

    /// <summary>Empty while the order is the default one, so that a changed default reaches everybody who never moved a tab.</summary>
    public static IReadOnlyList<string> ToStored(IReadOnlyList<string> order, IReadOnlyList<string> defaults) =>
        order.SequenceEqual(defaults, StringComparer.OrdinalIgnoreCase) ? [] : order.ToArray();

    /// <returns>-1 when it cannot move.</returns>
    private static int Target(IReadOnlyList<string> order, int from, bool toRight, Func<string, bool> isShown)
    {
        if (from < 0 || IsFixed(order[from]))
        {
            return -1;
        }

        if (toRight)
        {
            for (int k = from + 1; k < order.Count; k++)
            {
                if (isShown(order[k]))
                {
                    return k;
                }
            }

            return -1;
        }

        for (int j = from - 1; j >= 0; j--)
        {
            if (isShown(order[j]))
            {
                // The fixed tab is shown and first: nothing passes it.
                return IsFixed(order[j]) ? -1 : j;
            }
        }

        return -1;
    }

    /// <returns>The index, or -1.</returns>
    private static int IndexOf(IReadOnlyList<string> order, string tab)
    {
        for (int i = 0; i < order.Count; i++)
        {
            if (string.Equals(order[i], tab, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsFixed(string? tab) => string.Equals(tab?.Trim(), FixedTab, StringComparison.OrdinalIgnoreCase);

    /// <param name="name">A name from storage; may be null.</param>
    /// <returns>The known tab's name, or null for a name no tab answers to.</returns>
    private static string? Canonical(IReadOnlyList<string> defaults, string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        foreach (var tab in defaults)
        {
            if (string.Equals(tab, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return tab;
            }
        }

        return null;
    }
}
