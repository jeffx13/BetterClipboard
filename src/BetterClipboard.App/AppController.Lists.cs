using System.ComponentModel;
using System.Diagnostics;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Everything;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Shells;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Import;
using BetterClipboard.Windows.Integrations;
using BetterClipboard.Windows.Shell;

namespace BetterClipboard.App;

/// <summary>The lists of other apps, each with a tab of its own: what is read from where, and whether the tab exists.</summary>
public sealed partial class AppController
{
    private ScreenshotsIntegration<ShareXInstallation>? shareX;
    private ScreenshotsIntegration<WindowsScreenshotsLocation>? screenshots;
    private NotepadPlusPlusIntegration? notepadPlusPlus;
    private RunHistoryIntegration? runHistory;
    private EverythingIntegration? everything;
    private PowerShellHistorySource? powerShell;
    private CmdHistorySource? cmd;
    private AgentPromptsIntegration? claudeCode;
    private AgentPromptsIntegration? codex;
    private HashSet<ClipFilter> filled = [];

    /// <summary>What a tab holds, or whether there is one, may have changed.</summary>
    public event EventHandler<ClipFilter>? ListChanged;

    public EverythingIntegration? Everything => everything;

    public PowerShellHistorySource? PowerShell => powerShell;

    private AgentPromptsIntegration? PromptsOf(PromptAgent agent) => agent == PromptAgent.Codex ? codex : claudeCode;

    /// <summary>Whether the list is switched on in Settings.</summary>
    private bool IsListOn(ClipFilter tab)
    {
        var current = Settings.Current;
        return tab switch
        {
            ClipFilter.ShareX => current.ImportShareXScreenshots,
            ClipFilter.Snipping => current.ImportWindowsScreenshots,
            ClipFilter.Run => current.RecordRunHistory,
            ClipFilter.Everything => current.ShowEverythingTab,
            ClipFilter.PowerShell => current.ShowPowerShellTab,
            ClipFilter.Cmd => current.ShowCmdTab,
            ClipFilter.ClaudeCode => current.KeepClaudeCodePrompts,
            ClipFilter.Codex => current.KeepCodexPrompts,
            ClipFilter.NotepadPlusPlus => current.KeepNotepadPlusPlusTabs || current.RecordNotepadPlusPlusFiles,
            _ => true,
        };
    }

    /// <summary>Whether the tab exists now: its list is on, and there is something it can show.</summary>
    public bool HasTab(ClipFilter tab) => IsListOn(tab) && tab switch
    {
        ClipFilter.ShareX => shareX?.Folders?.IsInstalled == true,
        ClipFilter.Everything => everything?.IsAvailable == true,
        ClipFilter.Snipping or ClipFilter.Run or ClipFilter.NotepadPlusPlus or ClipFilter.PowerShell or ClipFilter.ClaudeCode or ClipFilter.Codex => filled.Contains(tab),
        _ => true,
    };

    /// <summary>What keeps a list from working; null when nothing does.</summary>
    public string? ListProblem(StoredSource list) => StoredData.TabOf(list) switch
    {
        ClipFilter.Snipping when screenshots?.Folders?.SnippingToolSavesFiles == false =>
            UiText.Translate("Snipping Tool saves no files: “Automatically save original screenshots” is off in its settings."),
        ClipFilter.ShareX when shareX?.Folders?.IsInstalled != true => UiText.Translate("Not installed."),
        ClipFilter.NotepadPlusPlus when notepadPlusPlus?.Location.IsInstalled != true => UiText.Translate("Not installed."),
        ClipFilter.NotepadPlusPlus when list == StoredSource.NotepadPlusPlusTabs && notepadPlusPlus?.Location.KeepsUnsavedTabs == false =>
            UiText.Translate("Notepad++ keeps no unsaved tabs: “Enable session snapshot and periodic backup” is off in its settings."),
        ClipFilter.Everything when everything is { IsAvailable: false } => UiText.Translate("Everything is not running."),
        ClipFilter.PowerShell when !filled.Contains(ClipFilter.PowerShell) => UiText.Translate("PowerShell has no saved commands yet."),
        ClipFilter.ClaudeCode when !filled.Contains(ClipFilter.ClaudeCode) => UiText.Translate("Not found on this PC."),
        ClipFilter.Codex when !filled.Contains(ClipFilter.Codex) => UiText.Translate("Not found on this PC."),
        _ => null,
    };

