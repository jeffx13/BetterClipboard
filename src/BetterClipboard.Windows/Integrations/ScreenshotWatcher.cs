using System.Diagnostics;
using System.Threading.Channels;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Integrations;
using BetterClipboard.Core.Model;
using BetterClipboard.Windows.Imaging;

namespace BetterClipboard.Windows.Integrations;

/// <summary>Where a program saves its screenshots.</summary>
public interface IScreenshotFolders
{
    bool IsPresent { get; }

    IReadOnlyList<string> WatchFolders { get; }

    bool IncludeSubfolders { get; }

    ClipOrigin Origin { get; }

    bool IsScreenshotFile(string path);

    SourceAppInfo SourceOf(string path);
}

/// <summary>Hands over every screenshot saved to a program's folders, once.</summary>
public sealed class ScreenshotWatcher : IDisposable
{
    // Files of a cloud drive that are not on this PC: reading one would download it.
    private const FileAttributes NotOnThisPc = (FileAttributes)0x00040000 | (FileAttributes)0x00400000 | FileAttributes.Offline;

    private readonly Func<ClipCapture, Task<bool>> deliver;
    private readonly Func<long> maxBytes;
    private readonly Channel<string> saves = Channel.CreateUnbounded<string>();
    private readonly SemaphoreSlim oneAtATime = new(1, 1);
    private readonly HashSet<(long Length, DateTime WrittenUtc)> seen = [];
    private readonly CancellationTokenSource stopping = new();
    private readonly Lock gate = new();
    private readonly List<FileSystemWatcher> watchers = [];
    private volatile IScreenshotFolders folders;

    public ScreenshotWatcher(IScreenshotFolders folders, Func<ClipCapture, Task<bool>> deliver, Func<long> maxBytes)
    {
        this.folders = folders;
        this.deliver = deliver;
        this.maxBytes = maxBytes;
        Update(folders);
        _ = Task.Run(FollowAsync);
    }

    public event EventHandler<DateTimeOffset>? Handled;

    public event EventHandler? EventsLost;

    public TimeSpan SettleDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    public IReadOnlyList<string> WatchedFolders
    {
        get
        {
            lock (gate)
            {
                return [.. watchers.Select(w => w.Path)];
            }
        }
    }

