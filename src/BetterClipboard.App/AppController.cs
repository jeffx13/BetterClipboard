using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using BetterClipboard.App.Interop;
using BetterClipboard.App.Panel;
using BetterClipboard.App.Settings;
using BetterClipboard.App.Viewer;
using BetterClipboard.Core;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Security;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Clipboard;
using BetterClipboard.Windows.Diagnostics;
using BetterClipboard.Windows.Imaging;
using BetterClipboard.Windows.Import;
using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Security;
using BetterClipboard.Windows.Shell;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace BetterClipboard.App;

/// <summary>Holds the app together: history, clipboard, shortcuts, tray icon, the other apps' lists and the windows. Everything here runs on the UI thread.</summary>
public sealed partial class AppController
{
    /// <summary>Long enough to finish what is under way, short enough that Windows does not end the app as hung.</summary>
    private static readonly TimeSpan ExitDeadline = TimeSpan.FromSeconds(15);

    /// <summary>The usual font, and behind it what has the letters it lacks.</summary>
    private const string DefaultCodeFonts = "Cascadia Mono, Consolas, Microsoft YaHei UI";

    private static readonly Lazy<string> InstalledCodeFont = new(() => CodeFonts.Installed().Contains("Cascadia Mono") ? "Cascadia Mono" : "Consolas");

    private readonly DispatcherQueue ui;
    private readonly StartupOptions options;
    private readonly List<FloatWindow> floats = [];
    private ClipHistoryService? history;
    private bool historyIsNew;
    private bool toldNotKept;
    private WindowsHistoryImporter? importer;
    private ClipboardMonitor? monitor;
    private TrimWriteBack? trimWriteBack;
    private HotkeyService? hotkeys;
    private TrayIcon? tray;
    private ForegroundTracker? foreground;
    private nint lastWindow;
    private CrashWatch? crashWatch;
    private DispatcherQueueTimer? heartbeat;
    private DispatcherQueueTimer? memoryTimer;
    private PanelWindow? panel;
    private FontFamily? codeFont;
    private SettingsWindow? settingsWindow;
    private volatile CaptureRules rules = new();
    private string appliedHotkeys = string.Empty;
    private string appliedLanguage = string.Empty;
    private RetentionPolicy? appliedRetention;
    /// <summary>Never disposed: what follows the exit can stall, too.</summary>
    private Timer? exitDeadline;

    private bool applyingSettings;
    private bool settingsChangedMeanwhile;

    public AppController(DispatcherQueue ui, StartupOptions options, AppPaths paths)
    {
        this.ui = ui;
        this.options = options;
        Paths = paths;
        Settings = new SettingsStore(paths.SettingsPath);
    }

    /// <summary>On the UI thread, like every event here.</summary>
    public event EventHandler<ClipChangedEventArgs>? HistoryChanged;

    public event EventHandler? GroupsChanged;

    public event EventHandler? ForgottenChanged;

    public event EventHandler? HotkeysChanged;

    public event EventHandler? SettingsApplied;

