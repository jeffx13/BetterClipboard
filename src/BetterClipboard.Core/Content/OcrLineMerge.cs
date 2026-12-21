namespace BetterClipboard.Core.Content;

public readonly record struct OcrTextLine(string Text, double Left, double Top, double Right, double Bottom);

public static class OcrLineMerge
{
    private const double MinimumOverlap = 0.5;

    public static string Merge(IReadOnlyList<OcrTextLine> chinese, IReadOnlyList<OcrTextLine> other)
    {
        var taken = new bool[other.Count];
        var chosen = new List<OcrTextLine>(chinese.Count + other.Count);
        foreach (var line in chinese)
        {
            int partner = FindPartner(line, other, taken);
            if (partner < 0)
            {
                chosen.Add(line);
                continue;
            }

            taken[partner] = true;
            chosen.Add(OcrText.ContainsCjk(line.Text) ? line : other[partner]);
        }

        for (int i = 0; i < other.Count; i++)
        {
            if (!taken[i])
            {
                chosen.Add(other[i]);
            }
        }

        var lines = chosen.OrderBy(line => (line.Top + line.Bottom) / 2).ThenBy(line => line.Left)
            .Select(line => OcrText.RemoveSpacesBetweenCjk(line.Text)).Where(text => text.Length > 0);
        return string.Join('\n', lines);
    }

    private static int FindPartner(OcrTextLine line, IReadOnlyList<OcrTextLine> others, bool[] taken)
    {
        int best = -1;
        double bestOverlap = 0;
        for (int i = 0; i < others.Count; i++)
        {
            if (taken[i] || Math.Min(line.Right, others[i].Right) <= Math.Max(line.Left, others[i].Left))
            {
                continue;
            }

            double overlap = Math.Min(line.Bottom, others[i].Bottom) - Math.Max(line.Top, others[i].Top);
            double shorter = Math.Min(line.Bottom - line.Top, others[i].Bottom - others[i].Top);
            if (overlap > bestOverlap && overlap >= shorter * MinimumOverlap)
            {
                best = i;
                bestOverlap = overlap;
            }
        }

        return best;
    }
}