    public bool Update(IScreenshotFolders current)
    {
        folders = current;
        lock (gate)
        {
            var wanted = current.WatchFolders.Where(Directory.Exists).ToList();
            if (stopping.IsCancellationRequested || WatchedFolders.SequenceEqual(wanted, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            StopWatching();
            wanted.ForEach(Watch);
            return true;
        }
    }

    public async Task<int> CatchUpAsync(DateTimeOffset since, CancellationToken cancellationToken)
    {
        var current = folders;
        var options = new EnumerationOptions { RecurseSubdirectories = current.IncludeSubfolders, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        var files = new List<FileInfo>();
        foreach (var folder in current.WatchFolders.Where(Directory.Exists))
        {
            try
            {
                files.AddRange(new DirectoryInfo(folder).EnumerateFiles("*", options).Where(file => file.LastWriteTimeUtc > since.UtcDateTime && current.IsScreenshotFile(file.FullName)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"A screenshots folder could not be read: {ex.Message}");
            }
        }

        int taken = 0;
        foreach (var file in files.OrderBy(file => file.LastWriteTimeUtc))
        {
            cancellationToken.ThrowIfCancellationRequested();
            taken += await TakeAsync(file.FullName, live: false) ? 1 : 0;
        }

        return taken;
    }

    public void Dispose()
    {
        stopping.Cancel();
        lock (gate)
        {
            StopWatching();
        }
    }

    private void Watch(string folder)
    {
        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = folders.IncludeSubfolders,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            watchers.Add(watcher);
            watcher.Created += (_, e) => Queue(e.FullPath);
            watcher.Changed += (_, e) => Queue(e.FullPath);
            watcher.Renamed += (_, e) => Queue(e.FullPath);
            watcher.Error += (_, e) =>
            {
                AppLog.Warn($"Watching a screenshots folder reported {e.GetException().GetType().Name}; catching up.");
                if (e.EndsTheWatch())
                {
                    lock (gate)
                    {
                        watchers.Remove(watcher);
                    }

                    watcher.Dispose();
                }

                EventsLost?.Invoke(this, EventArgs.Empty);
            };
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"A screenshots folder cannot be watched: {ex.Message}");
        }
    }

    private void Queue(string path)
    {
        if (folders.IsScreenshotFile(path))
        {
            saves.Writer.TryWrite(path);
        }
    }

    private void StopWatching()
    {
        watchers.ForEach(watcher => watcher.Dispose());
        watchers.Clear();
    }

    private async Task FollowAsync()
    {
        try
        {
            while (await saves.Reader.WaitToReadAsync(stopping.Token))
            {
                await Task.Delay(SettleDelay, stopping.Token);
                var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (saves.Reader.TryRead(out var path))
                {
                    paths.Add(path);
                }

                foreach (var path in paths)
                {
                    await TakeAsync(path, live: true);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    private async Task<bool> TakeAsync(string path, bool live)
    {
        await oneAtATime.WaitAsync(stopping.Token);
        DateTimeOffset? handled = null;
        (long, DateTime) key = default;
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || (file.Attributes & NotOnThisPc) != 0 || seen.Contains((file.Length, file.LastWriteTimeUtc))
                || await ReadWhenCompleteAsync(path) is not { } read)
            {
                return false;
            }

            // Its size and time, not its name: a rename is no second screenshot.
            key = (read.File.Length, read.File.LastWriteTimeUtc);
            var written = new DateTimeOffset(read.File.LastWriteTimeUtc, TimeSpan.Zero);
            if (!seen.Add(key))
            {
                return false;
            }

            if (live && !WindowsScreenshots.IsFresh(written, DateTimeOffset.UtcNow))
            {
                // An older picture, copied or moved into the folder.
                return false;
            }

            handled = written;
            if (read.Bytes is not { } bytes)
            {
                AppLog.Info($"A screenshot of {read.File.Length:N0} bytes was left out: too large.");
                return false;
            }

            return await DecodeAsync(path, bytes) is { } picture && await deliver(new ClipCapture
            {
                Formats = picture,
                CapturedAtUtc = written,
                Source = folders.SourceOf(path),
                Origin = folders.Origin,
                File = SourceFile.FromDisk(read.File, bytes),
            });
        }
        catch (OperationCanceledException)
        {
            // The next start catches up on it.
            handled = null;
            throw;
        }
        catch (Exception ex)
        {
            // The next catch-up tries again. The log gets no name: a file can be named after a window's title.
            AppLog.Warn($"A screenshot could not be stored ({ex.GetType().Name}).");
            handled = null;
            seen.Remove(key);
            return false;
        }
        finally
        {
            oneAtATime.Release();
            if (handled is { } when)
            {
                Handled?.Invoke(this, when);
            }
        }
    }

    /// <summary>The picture as the clipboard carries it; null for a recording, or a file Windows cannot decode.</summary>
    private async Task<IReadOnlyList<ClipFormatData>?> DecodeAsync(string path, byte[] bytes)
    {
        try
        {
            bool isRecording = Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase) && await ImageCodec.GetFrameCountAsync(bytes, stopping.Token) > 1;
            return isRecording ? null : await ImageCodec.ToClipboardFormatsAsync(bytes, stopping.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn($"A screenshot could not be decoded ({ex.GetType().Name}).");
            return null;
        }
    }

    /// <summary>Waits until the file is written to its end; null when it goes away or never gets there.</summary>
    private async Task<(FileInfo File, byte[]? Bytes)?> ReadWhenCompleteAsync(string path)
    {
        var clock = Stopwatch.StartNew();
        (long, DateTime) lastShape = default;
        var since = TimeSpan.Zero;
        while (clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return null;
            }

            if (file.Length > maxBytes())
            {
                return (file, null);
            }

            if (file.Length > 0 && await ReadAsync(path) is { } bytes)
            {
                file.Refresh();
                var complete = WindowsScreenshots.LooksComplete(bytes, path);
                if (complete is null)
                {
                    // No mark at the end in this format: complete once it stops changing.
                    var shape = (bytes.LongLength, file.LastWriteTimeUtc);
                    (lastShape, since) = shape == lastShape ? (lastShape, since) : (shape, clock.Elapsed);
                    complete = clock.Elapsed - since >= TimeSpan.FromMilliseconds(300);
                }

                if (complete == true && file.Exists && file.Length == bytes.LongLength)
                {
                    return (file, bytes);
                }
            }

            await Task.Delay(100, stopping.Token);
        }

        AppLog.Warn("A screenshot stayed incomplete or locked for 10 s.");
        return null;
    }

    private async Task<byte[]?> ReadAsync(string path)
    {
        try
        {
            // Never locks the writer out: Snipping Tool closes and reopens its file while saving.
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var copy = new MemoryStream((int)stream.Length);
            await stream.CopyToAsync(copy, stopping.Token);
            return copy.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
