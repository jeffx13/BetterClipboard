using System.Collections.ObjectModel;

namespace BetterClipboard.Core.Presentation;

/// <summary>
/// Changes a list with few steps instead of filling it anew, so that the list control keeps what it has drawn for every item that
/// stays. Items are the same when they are the same instance.
/// </summary>
public static class CollectionPatch
{
    public static void Apply<T>(ObservableCollection<T> items, IReadOnlyList<T> wanted)
        where T : class
    {
        var keep = new HashSet<T>(ReferenceEqualityComparer.Instance);
        foreach (var item in wanted)
        {
            if (item is null)
            {
                throw new ArgumentException("The wanted items hold a null.", nameof(wanted));
            }

            if (!keep.Add(item))
            {
                throw new ArgumentException("The wanted items hold the same instance twice.", nameof(wanted));
            }
        }

        // Removed from the end down, so the indexes still to visit do not shift.
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(items[i]))
            {
                items.RemoveAt(i);
            }
        }

        // Above this position everything is in place already, so the wanted item is further down or new.
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i < items.Count && ReferenceEquals(items[i], wanted[i]))
            {
                continue;
            }

            int from = -1;
            for (int j = i + 1; j < items.Count; j++)
            {
                if (ReferenceEquals(items[j], wanted[i]))
                {
                    from = j;
                    break;
                }
            }

            if (from >= 0)
            {
                items.Move(from, i);
            }
            else
            {
                items.Insert(i, wanted[i]);
            }
        }

        while (items.Count > wanted.Count)
        {
            items.RemoveAt(items.Count - 1);
        }
    }
}
