namespace BetterClipboard.Windows.Integrations;

internal static class FolderWatchErrors
{
    /// <summary>
    /// Too many reports at once are only lost, but every other error ends the watch, mostly because its folder was deleted. .NET does
    /// not always say so: the watcher can still claim to raise events.
    /// </summary>
    public static bool EndsTheWatch(this ErrorEventArgs error) => error.GetException() is not InternalBufferOverflowException;
}
