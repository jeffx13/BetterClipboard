using System.Diagnostics;
using System.Security.Principal;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Localization;
using BetterClipboard.Windows.Cli;
using BetterClipboard.Windows.Imaging;
using BetterClipboard.Windows.Shell;

namespace BetterClipboard.App;

/// <summary>Answers bclip, the command-line tool, through a pipe only this Windows user can open.</summary>
public sealed partial class AppController
{
    private readonly SemaphoreSlim commandLineGate = new(1, 1);
    private CliPipeServer? commandLine;

    public static string CommandLineFolder => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    /// <summary>Why bclip gets no answer although it is switched on; null when it does.</summary>
    public string? CommandLineProblem { get; private set; }

    public static Task<bool> AddCommandLineToPathAsync() => Task.Run(() => UserPath.Add(CommandLineFolder));

    private async Task SetCommandLineAsync(bool enabled)
    {
        await commandLineGate.WaitAsync();
        try
        {
            if (enabled && commandLine is null)
            {
                var processor = new CliCommandProcessor(History, Monitor, pictures, () => Settings.Current, CaptureStatistics, Version);
                string user = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("Windows named no user.");
                using var self = Process.GetCurrentProcess();
                var server = new CliPipeServer(CliEndpoint.PipeName(user, self.SessionId, Paths.InstanceScope), processor.ExecuteAsync);
                try
                {
                    server.Start();
                    commandLine = server;
                    CommandLineProblem = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn($"bclip gets no answers: {ex.Message}");
                    CommandLineProblem = UiText.Format($"Another program uses the connection bclip needs ({ex.Message}).");
                    await server.DisposeAsync();
                }
            }
            else if (!enabled && commandLine is not null)
            {
                await commandLine.DisposeAsync();
                commandLine = null;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Switching the command-line access failed.", ex);
        }
        finally
        {
            commandLineGate.Release();
        }
    }

    private CliCaptureStats? CaptureStatistics() => monitor?.Statistics is { } s
        ? new CliCaptureStats(s.Notifications, s.Read, s.Captured, s.Superseded, s.SelfWrites, s.LockedOut, s.Recovered)
        : null;
}
