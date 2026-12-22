using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Shells;

namespace BetterClipboard.Windows.Integrations;

/// <summary>
/// Reads PowerShell's history files. They are opened so that PowerShell can write at any time; otherwise it shows an error in the
/// user's window.
/// </summary>
public sealed class PowerShellHistorySource
{
    public const string FolderVariable = "BETTERCLIPBOARD_PSREADLINE_DIR";

    public const long MaxFileBytes = 32L * 1024 * 1024;

    private readonly Dictionary<string, (long Length, DateTime LastWriteUtc, IReadOnlyList<string> Records)> cache = new(StringComparer.OrdinalIgnoreCase);

    private readonly object gate = new();

    /// <param name="folder">Null takes PowerShell's own.</param>
    public PowerShellHistorySource(string? folder = null)
    {
        Folder = folder ?? ResolveFolder();
    }

    public string Folder { get; }

    /// <summary>The files have no times; the newest command is as old as the newest file. Null when there is no command.</summary>
    public DateTimeOffset? LastNewestCommandUtc { get; private set; }

    public static string ResolveFolder()
    {
        var overridden = Environment.GetEnvironmentVariable(FolderVariable);
        return string.IsNullOrWhiteSpace(overridden)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "PowerShell", "PSReadLine")
            : overridden.Trim();
    }

    public bool HasHistory()
    {
        try
        {
            return Directory.Exists(Folder) && Directory.EnumerateFiles(Folder, "*_history.txt").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <returns>Never throws: a file that cannot be read is left out.</returns>
    public IReadOnlyList<ShellCommand> ReadCommands()
    {
        List<FileInfo> files;
        try
        {
            files = Directory.Exists(Folder)
                ? new DirectoryInfo(Folder).EnumerateFiles("*_history.txt").OrderByDescending(f => f.LastWriteTimeUtc).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Listing PowerShell's history folder failed: {ex.Message}");
            files = [];
        }

        var order = new List<(string Text, string Source)>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        DateTimeOffset? newest = null;
        foreach (var file in files)
        {
            var parsed = Parse(file);
            var source = PsReadLineHistory.SourceName(file.Name);
            foreach (var (text, count) in PsReadLineHistory.NewestFirst(parsed))
            {
                if (counts.TryGetValue(text, out var known))
                {
                    counts[text] = known + count;
                }
                else
                {
                    counts[text] = count;
                    order.Add((text, source));
                }
            }

            // The first file with a command holds the newest one (newest written first); an empty file says nothing.
            if (newest is null && parsed.Count > 0)
            {
                newest = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
            }
        }

        LastNewestCommandUtc = newest;
        return order.Select(o => new ShellCommand(ShellKind.PowerShell, o.Text, counts[o.Text], null, o.Source)).ToList();
    }

    /// <returns>Empty when it cannot be read.</returns>
    private IReadOnlyList<string> Parse(FileInfo file)
    {
        lock (gate)
        {
            if (cache.TryGetValue(file.FullName, out var cached) && cached.Length == file.Length && cached.LastWriteUtc == file.LastWriteTimeUtc)
            {
                return cached.Records;
            }
        }

        IReadOnlyList<string> records;
        try
        {
            records = PsReadLineHistory.ParseRecords(PsReadLineHistory.Decode(ReadShared(file.FullName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Content-free: the host's file name only.
            AppLog.Warn($"Reading PowerShell's history file '{file.Name}' failed: {ex.Message}");
            return [];
        }

        lock (gate)
        {
            cache[file.FullName] = (file.Length, file.LastWriteTimeUtc, records);
        }

        return records;
    }

    private static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
        long start = Math.Max(0, stream.Length - MaxFileBytes);
        stream.Seek(start, SeekOrigin.Begin);
        using var memory = new MemoryStream((int)Math.Min(stream.Length - start, int.MaxValue));
        stream.CopyTo(memory);
        var bytes = memory.ToArray();
        if (start == 0)
        {
            return bytes;
        }

        // Started mid-file: drop the partial first line (it may even split a UTF-8 sequence).
        int newline = Array.IndexOf(bytes, (byte)'\n');
        return newline < 0 ? [] : bytes[(newline + 1)..];
    }
}
