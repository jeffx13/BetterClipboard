using BetterClipboard.Core.Services;

namespace BetterClipboard.Windows.Integrations;

/// <summary>Remembers where a program was. One that was only unpacked leaves no trace in Windows and is found only while it runs.</summary>
public static class LastPlace
{
    /// <param name="locate">Gets the path of the last time, which counts when nothing else is found.</param>
    public static async Task<T> LocateAsync<T>(ClipHistoryService history, string stateName, Func<string?, T> locate, Func<T, string?> executableOf)
    {
        string? last = await history.GetStateValueAsync(stateName).ConfigureAwait(false);
        var found = locate(last);
        if (executableOf(found) is { } executable && executable != last)
        {
            await history.SetStateValueAsync(stateName, executable).ConfigureAwait(false);
        }

        return found;
    }
}