    public async Task<IReadOnlyList<ShellCommand>> GetCommandsAsync(ShellKind shell, CancellationToken cancellationToken) =>
        shell == ShellKind.PowerShell
            ? powerShell is { } source ? await Task.Run(source.ReadCommands, cancellationToken) : []
            : cmd is { } windows ? await windows.GetCommandsAsync(cancellationToken) : [];

    /// <summary>Reads what a list's app wrote last, just before the list is shown.</summary>
    public async Task CatchUpAsync(ClipFilter tab)
    {
        try
        {
            switch (tab)
            {
                case ClipFilter.ClaudeCode or ClipFilter.Codex:
                    if (PromptsOf(tab == ClipFilter.Codex ? PromptAgent.Codex : PromptAgent.ClaudeCode) is { IsRunning: true } reader)
                    {
                        await reader.CatchUpAsync(TimeSpan.FromMilliseconds(600));
                    }

                    break;
                case ClipFilter.Run when runHistory is not null:
                    await runHistory.RescanAsync();
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Catching up the {tab} list failed: {ex.Message}");
        }
    }

    /// <summary>Takes what another app's own list knows of a kept item off that list; it would show up again once the item is deleted.</summary>
    public async Task HideTwinAsync(ClipEntry entry, ClipFilter tab)
    {
        switch (tab)
        {
            case ClipFilter.PowerShell or ClipFilter.Cmd:
                var typed = await GetCommandsAsync(tab == ClipFilter.Cmd ? ShellKind.Cmd : ShellKind.PowerShell, CancellationToken.None);
                if (typed.FirstOrDefault(command => command.ContentHash == entry.ContentHash) is { } twin)
                {
                    await TypedCommand.From(twin).HideAsync(History);
                }

                break;
            case ClipFilter.ClaudeCode or ClipFilter.Codex:
                await History.DeletePromptsAsync(tab == ClipFilter.Codex ? PromptAgent.Codex : PromptAgent.ClaudeCode, entry.ContentHash);
                break;
            case ClipFilter.Everything when entry.Kind == ClipKind.Files && await GetTextAsync(entry) is { } path && !path.Contains('\n', StringComparison.Ordinal):
                await OpenedFile.From(new EverythingPick(path, IsFolder: false, RunCount: 1, LastOpened: null), program: null).HideAsync(History);
                break;
        }
    }

    public Task<bool> ShowInEverythingAsync(string path) =>
        everything is { } integration ? Task.Run(() => integration.ShowInEverything(path)) : Task.FromResult(false);

    public Task<bool> StartEverythingAsync() =>
        everything is { } integration ? Task.Run(integration.StartEverything) : Task.FromResult(false);

    /// <summary>Starts a text as Win+R would.</summary>
    /// <returns>What went wrong, in the user's language; null when it started.</returns>
    public async Task<string?> RunAsync(string command, bool asAdministrator, nint ownerWindow)
    {
        var result = await RunCommandLauncher.RunAsync(command, asAdministrator, ownerWindow);
        if (result.Outcome != RunCommandOutcome.Started)
        {
            return result.Describe();
        }

        if (runHistory is not null)
        {
            await runHistory.RecordRunAsync(command);
        }

        return null;
    }

    /// <param name="seenUntil">Leaves out what was copied before; null brings everything.</param>
    /// <returns>What became of it, for the user.</returns>
    public async Task<string> ImportWindowsHistoryAsync(DateTimeOffset? seenUntil = null)
    {
        try
        {
            var (created, status) = await WindowsHistory.ImportAsync(seenUntil);
            return created > 0 ? UiText.Plural(created, $"Imported {created:N0} item.", $"Imported {created:N0} items.") : status switch
            {
                WindowsHistoryStatus.TurnedOff => UiText.Translate("Windows' own history is turned off, so there is nothing to import."),
                WindowsHistoryStatus.Denied => UiText.Translate("Windows did not let BetterClipboard read its history. Try again with this window in front."),
                WindowsHistoryStatus.Failed => UiText.Translate("Windows' history could not be read. Try again later."),
                _ => UiText.Translate("Nothing new to import."),
            };
        }
        catch (Exception ex)
        {
            AppLog.Error("Importing Windows' history failed.", ex);
            return UiText.Format($"The import failed: {ex.Message}");
        }
    }

    /// <summary>Deletes what a list keeps in the history. Readers of prompts rest meanwhile, so that they do not put it back.</summary>
    public async Task DeleteStoredAsync(IReadOnlyList<StoredPart> parts)
    {
        var readers = parts.Select(p => p.Agent).OfType<PromptAgent>().Distinct().Select(PromptsOf).OfType<AgentPromptsIntegration>().Where(r => r.IsRunning).ToList();
        foreach (var reader in readers)
        {
            await reader.SetEnabledAsync(false);
        }

        try
        {
            await History.DeleteStoredAsync(parts);
            if (parts.Any(p => p.Kind == StoredPartKind.KeptCommands) && cmd is not null)
            {
                await cmd.ForgetKeptAsync();
            }
        }
        finally
        {
            foreach (var reader in readers)
            {
                await reader.SetEnabledAsync(IsListOn(TabOf(reader.Agent)));
            }

            LookForLists();
        }
    }

    public void OpenDataFolder() => _ = OpenAsync("explorer.exe", $"\"{Paths.DataDirectory}\"");

    /// <summary>Opens a file, folder or address with the program Windows has for it.</summary>
    /// <returns>What went wrong, in the user's language; null when it opened.</returns>
    public static async Task<string?> OpenAsync(string target, string arguments = "")
    {
        try
        {
            await Task.Run(() => Process.Start(new ProcessStartInfo(target, arguments) { UseShellExecute = true })?.Dispose());
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            AppLog.Warn($"Opening something from the panel failed: {ex.Message}");
            return UiText.Format($"Could not open it: {ex.Message}");
        }
    }

    private static ClipFilter TabOf(PromptAgent agent) => agent == PromptAgent.Codex ? ClipFilter.Codex : ClipFilter.ClaudeCode;

    private void StartLists()
    {
        long MaxItemBytes() => rules.MaxItemBytes;
        var current = Settings.Current;
        shareX = new(
            "ShareX", "sharex.last_seen_utc", () => LastPlace.LocateAsync(History, "sharex.executable", ShareXLocator.Locate, found => found.ExecutablePath), History, MaxItemBytes);
        shareX.Changed += (_, _) => RaiseListChanged(ClipFilter.ShareX);
        screenshots = new("Windows", "screenshots.last_seen_utc", () => Task.FromResult(WindowsScreenshotsLocator.Locate()), History, MaxItemBytes);
        notepadPlusPlus = new NotepadPlusPlusIntegration(History, MaxItemBytes);
        runHistory = new RunHistoryIntegration(History);
        powerShell = new PowerShellHistorySource();
        cmd = new CmdHistorySource(History, () => Settings.Current.IsCapturePaused, ExecutablePath);
        cmd.StatusChanged += (_, _) => RaiseListChanged(ClipFilter.Cmd);
        claudeCode = new AgentPromptsIntegration(History, new ClaudeCodePromptSource());
        codex = new AgentPromptsIntegration(History, new CodexPromptSource());
        History.PromptsChanged += (_, agent) => ui.TryEnqueueGuarded(() =>
        {
            if (!filled.Contains(TabOf(agent)))
            {
                LookForLists();
            }

            ListChanged?.Invoke(this, TabOf(agent));
        });
        SwitchEverything(current.ShowEverythingTab);
        LookForLists();
        _ = StartAsync("ShareX", () => shareX.SetEnabledAsync(current.ImportShareXScreenshots));
        _ = StartAsync("Windows screenshots", () => screenshots.SetEnabledAsync(current.ImportWindowsScreenshots));
        _ = StartAsync("Notepad++", () => notepadPlusPlus.SetEnabledAsync(current.KeepNotepadPlusPlusTabs, current.RecordNotepadPlusPlusFiles));
        _ = StartAsync("Win+R", () => runHistory.SetEnabledAsync(current.RecordRunHistory));
        _ = StartAsync("Command Prompt", () => cmd.SetEnabledAsync(current.ShowCmdTab));
        _ = StartAsync("Claude Code", () => claudeCode.SetEnabledAsync(current.KeepClaudeCodePrompts));
        _ = StartAsync("Codex", () => codex.SetEnabledAsync(current.KeepCodexPrompts));
    }

    private async Task ApplyListsAsync(AppSettings current)
    {
        SwitchEverything(current.ShowEverythingTab);
        await StartAsync("ShareX", () => shareX!.SetEnabledAsync(current.ImportShareXScreenshots));
        await StartAsync("Windows screenshots", () => screenshots!.SetEnabledAsync(current.ImportWindowsScreenshots));
        await StartAsync("Notepad++", () => notepadPlusPlus!.SetEnabledAsync(current.KeepNotepadPlusPlusTabs, current.RecordNotepadPlusPlusFiles));
        await StartAsync("Win+R", () => runHistory!.SetEnabledAsync(current.RecordRunHistory));
        await StartAsync("Command Prompt", () => cmd!.SetEnabledAsync(current.ShowCmdTab));
        await StartAsync("Claude Code", () => claudeCode!.SetEnabledAsync(current.KeepClaudeCodePrompts));
        await StartAsync("Codex", () => codex!.SetEnabledAsync(current.KeepCodexPrompts));
        ListChanged?.Invoke(this, ClipFilter.All);
    }

    private static async Task StartAsync(string list, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            AppLog.Error($"Switching the {list} list failed.", ex);
        }
    }

