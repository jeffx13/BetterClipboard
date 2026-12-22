using System.Diagnostics;
using System.Globalization;

namespace BetterClipboard.Core.Diagnostics;

/// <summary>Writes one file a day and keeps them 14 days. Never log what was copied: people paste logs into bug reports.</summary>
public static class AppLog
{
    private static readonly Lock Gate = new();
    private static string? directory;
    private static StreamWriter? writer;
    private static DateOnly writerDate;

    public static void Initialize(string logDirectory)
    {
        lock (Gate)
        {
            directory = logDirectory;
            try
            {
                Directory.CreateDirectory(logDirectory);
                foreach (var old in Directory.EnumerateFiles(logDirectory, "betterclipboard-*.log"))
                {
                    if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-14))
                    {
                        File.Delete(old);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"[BetterClipboard] log init failed: {ex.Message}");
            }
        }
    }

    public static void Info(string message) => Write("INF", message, null);

    public static void Warn(string message) => Write("WRN", message, null);

    public static void Error(string message, Exception? exception = null) => Write("ERR", message, exception);

    /// <summary>Closes the current log file (call on exit so the last lines are flushed).</summary>
    public static void Shutdown()
    {
        lock (Gate)
        {
            writer?.Dispose();
            writer = null;
        }
    }

    private static string FormatLine(string level, string message) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} [{level}] [{Environment.CurrentManagedThreadId,3}] {message}");

    private static void Write(string level, string message, Exception? exception)
    {
        var line = FormatLine(level, message);
        if (exception is not null)
        {
            line += Environment.NewLine + "    " + exception.ToString().Replace(Environment.NewLine, Environment.NewLine + "    ", StringComparison.Ordinal);
        }

        Debug.WriteLine(line);
        lock (Gate)
        {
            if (directory is null)
            {
                return;
            }

            try
            {
                var today = DateOnly.FromDateTime(DateTime.UtcNow);
                if (writer is null || writerDate != today)
                {
                    writer?.Dispose();
                    var path = Path.Combine(directory, $"betterclipboard-{today:yyyyMMdd}.log");
                    // FileShare.ReadWrite so users can tail the log while the app runs.
                    writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                    writerDate = today;
                }

                writer.WriteLine(line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never take the app down; drop the line and retry the file next time.
                writer = null;
                Debug.WriteLine($"[BetterClipboard] log write failed: {ex.Message}");
            }
        }
    }
}
