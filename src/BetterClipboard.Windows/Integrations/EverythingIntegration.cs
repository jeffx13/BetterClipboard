using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Everything;
using BetterClipboard.Windows.Shell;

namespace BetterClipboard.Windows.Integrations;

/// <summary>Everything's list of opened files for the panel, and the commands to show something in it.</summary>
public sealed class EverythingIntegration : IDisposable
{
    /// <summary>It answers in milliseconds unless it is rebuilding its index.</summary>
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan LocateInterval = TimeSpan.FromMinutes(1);

    private readonly EverythingClient client;
    private readonly Func<string?> locate;
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private volatile EverythingStatus status = EverythingStatus.NotRunning;
    private volatile EverythingStatus? lastSeen;
    private volatile string? installed;
    private long? locatedAt;
    private bool disposed;

    /// <param name="client">Null creates one.</param>
    /// <param name="locate">Null looks in the registry.</param>
    public EverythingIntegration(EverythingClient? client = null, Func<string?>? locate = null)
    {
        this.client = client ?? new EverythingClient();
        this.locate = locate ?? EverythingLocator.Locate;
    }

    public event EventHandler? StatusChanged;

    public EverythingState State => status.State;

    public string? ExecutablePath => status.ExecutablePath ?? installed ?? lastSeen?.ExecutablePath;

    public bool IsAvailable => State is EverythingState.Ready or EverythingState.Loading or EverythingState.NotResponding || installed is not null;

    public bool CanStart => Startable() is not null;

    /// <summary>Failures are logged, never thrown.</summary>
    public async Task RefreshAsync()
    {
        if (disposed)
        {
            return;
        }

        await refreshGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var now = await Task.Run(client.GetStatus).ConfigureAwait(false);
            string? found = installed;
            if (locatedAt is not { } at || Stopwatch.GetElapsedTime(at) >= LocateInterval)
            {
                found = await Task.Run(locate).ConfigureAwait(false);
                locatedAt = Stopwatch.GetTimestamp();
            }

            bool changed = now != status || found != installed;
            status = now;
            installed = found;
            if (now.ExecutablePath is not null)
            {
                lastSeen = now;
            }

            if (changed)
            {
                AppLog.Info($"Everything: {now.State}{(now.Problem is { } problem ? $", {problem}" : string.Empty)}.");
                StatusChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Checking for Everything failed: {ex.Message}");
        }
        finally
        {
            refreshGate.Release();
        }
    }

    /// <summary>What was opened last comes first. While Everything gives no answer, this is the list it saved when it was closed.</summary>
    /// <param name="searchText">Null for all.</param>
    public async Task<IReadOnlyList<EverythingPick>> GetPicksAsync(string? searchText, CancellationToken cancellationToken = default)
    {
        await RefreshAsync().ConfigureAwait(false);
        if (status is { State: EverythingState.Ready } ready)
        {
            try
            {
                return await client.QueryAsync(ready, EverythingQuery.Picks(searchText), QueryTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or FormatException)
            {
                AppLog.Warn($"Asking Everything failed: {ex.Message}");
            }
        }

        return await Task.Run(() => ReadSavedPicks(searchText), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Blocks for a moment when Everything hangs, so not on the UI thread.</summary>
    public bool ShowInEverything(string path)
    {
        string show = EverythingQuery.ShowCommandLine(path);
        return (State is EverythingState.Ready or EverythingState.Loading && client.RunCommandLine(status, show)) || Start(show);
    }

    public bool StartEverything() => Start("-startup");

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        client.Dispose();
    }

    private bool Start(string arguments)
    {
        if (Startable() is not { } start)
        {
            return false;
        }

        try
        {
            // Through the shell, so that it does not inherit this process's handles.
            string instance = string.IsNullOrEmpty(start.Instance) ? string.Empty : $"-instance \"{start.Instance}\" ";
            using var process = Process.Start(new ProcessStartInfo(start.Program, instance + arguments) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            AppLog.Warn($"Starting Everything failed: {ex.Message}");
            return false;
        }
    }

    private (string Program, string? Instance)? Startable() =>
        File.Exists(installed) ? (installed, null)
        : File.Exists(lastSeen?.ExecutablePath) ? (lastSeen.ExecutablePath, lastSeen.Instance)
        : null;

    private List<EverythingPick> ReadSavedPicks(string? searchText)
    {
        var seen = lastSeen;
        if ((seen?.ExecutablePath ?? installed) is not { } program)
        {
            return [];
        }

        var file = EverythingRunHistoryFile
            .CandidatePaths(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Path.GetDirectoryName(program), seen?.Instance)
            .Select(path => new FileInfo(path))
            .Where(found => found.Exists && found.Length <= EverythingRunHistoryFile.MaxFileBytes)
            .MaxBy(found => found.LastWriteTimeUtc);
        if (file is null)
        {
            return [];
        }

        try
        {
            // Opened so that Everything can write, replace and delete it.
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string[] words = (searchText ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return [.. EverythingRunHistoryFile.Parse(reader.ReadToEnd())
                .Where(pick => words.All(word => pick.FullPath.Contains(word, StringComparison.OrdinalIgnoreCase)))
                .Select(pick => (Pick: pick, Presence: FileOnDisk.Check(pick.FullPath)))
                .Where(found => found.Presence != FilePresence.Missing)
                .Select(found => found.Presence == FilePresence.OnDisk ? found.Pick with { IsFolder = Directory.Exists(found.Pick.FullPath) } : found.Pick)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Reading Everything's saved list failed: {ex.Message}");
            return [];
        }
    }
}
