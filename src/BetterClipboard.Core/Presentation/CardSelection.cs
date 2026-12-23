using BetterClipboard.Core.Localization;

namespace BetterClipboard.Core.Presentation;

public sealed class CardSelection
{
    private readonly HashSet<long> marked = [];

    public long? Anchor { get; private set; }

    public int Count => marked.Count;

    public bool IsMultiple => marked.Count > 1;

    public bool Contains(long id) => marked.Contains(id);

    public void Reset(long? id)
    {
        marked.Clear();
        Anchor = id;
    }

    /// <returns>The item the selection rests on now: one of those selected.</returns>
    public long Toggle(IList<long> order, long? current, long clicked)
    {
        if (marked.Count == 0)
        {
            if (current is { } start && start != clicked && order.Contains(start))
            {
                marked.Add(start);
                marked.Add(clicked);
            }

            Anchor = clicked;
            return clicked;
        }

        if (!marked.Remove(clicked))
        {
            marked.Add(clicked);
        }

        if (marked.Count > 1)
        {
            Anchor = clicked;
            return marked.Contains(clicked) ? clicked
                : current is { } resting && marked.Contains(resting) ? resting
                : marked.MinBy(id => Math.Abs(order.IndexOf(id) - order.IndexOf(clicked)));
        }

        long rest = marked.Single();
        marked.Clear();
        Anchor = rest;
        return rest;
    }

    public void ExtendTo(IList<long> order, long? current, long target)
    {
        int to = order.IndexOf(target);
        if (to < 0)
        {
            return;
        }

        int from = Anchor is { } anchor ? order.IndexOf(anchor) : -1;
        if (from < 0)
        {
            from = current is { } resting ? order.IndexOf(resting) : -1;
            if (from < 0)
            {
                from = to;
            }

            Anchor = order[from];
        }

        marked.Clear();
        if (from != to)
        {
            marked.UnionWith(order.Skip(Math.Min(from, to)).Take(Math.Abs(from - to) + 1));
        }
    }

    public bool Prune(IList<long> order)
    {
        int before = marked.Count;
        marked.IntersectWith(order);
        if (marked.Count <= 1)
        {
            marked.Clear();
        }

        return marked.Count != before;
    }

    public static string JoinTexts(IEnumerable<string?> texts) =>
        string.Join("\r\n", texts.Select(text => text?.TrimEnd('\r', '\n')).Where(text => !string.IsNullOrEmpty(text)));
}