    public static string Version { get; } =
        typeof(AppController).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "BetterClipboard.exe");

    public static string IconPath => AssetPath("BetterClipboard.ico");

    public AppPaths Paths { get; }

    public SettingsStore Settings { get; }

    public ClipHistoryService History => history ?? throw new InvalidOperationException("The app has not started.");

    public bool IsExiting { get; private set; }

    /// <summary>The shortcuts that open nothing, each with the Win32 error that says why.</summary>
    public IReadOnlyDictionary<HotkeyGesture, int> RefusedHotkeys => hotkeys?.Refused ?? new Dictionary<HotkeyGesture, int>();

    public void Start()
    {
        Paths.EnsureCreated();
        AppLog.Initialize(Paths.LogDirectory);
        AppLog.Info($"BetterClipboard {Version} starts (data: {Paths.DataDirectory}{(options.Background ? ", in the background" : string.Empty)}{(options.Crashes is null ? string.Empty : ", after a crash")}).");
        Settings.Load();
        Settings.Changed += (_, next) =>
        {
            rules = CaptureRules.FromSettings(next);
            ui.TryEnqueueGuarded(() => _ = ApplySettingsAsync());
        };
        rules = CaptureRules.FromSettings(Settings.Current);
        ApplyLanguage();
        StartCrashWatch();
        StartHistory();
        StartClipboard();
        StartPictures();
        StartLists();
        _ = LoadDraftsAsync();
        hotkeys = new HotkeyService();
        hotkeys.Pressed += (_, context) => ui.TryEnqueueGuarded(DispatcherQueuePriority.High, () => OnHotkey(context));
        _ = ApplyHotkeysAsync();
        StartTrayIcon();
        _ = SetCommandLineAsync(Settings.Current.EnableCommandLine);
        _ = WarmUpPanelAsync();
        if (!options.Background)
        {
            ShowSettings();
        }
    }

    public void ShowSettings(string? page = null)
    {
        if (IsExiting)
        {
            return;
        }

        if (settingsWindow is null)
        {
            settingsWindow = new SettingsWindow(this);
            settingsWindow.OnceClosed(() =>
            {
                settingsWindow = null;
                FreeMemorySoon();
            });
        }

        settingsWindow.Present(page);
        RefreshLists();
    }

    public void ShowFlyout(ForegroundContext context)
    {
        if (!IsExiting)
        {
            Panel.Show(context);
            ui.TryEnqueueGuarded(DispatcherQueuePriority.Low, RefreshLists);
        }
    }

    /// <summary>The font of code, commands and paths, with those that have the letters it lacks.</summary>
    public FontFamily CodeFont
    {
        get
        {
            string wanted = Settings.Current.CodeFont is { Length: > 0 } chosen ? $"{chosen}, {DefaultCodeFonts}" : DefaultCodeFonts;
            return codeFont?.Source == wanted ? codeFont : codeFont = new FontFamily(wanted);
        }
    }

    /// <summary>The same for a text box, which takes one name only and finds missing letters by itself.</summary>
    public string CodeFontName => Settings.Current.CodeFont is { Length: > 0 } chosen ? chosen : UsualCodeFont;

    public static string UsualCodeFont => InstalledCodeFont.Value;

    /// <summary>Follows the choice in Settings for the app's own windows and those of this <paramref name="root"/>.</summary>
    public void ApplyTheme(FrameworkElement root)
    {
        root.RequestedTheme = Settings.Current.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        root.FlowDirection = UiText.Current.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    /// <summary>Registers the shortcuts that open the panel; the ones Windows owns are taken over with a keyboard hook.</summary>
    private async Task ApplyHotkeysAsync()
    {
        if (hotkeys is null)
        {
            return;
        }

        var texts = Settings.Current.OpenHotkeys;
        appliedHotkeys = string.Join('\n', texts);
        var gestures = HotkeyList.Parse(texts);
        if (gestures.Count == 0)
        {
            gestures = HotkeyList.Parse([AppSettings.DefaultHotkey]);
        }

        // A second copy with its own data (tests, development) leaves the keys of the installed one alone.
        bool takeOver = Paths.InstanceScope is null || !SingleInstance.IsRunning(AppPaths.DefaultInstanceName);
        await hotkeys.ApplyAsync(gestures, takeOver);
        HotkeysChanged?.Invoke(this, EventArgs.Empty);
    }

    public void OpenFloat(string? text, bool isCode, FloatPicture? picture, Func<Task<string?>> copy, FloatRect workArea, double scale, FloatRect anchor)
    {
        try
        {
            var window = new FloatWindow(this, text, isCode, picture, copy, workArea, scale, anchor, floats.Count);
            floats.Add(window);
            window.OnceClosed(() => floats.Remove(window));
            window.Present();
        }
        catch (Exception ex)
        {
            AppLog.Error("Floating an item failed.", ex);
        }
    }

    public async Task ExitAsync()
    {
        if (!IsExiting)
        {
            LimitExit();
            await StopAsync();
            Application.Current.Exit();
        }
    }

    /// <summary>Ends all that belongs to this controller. The program goes on: in dev/ui another one follows.</summary>
    internal async Task StopAsync()
    {
        IsExiting = true;
        AppLog.Info("Exiting.");
        heartbeat?.Stop();
        crashWatch?.Dispose();
        hotkeys?.Dispose();
        try
        {
            if (panel is not null)
            {
                await panel.CloseForExitAsync();
            }

            settingsWindow?.Close();
            CloseFloats();
            await SetCommandLineAsync(enabled: false);
            await StopListsAsync();
            pictureText?.Dispose();
            trimWriteBack?.Dispose();
            monitor?.Dispose();
            if (history is not null)
            {
                await history.DisposeAsync();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Exiting did not go cleanly.", ex);
        }

        foreground?.Dispose();
        tray?.Dispose();
        AppLog.Shutdown();
    }

    /// <summary>Gives the memory of closed windows and shown pictures back to Windows once the app has rested.</summary>
    internal void FreeMemorySoon()
    {
        if (memoryTimer is null)
        {
            memoryTimer = ui.CreateTimer();
            memoryTimer.Interval = TimeSpan.FromSeconds(30);
            memoryTimer.IsRepeating = false;
            memoryTimer.Tick += (_, _) => UiCallbacks.Run(() =>
            {
                if (panel?.IsOpen != true && settingsWindow is null)
                {
                    _ = Task.Run(() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true));
                }
            });
        }

        memoryTimer.Stop();
        memoryTimer.Start();
    }

    private PanelWindow Panel => panel ??= new PanelWindow(this);

    private async Task WarmUpPanelAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (!IsExiting && panel is null)
        {
            await Panel.WarmUpAsync();
        }
    }

    private void OnHotkey(ForegroundContext context)
    {
        if (IsExiting)
        {
            return;
        }

        if (panel is not { IsOpen: true } open || (open.StaysOpen && !open.HasKeys))
        {
            ShowFlyout(context);
        }
        else
        {
            open.CloseByUser();
        }
    }

    private void OnTrayClicked()
    {
        if (panel is { IsOpen: true } open)
        {
            open.CloseByUser();
        }
        else if (panel?.WasJustPutAway != true)
        {
            OpenFromTray();
        }
    }

    /// <summary>The panel pastes into the window the user came from, as when it opens by its shortcut.</summary>
    private void OpenFromTray()
    {
        var last = ForegroundContext.LastUsed(lastWindow);
        if (last.TargetWindow != 0)
        {
            ForegroundHelper.Activate(last.TargetWindow);
        }

        ShowFlyout(last);
    }

    private void StartHistory()
    {
        history = new ClipHistoryService(OpenStore(), pictures, () => rules) { FileRecycler = new ShellFileRecycler() };
        history.Changed += (_, e) => ui.TryEnqueueGuarded(() =>
        {
            NoteChangeForDrafts(e);
            HistoryChanged?.Invoke(this, e);
        });
        history.GroupsChanged += (_, _) => ui.TryEnqueueGuarded(() => GroupsChanged?.Invoke(this, EventArgs.Empty));
        history.ForgottenChanged += (_, _) => ui.TryEnqueueGuarded(() => ForgottenChanged?.Invoke(this, EventArgs.Empty));
        history.RecyclingFailed += (_, files) => ui.TryEnqueueGuarded(() => Tell(ScreenshotFilesText.NotMoved(files)));
        history.BudgetWarning += (_, warning) => ui.TryEnqueueGuarded(() =>
            Notify(HistoryLimitsText.NotificationTitle(warning), HistoryLimitsText.NotificationText(warning),
                () => ui.TryEnqueueGuarded(() => ShowSettings(SettingsWindow.HistoryPage))));
        history.Start();
        appliedRetention = rules.Retention;
        _ = history.DeletePendingAsync();
        _ = history.PruneAsync();
    }

    private WindowsHistoryImporter WindowsHistory => importer ??= new WindowsHistoryImporter(History);

    private ClipStore OpenStore()
    {
        var identity = MachineIdentity.Current();
        var binding = MachineBinding.Derive(identity.MachineGuid, identity.UserSid);
        try
        {
            var opened = MachineBoundHistory.Open(Paths, new DpapiKeyProtector(), binding, DateTimeOffset.Now);
            AppLog.Info($"History opened{(opened.CreatedKey ? " with a new key" : string.Empty)}: {opened.StoreDirectory}");
            if (opened.SetAside is { } folder)
            {
                AppLog.Warn($"The history could not be read and was set aside at '{folder}': {opened.Reason}");
                historyIsNew = true;
            }

            return opened.Store;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(binding);
        }
    }

    private void StartClipboard()
    {
        monitor = new ClipboardMonitor(
            () => new CaptureOptions
            {
                PreserveAllFormats = Settings.Current.PreserveAllFormats,
                CaptureImages = Settings.Current.CaptureImages,
                CaptureFiles = Settings.Current.CaptureFiles,
                MaxItemBytes = rules.MaxItemBytes,
            },
            new SourceAppResolver());
        monitor.Captured += (_, capture) => _ = RecordAsync(capture);
        monitor.TooLarge += (_, _) => ui.TryEnqueueGuarded(() =>
        {
            if (!Settings.Current.IsCapturePaused)
            {
                string largest = ByteSizeText.Format(rules.MaxItemBytes < CaptureRules.LargestItem ? rules.MaxItemBytes : 1L << 30);
                Notify(UiText.Translate("This copy is too large to keep"), UiText.Format($"Copies of up to {largest} are kept. It is still on the clipboard."));
            }
        });
        trimWriteBack = new TrimWriteBack(History, monitor);

        // Asked before the first copy is seen, which moves it on.
        var seenUntil = WindowsHistory.SeenUntil;
        monitor.Seen += (_, at) => WindowsHistory.See(at);
        monitor.Start();
        WindowsHistory.See(DateTimeOffset.UtcNow);
        if (Settings.Current.ImportWindowsHistoryOnStartup)
        {
            _ = ImportWindowsHistoryAsync(seenUntil);
        }
    }

    /// <summary>A copy that cannot be kept must not get lost in silence. Until copies are kept again, once is enough.</summary>
    private async Task RecordAsync(ClipCapture capture)
    {
        try
        {
            await History.AddAsync(capture);
            toldNotKept = false;
        }
        catch (Exception ex) when (!IsExiting)
        {
            AppLog.Error("A copy could not be kept.", ex);
            string reason = ex is SqliteException { SqliteErrorCode: SQLitePCL.raw.SQLITE_FULL }
                ? UiText.Translate("The disk with the history is full. Once there is room, copies are kept again.")
                : UiText.Format($"The history could not be written: {ex.Message}");
            ui.TryEnqueueGuarded(() =>
            {
                if (!toldNotKept)
                {
                    toldNotKept = true;
                    Notify(UiText.Translate("Copies are not being kept"), reason);
                }
            });
        }
    }

    /// <summary>Says something in the panel, or once that is gone, as a notification.</summary>
    internal void Tell(string text)
    {
        if (panel is { IsOpen: true } open)
        {
            open.Notify(text);
        }
        else
        {
            Notify("BetterClipboard", text);
        }
    }

    private void Notify(string title, string text, Action? clicked = null)
    {
        Headless.Notified = $"{title}: {text}";
        tray?.ShowNotification(title, text, clicked);
    }

    private void StartTrayIcon()
    {
        foreground = new ForegroundTracker(window => lastWindow = window);
        foreground.Start();
        tray = new TrayIcon(TrayPicture, TrayTooltip);
        tray.Invoked += (_, _) => ui.TryEnqueueGuarded(OnTrayClicked);
        tray.MenuProvider = BuildTrayMenu;
        tray.CloseRequested += (_, _) =>
        {
            // From here on: a UI thread that hangs would never begin the exit.
            LimitExit();
            ui.TryEnqueueGuarded(DispatcherQueuePriority.High, () => _ = ExitAsync());
        };
        if (historyIsNew)
        {
            tray.ShowNotification(
                UiText.Translate("A new clipboard history was started"),
                UiText.Translate("The earlier one cannot be read on this PC. It was kept in the data folder. Click to open the folder."),
                () => ui.TryEnqueueGuarded(OpenDataFolder));
        }
    }

    private static string AssetPath(string file) => Path.Combine(AppContext.BaseDirectory, "Assets", file);

    private string TrayPicture => Settings.Current.IsCapturePaused ? AssetPath("BetterClipboardPaused.ico") : IconPath;

    private string TrayTooltip => Settings.Current.IsCapturePaused
        ? UiText.Translate("BetterClipboard — paused")
        : UiText.Format($"BetterClipboard — {Settings.Current.OpenHotkey} to open");

    private List<TrayMenuItem> BuildTrayMenu()
    {
        List<TrayMenuItem> items =
        [
            Item(UiText.Format($"Open clipboard\t{Settings.Current.OpenHotkey}"), OpenFromTray),
            Item(UiText.Translate("Settings…"), () => ShowSettings()),
            TrayMenuItem.Separator,
            Item(UiText.Translate("Pause recording"), TogglePause) with { IsChecked = Settings.Current.IsCapturePaused },
            TrayMenuItem.Separator,
            Item(UiText.Translate("Exit"), () => _ = ExitAsync()),
        ];
        if (floats.Count > 0)
        {
            items.Insert(2, Item(UiText.Translate("Close all floating items"), CloseFloats));
        }

        return items;

        TrayMenuItem Item(string text, DispatcherQueueHandler action) => new(text, () => ui.TryEnqueueGuarded(action));
    }

    internal void TogglePause() => Settings.Update(s => s with { IsCapturePaused = !s.IsCapturePaused });

    private void CloseFloats()
    {
        foreach (var window in floats.ToArray())
        {
            window.Close();
        }
    }

    private void StartCrashWatch()
    {
        if (Headless.IsOn || Debugger.IsAttached)
        {
            return;
        }

        try
        {
            crashWatch = CrashWatch.Start(ExecutablePath, options.Crashes);
            heartbeat = ui.CreateTimer();
            heartbeat.Interval = CrashWatch.BeatInterval;
            heartbeat.Tick += (_, _) => UiCallbacks.Run(crashWatch.Beat);
            heartbeat.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            AppLog.Warn($"Nothing starts the app again after a crash: {ex.Message}");
        }
    }

    /// <summary>One run at a time, always with the newest settings, so that quick changes cannot end with an older one.</summary>
    private async Task ApplySettingsAsync()
    {
        settingsChangedMeanwhile = true;
        if (applyingSettings)
        {
            return;
        }

        applyingSettings = true;
        try
        {
            while (settingsChangedMeanwhile && !IsExiting)
            {
                settingsChangedMeanwhile = false;
                await ApplyAsync(Settings.Current);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Applying the settings failed.", ex);
        }
        finally
        {
            applyingSettings = false;
        }
    }

    private async Task ApplyAsync(AppSettings current)
    {
        if (current.InterfaceLanguage != appliedLanguage)
        {
            await ChangeLanguageAsync();
        }

        tray?.Show(TrayPicture, TrayTooltip);
        foreach (var window in floats)
        {
            window.ApplyLook();
        }

        panel?.ApplySettings();
        SettingsApplied?.Invoke(this, EventArgs.Empty);
        if (string.Join('\n', current.OpenHotkeys) != appliedHotkeys)
        {
            await ApplyHotkeysAsync();
        }

        ApplyPictureTextSearch();
        await SetCommandLineAsync(current.EnableCommandLine);
        await ApplyListsAsync(current);
        if (rules.Retention != appliedRetention)
        {
            appliedRetention = rules.Retention;
            await History.PruneAsync();
        }
    }

    private async Task ChangeLanguageAsync()
    {
        ApplyLanguage();
        if (panel is { } old)
        {
            panel = null;
            await old.CloseForExitAsync();
            _ = WarmUpPanelAsync();
        }

        if (settingsWindow is { } shown)
        {
            string page = shown.Page;
            shown.Close();
            ShowSettings(page);
        }
    }

    private void ApplyLanguage()
    {
        appliedLanguage = Settings.Current.InterfaceLanguage;
        UiText.Language = appliedLanguage;
        var names = UiText.Current.WindowsLanguageNames;
        if (names.Count == 0)
        {
            return;
        }

        // The words Windows' own controls bring along, such as the menu of a text box.
        if (!ProcessLanguages.TryPrefer(names, out int error))
        {
            AppLog.Warn($"Windows did not take the language {UiText.Current.Tag} for its own controls (error {error}).");
        }

        try
        {
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = names[0];
        }
        catch (Exception ex)
        {
            AppLog.Warn($"The Windows App SDK did not take the language {names[0]}: {ex.Message}");
        }
    }

    private void LimitExit() => exitDeadline ??= new Timer(_ => EndStalledExit(), null, ExitDeadline, Timeout.InfiniteTimeSpan);

    private static void EndStalledExit()
    {
        AppLog.Warn($"The exit did not finish within {ExitDeadline.TotalSeconds:0} s; ending the process.");
        AppLog.Shutdown();
        Process.GetCurrentProcess().Kill();
    }
}
