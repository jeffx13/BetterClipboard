namespace BetterClipboard.Core;

/// <summary>Backup, sync and virus tools hold a file for a moment now and then; a second of patience gets past them.</summary>
internal static class BusyFile
{
    public static T Read<T>(Func<T> read)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return read();
            }
            catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}
