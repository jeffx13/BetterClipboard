namespace BetterClipboard.Windows.Interop;

/// <summary>
/// Creating a window thread lets other work of the UI thread run, and that may ask for the same instance: the one stored first
/// counts, the other is discarded.
/// </summary>
public static class CreateOnce
{
    public static T Get<T>(ref T? field, Func<T> create, Action<T> discard)
        where T : class
    {
        if (Volatile.Read(ref field) is { } existing)
        {
            return existing;
        }

        T created = create();

        T? stored = Interlocked.CompareExchange(ref field, created, null);
        if (stored is null)
        {
            return created;
        }

        discard(created);
        return stored;
    }
}