    /// <summary>Catches up with programs installed, started or moved since: at each opening of the panel and of Settings.</summary>
    private void RefreshLists()
    {
        if (IsExiting)
        {
            return;
        }

        LookForLists();
        _ = everything?.RefreshAsync();
        _ = shareX?.RefreshAsync();
        _ = notepadPlusPlus?.RefreshAsync();
        _ = screenshots?.RefreshAsync();
    }

    private void SwitchEverything(bool on)
    {
        if (on && everything is null)
        {
            everything = new EverythingIntegration();
            everything.StatusChanged += (_, _) => RaiseListChanged(ClipFilter.Everything);
            _ = everything.RefreshAsync();
        }
        else if (!on && everything is not null)
        {
            everything.Dispose();
            everything = null;
        }
    }

    /// <summary>Finds out which lists have something to show: an empty one gets no tab.</summary>
    private async void LookForLists()
    {
        try
        {
            var found = await Task.Run(async () =>
            {
                var tabs = (await History.FindFilledAsync(ClipFilter.Snipping, ClipFilter.Run, ClipFilter.NotepadPlusPlus).ConfigureAwait(false)).ToHashSet();
                if (powerShell?.HasHistory() == true)
                {
                    tabs.Add(ClipFilter.PowerShell);
                }

                foreach (var prompts in new[] { claudeCode, codex }.OfType<AgentPromptsIntegration>())
                {
                    if (prompts.HasData() || (await History.GetPromptStatsAsync(prompts.Agent).ConfigureAwait(false)).Sends > 0)
                    {
                        tabs.Add(TabOf(prompts.Agent));
                    }
                }

                return tabs;
            });
            var before = filled;
            filled = found;
            foreach (var tab in before.Union(found).Except(before.Intersect(found)).ToList())
            {
                ListChanged?.Invoke(this, tab);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Looking for the other apps' lists failed: {ex.Message}");
        }
    }

    private void RaiseListChanged(ClipFilter tab) => ui.TryEnqueueGuarded(() => ListChanged?.Invoke(this, tab));

    private async Task StopListsAsync()
    {
        IAsyncDisposable?[] all = [shareX, screenshots, notepadPlusPlus, runHistory, cmd, claudeCode, codex];
        foreach (var list in all)
        {
            if (list is not null)
            {
                await list.DisposeAsync();
            }
        }

        everything?.Dispose();
    }
}
