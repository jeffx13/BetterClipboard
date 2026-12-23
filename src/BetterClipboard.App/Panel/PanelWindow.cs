using System.Diagnostics;
using BetterClipboard.App.Interop;
using BetterClipboard.App.Viewer;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;

namespace BetterClipboard.App.Panel;

/// <summary>
/// The panel's window. It is created once and stays shown under DWM's cloak while it is away, so that opening it only takes
/// the cloak off. Where it can, it opens without becoming the active window: the app in front keeps the keyboard, and a hook
/// hands the panel the keys it acts on. Over Start and Search that is the only way: it stands beside them then.
/// </summary>
public sealed partial class PanelWindow : Window
{
    private const double GapFromCaret = 8;

    /// <summary>Start draws 16 beyond its window on each side.</summary>
    private const double GapFromStart = 24;

    private static readonly TimeSpan ShellCloseWait = TimeSpan.FromMilliseconds(500);

    /// <summary>A menu of the panel's own is a window too: the panel waits this long to see which one is in front.</summary>
    private static readonly TimeSpan LeaveSettles = TimeSpan.FromMilliseconds(80);

    private readonly AppController app;
    private readonly PanelView view;
    private readonly WindowHook hook;
    private ForegroundTracker? tracker;
    private FocuslessPanelInput? input;
    private ViewerWindow? viewer;
    private ClipFilter? chosenTab;
    private bool keepsAppActive;
    private int keysGeneration;
    private int opening;
    private bool finishing;
    private bool watchingLeave;
    private bool closing;
    private bool hadKeys;
    private long putAwayAt;

    public PanelWindow(AppController app)
    {
        this.app = app;
        Title = "BetterClipboard";
        Handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.Create();
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.SetIcon(AppController.IconPath);
        WindowInterop.HideFromTaskbar(AppWindow);
        WindowInterop.UseRoundedCorners(Handle);
        WindowInterop.DisableTransitions(Handle);
        WindowInterop.SetCloaked(Handle, true);
        SystemBackdrop = new SteadyAcrylic();

        view = new PanelView(app, this);
        view.PreviewKeyDown += View_PreviewKeyDown;
        view.PreviewKeyUp += View_PreviewKeyUp;
        view.CharacterReceived += View_CharacterReceived;
        Content = view;
        Activated += OnActivated;
        AppWindow.Closing += (_, _) => UiCallbacks.Run(OnClosedFromOutside);
        hook = new WindowHook(Handle, FlyoutSizing.MinimumTrackSize) { ClosedByUser = CloseByUser };
        hook.UserResized += OnUserResized;
    }

    public nint Handle { get; }

    public bool IsOpen { get; private set; }

    /// <summary>A click on the tray icon is a click outside the panel, too: that click must not open it again.</summary>
    internal bool WasJustPutAway => !IsOpen && putAwayAt != 0 && Stopwatch.GetElapsedTime(putAwayAt) < TimeSpan.FromMilliseconds(500);

    /// <summary>Grows with every opening, so that what was asked for in one is not done in the next.</summary>
    internal int TimesOpened { get; private set; }

    /// <summary>Pinned: it stays on screen after a paste and when the user goes to another app.</summary>
    public bool StaysOpen => app.Settings.Current.KeepPanelOpen;

    /// <summary>Whether keys go to the panel, by either way.</summary>
    public bool HasKeys => IsOpen && (TakesKeys || ForegroundHelper.IsForeground(Handle) || viewer is { IsOpen: true });

    /// <summary>Another app keeps the keyboard, and the panel gets the keys it acts on from a hook.</summary>
    internal bool TakesKeys => keepsAppActive && input is { IsTaking: true };

    internal bool HasKeyboard => IsOpen && !keepsAppActive;

    /// <summary>For the runs nobody sees (dev/ui.ps1).</summary>
    internal PanelView View => view;

    internal ViewerWindow? Viewer => viewer;

    /// <summary>Draws the panel once while nobody can see it, so that its first opening is quick.</summary>
    public async Task WarmUpAsync()
    {
        AppWindow.MoveTo(BoundsFor(ForegroundContext.CursorOnly()));
        AppWindow.Show(false);
        KeepOnTop();
        await view.ResetAsync();
    }

    public void Show(ForegroundContext context) => _ = ShowAsync(context);

    internal async Task ShowAsync(ForegroundContext context)
    {
        int turn = ++opening;
        try
        {
            if (context.IsShellSurface && !CanOpenBeside(context))
            {
                context = ShellSurfaces.Close(context, ShellCloseWait);
            }

            if (IsOpen)
            {
                // The tray knows no window to paste into: the former one stays.
                if (context.TargetWindow != 0 && context.TargetWindow != Handle)
                {
                    app.PasteTarget = context;
                }

                TakeKeysFrom(context);
                BecomeActiveUnlessAppKeepsIt();
                ComeToThisDesktop();
                view.AfterOpening();
                return;
            }

            if (app.Settings.Current.Placement == FlyoutPlacement.NearCaret)
            {
                context = context.WithAccessibleCaret(AccessibleCaret.DefaultDeadline);
            }

            app.PasteTarget = context;
            IsOpen = true;
            TimesOpened++;
            finishing = false;
            app.NotePanelOpen(true);
            TakeKeysFrom(context);
            if (turn != opening)
            {
                // The key hook's first start waits, and Windows lets a second press of the shortcut in: the panel is closed again.
                return;
            }

            view.PrepareToOpen();
            var before = AppWindow.Size;
            bool drawn = AppWindow.IsVisible && view.IsLoaded;
            AppWindow.MoveTo(BoundsFor(context));
            if (!AppWindow.IsVisible)
            {
                AppWindow.Show(false);
            }

            BecomeActiveUnlessAppKeepsIt();
            if (!drawn || AppWindow.Size != before)
            {
                await DrawnAsync();
                if (turn != opening || !IsOpen)
                {
                    return;
                }
            }

            WindowInterop.SetCloaked(Handle, false);
            ComeToThisDesktop();
            FollowForeground();
            view.AfterOpening();
        }
        catch (Exception ex)
        {
            AppLog.Error("Opening the panel failed.", ex);
        }
    }

    private void ComeToThisDesktop()
    {
        if (WindowInterop.IsCloaked(Handle))
        {
            // Windows cloaks a window of another virtual desktop. Shown anew, it comes to this one.
            AppWindow.Hide();
            AppWindow.Show(HasKeyboard);
            BecomeActiveUnlessAppKeepsIt();
        }
    }

    public void CloseByUser() => PutAway(app.PasteTarget?.TargetWindow ?? 0);

    /// <summary>Leaves the screen for a paste. A pinned panel stays, and gives the keys back.</summary>
    public void StepAside()
    {
        hadKeys = HasKeys;
        if (StaysOpen)
        {
            StopTakingKeys();
        }
        else
        {
            PutAway(next: 0, finish: false);
        }
    }

    public void FinishStepAside() => FinishPuttingAway();

    /// <summary>Comes back when the paste did not happen, with the keys if it had them: Enter tries again.</summary>
    public void StepBack()
    {
        if (closing || (IsOpen && !hadKeys) || app.PasteTarget is not { } context)
        {
            return;
        }

        if (!IsOpen)
        {
            opening++;
            IsOpen = true;
            finishing = false;
            app.NotePanelOpen(true);
        }

        TakeKeysFrom(context);
        BecomeActiveUnlessAppKeepsIt();
        WindowInterop.SetCloaked(Handle, false);
        view.ShowTyped();
    }

    public void Notify(string text) => view.Notify(text);

    public void ApplySettings()
    {
        view.ApplySettings();
        viewer?.ApplySettings();
        bool wasPinned = tracker is { IsRunning: true };
        FollowForeground();
        if (wasPinned && !StaysOpen && !HasKeys && !view.HasOpenPopup)
        {
            // Nothing would close it: Esc and clicks go to the app the user is in.
            PutAway(next: 0);
        }
    }

    public async Task CloseForExitAsync()
    {
        await view.List.CommitDeletesAsync();
        if (!closing)
        {
            TearDown();
            Close();
        }
    }

    /// <summary>Makes the panel the active window, for a text box, a menu or a question that needs the keyboard.</summary>
    internal void TakeKeyboard()
    {
        if (IsOpen && keepsAppActive)
        {
            StopTakingKeys();
            keepsAppActive = false;
            if (app.PasteTarget is { SearchBounds: not null } start)
            {
                // Windows then returns to the app behind Start, as this window cannot be activated yet: the next paste goes there.
                app.PasteTarget = ShellSurfaces.Close(start, ShellCloseWait);
            }

            WindowInterop.SetNoActivate(Handle, false);
            BecomeActiveUnlessAppKeepsIt();
            view.ShowTyped();
        }
    }

    internal void NoteSearch(bool empty)
    {
        if (input is not null)
        {
            input.SearchIsEmpty = empty;
        }
    }

    /// <summary>The tab the user chose. It is saved once, when the panel goes away.</summary>
    internal void RememberTab(ClipFilter tab) => chosenTab = tab;

    /// <summary>Something else comes to the front now: a program, a folder or Settings.</summary>
    internal void PutAwayAfterLaunch()
    {
        if (StaysOpen)
        {
            StopTakingKeys();
            view.ClosePopups();
        }
        else
        {
            PutAway(next: 0);
        }
    }

    internal void OpenViewer(PanelItem item, bool edit)
    {
        TakeKeyboard();
        viewer ??= new ViewerWindow(app, this);
        _ = viewer.ShowAsync(item, edit);
    }

    /// <summary>The viewer closed, and the panel goes on where it was.</summary>
    /// <param name="saved">The item an edit was saved in.</param>
    internal void ReturnFromViewer(long? saved)
    {
        if (!IsOpen || app.PasteTarget is not { } context)
        {
            return;
        }

        if (CanLeaveAppActive(context))
        {
            ForegroundHelper.Activate(context.TargetWindow);
        }

        TakeKeysFrom(context);
        BecomeActiveUnlessAppKeepsIt();
        view.FocusSearch();
        if (saved is { } id)
        {
            _ = view.List.SelectSavedAsync(id);
        }
    }

    /// <summary>One of the panel's windows is no longer the active one: the panel goes if the user turned to another app.</summary>
    internal void CheckWhetherLeft() => _ = PutAwayIfLeftAsync();

    // Placing

    /// <summary>Whether Start or Search can stay open. A pinned panel stays where it is, so Start must not cover it.</summary>
    private bool CanOpenBeside(ForegroundContext context) => CanLeaveAppActive(context) && (IsOpen
        ? context.SearchBounds is { } start && !start.Intersects(new ScreenRect(
            AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Position.X + AppWindow.Size.Width, AppWindow.Position.Y + AppWindow.Size.Height))
        : BesideStart(context) is not null);

    private ScreenRect? BesideStart(ForegroundContext context)
    {
        if (context.SearchBounds is not { } start)
        {
            return null;
        }

        var settings = app.Settings.Current;
        var (workArea, scale) = MonitorLookup.FromWindow(context.TargetWindow);
        var (width, height) = FlyoutSizing.ToPixels(settings.FlyoutWidth, settings.FlyoutHeight, scale);
        return FlyoutPositioner.Beside(start, workArea, width, height, FlyoutSizing.MinimumTrackSize(scale).Width, (int)Math.Round(GapFromStart * scale));
    }

    private RectInt32 BoundsFor(ForegroundContext context)
    {
        if (BesideStart(context) is { } beside)
        {
            return new RectInt32(beside.Left, beside.Top, beside.Width, beside.Height);
        }

        var settings = app.Settings.Current;
        var (workArea, scale) = MonitorLookup.FromPoint(FlyoutPositioner.ChooseScreen(settings.Placement, settings.CenterOnMainScreen, context));
        var (width, height) = FlyoutSizing.ToPixels(settings.FlyoutWidth, settings.FlyoutHeight, scale);
        var bounds = FlyoutPositioner.Place(settings.Placement, context, workArea, width, height, (int)Math.Round(GapFromCaret * scale));
        return new RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
    }

    private void OnUserResized()
    {
        var (width, height) = FlyoutSizing.ToDips(AppWindow.Size.Width, AppWindow.Size.Height, WindowInterop.GetScale(Handle));
        if (width != app.Settings.Current.FlyoutWidth || height != app.Settings.Current.FlyoutHeight)
        {
            DispatcherQueue.TryEnqueueGuarded(() => app.Settings.Update(s => s with { FlyoutWidth = width, FlyoutHeight = height }));
        }
    }

    /// <summary>Waits until the new size is drawn, so that the panel never shows the old picture stretched. Bounded, as a busy PC may draw late.</summary>
    private async Task DrawnAsync()
    {
        const int Frames = 2;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int seen = 0;
        CompositionTarget.Rendering += OnRendering;
        try
        {
            await Task.WhenAny(done.Task, Task.Delay(view.IsLoaded ? 100 : 500));
        }
        finally
        {
            CompositionTarget.Rendering -= OnRendering;
        }

        void OnRendering(object? sender, object e)
        {
            if (view.IsLoaded && ++seen >= Frames)
            {
                done.TrySetResult();
            }
        }
    }

    private void KeepOnTop()
    {
        if (!WindowInterop.MakeTopmost(Handle) || !WindowInterop.IsTopmost(Handle))
        {
            // Windows ignores the request while Start is open; the presenter's own switch gets through.
            var presenter = (OverlappedPresenter)AppWindow.Presenter;
            presenter.IsAlwaysOnTop = false;
            presenter.IsAlwaysOnTop = true;
        }
    }

    /// <summary>A pinned panel stays above the window the user goes to, and pastes there.</summary>
    private void FollowForeground()
    {
        if (IsOpen && StaysOpen)
        {
            tracker ??= new ForegroundTracker(window =>
            {
                app.PasteTarget = ForegroundContext.ForWindow(window);
                KeepOnTop();
                view.List.Refresh();
            });
            if (!tracker.IsRunning && !tracker.Start())
            {
                AppLog.Warn("Windows does not tell which window is in front: the pinned panel pastes into the one it was opened from.");
            }
        }
        else
        {
            tracker?.Stop();
        }
    }

    // Leaving

    private void PutAway(nint next, bool finish = true)
    {
        if (!IsOpen)
        {
            return;
        }

        opening++;
        IsOpen = false;
        finishing = true;
        putAwayAt = Stopwatch.GetTimestamp();
        StopTakingKeys();
        keepsAppActive = false;
        viewer?.PutAway();
        view.ClosePopups();
        FollowForeground();
        WindowInterop.SetCloaked(Handle, true);
        if (next != 0)
        {
            ForegroundHelper.Activate(next);
        }

        if (finish)
        {
            DispatcherQueue.TryEnqueueGuarded(FinishPuttingAway);
        }
    }

    /// <summary>What can wait until the user is back in their app: the panel gets ready for its next opening.</summary>
    private void FinishPuttingAway()
    {
        if (!finishing || IsOpen || closing)
        {
            return;
        }

        finishing = false;

        // Hidden, a window gives up the foreground it may still have. Shown again under its cloak, it goes on drawing.
        AppWindow.Hide();
        AppWindow.Show(false);
        KeepOnTop();
        if (chosenTab is { } tab && !app.Settings.Current.AlwaysOpenInAll && app.Settings.Current.LastTab != tab.ToString())
        {
            app.Settings.Update(s => s with { LastTab = tab.ToString() });
        }

        chosenTab = null;
        _ = view.ResetAsync();
        app.NotePanelOpen(false);
        app.FreeMemorySoon();
    }

    private void OnActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            // It goes up in another window.
            view.NoteHeld(HotkeyModifiers.None);
            CheckWhetherLeft();
        }
        else if (keepsAppActive && ForegroundHelper.IsForeground(Handle))
        {
            TakeKeyboard();
        }
        else
        {
            view.FocusSearch();
        }
    }

    private async Task PutAwayIfLeftAsync()
    {
        if (watchingLeave || !HasKeyboard)
        {
            return;
        }

        watchingLeave = true;
        try
        {
            var waited = Stopwatch.StartNew();
            do
            {
                await Task.Delay(LeaveSettles);
            }
            while (!IsInFront() && !ForegroundHelper.IsAnotherWindowInForeground(Handle) && waited.ElapsedMilliseconds < 500);
        }
        finally
        {
            watchingLeave = false;
        }

        if (HasKeyboard && !StaysOpen && !view.HasOpenPopup && !IsInFront())
        {
            PutAway(next: 0);
        }

        bool IsInFront() => ForegroundHelper.IsForeground(Handle) || (viewer is { IsOpen: true } open && ForegroundHelper.IsForeground(open.Handle));
    }

    /// <summary>
    /// Windows ends the session, or another program ends this one. The window goes at once: Task Manager calls a program whose
    /// window stays for about a second hung.
    /// </summary>
    private void OnClosedFromOutside()
    {
        if (!closing)
        {
            AppLog.Info("The panel's window was closed from outside: the app ends.");
            TearDown();
            DispatcherQueue.TryEnqueueGuarded(() => _ = app.ExitAsync());
        }
    }

    private void TearDown()
    {
        closing = true;
        IsOpen = false;
        opening++;
        StopTakingKeys();
        keepsAppActive = false;
        tracker?.Dispose();
        viewer?.CloseForExit();
        view.Release();
        if (input is { } keys)
        {
            // It waits for the keys still held down.
            input = null;
            _ = Task.Run(keys.Dispose);
        }
    }

    // Keys

    private bool CanLeaveAppActive(ForegroundContext context) =>
        app.Settings.Current.LeaveFocusInApp && context.TargetWindow != 0 && context.TargetProcessId != (uint)Environment.ProcessId
        && !ProcessIntegrity.IsAboveCurrent(context.TargetWindow);

    private void TakeKeysFrom(ForegroundContext context)
    {
        keepsAppActive = CanLeaveAppActive(context);
        WindowInterop.SetNoActivate(Handle, keepsAppActive);
        if (keepsAppActive)
        {
            _ = HookKeysAsync(context.TargetWindow);
        }
    }

    private void BecomeActiveUnlessAppKeepsIt()
    {
        if (keepsAppActive)
        {
            KeepOnTop();
        }
        else
        {
            Activate();
            ForegroundHelper.Activate(Handle);
        }
    }

    private async Task HookKeysAsync(nint target)
    {
        int generation = ++keysGeneration;
        bool hooked = false;
        try
        {
            var keys = FocuslessPanelInput.Shared(ref input, OnHookKey, OnHookLeave, OnHookHeld);
            if (generation != keysGeneration || !keepsAppActive)
            {
                return;
            }

            keys.SearchIsEmpty = view.SearchIsEmpty;
            keys.Openers = HotkeyList.Parse(app.Settings.Current.OpenHotkeys);
            hooked = await keys.EngageAsync(Handle, target);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Taking the panel's keys from the app in front failed: {ex.Message}");
        }

        if (generation == keysGeneration && keepsAppActive)
        {
            if (hooked)
            {
                view.ShowTyped();
            }
            else
            {
                TakeKeyboard();
            }
        }
    }

    private void StopTakingKeys()
    {
        if (keepsAppActive && input is { } keys)
        {
            keysGeneration++;
            keys.StopTaking();
            _ = keys.DisengageAsync();
            view.ShowTyped();
            view.NoteHeld(HotkeyModifiers.None);
        }
    }

    /// <summary>Runs on the hook's thread.</summary>
    private void OnHookKey(PanelKey key)
    {
        int generation = Volatile.Read(ref keysGeneration);
        if (!DispatcherQueue.TryEnqueueGuarded(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () => HandleHookKey(key, generation)))
        {
            input?.Acknowledge(key.Sequence);
        }
    }

    private void HandleHookKey(PanelKey key, int generation)
    {
        var keys = input;
        try
        {
            if (generation == keysGeneration && TakesKeys && !view.OnKey(key.VirtualKey, key.Modifiers, key.IsRepeat, key.Text))
            {
                view.TypeKey(key.VirtualKey, key.Modifiers, key.Text);
            }
        }
        finally
        {
            keys?.Acknowledge(key.Sequence);
        }
    }

    /// <summary>Runs on the hook's thread.</summary>
    private void OnHookHeld(HotkeyModifiers held)
    {
        int generation = Volatile.Read(ref keysGeneration);
        DispatcherQueue.TryEnqueueGuarded(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
        {
            if (generation == keysGeneration && TakesKeys)
            {
                view.NoteHeld(held);
            }
        });
    }

    /// <summary>Runs on the hook's thread, when the user goes to another window or clicks outside the panel.</summary>
    private void OnHookLeave(FocuslessLeave leave, nint window)
    {
        int generation = Volatile.Read(ref keysGeneration);
        DispatcherQueue.TryEnqueueGuarded(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
        {
            if (generation == keysGeneration && keepsAppActive && IsOpen)
            {
                PutAwayAfterLaunch();
            }
        });
    }

    private void View_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (keepsAppActive)
        {
            return;
        }

        var held = HeldModifiers();
        view.NoteHeld(held);
        if (view.OnKey((uint)e.Key, held, e.KeyStatus.WasKeyDown))
        {
            e.Handled = true;
        }
    }

    private void View_PreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!keepsAppActive)
        {
            view.NoteHeld(HeldModifiers());
        }
    }

    /// <summary>Typing goes to the search box wherever the focus is.</summary>
    private void View_CharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (HasKeyboard && !view.HasOpenPopup && e.OriginalSource is not Microsoft.UI.Xaml.Controls.TextBox && !char.IsControl(e.Character))
        {
            view.TypeKey(0, HotkeyModifiers.None, e.Character.ToString());
            view.FocusSearch();
        }
    }

    private static HotkeyModifiers HeldModifiers()
    {
        return (Down(VirtualKey.Control) ? HotkeyModifiers.Control : 0) | (Down(VirtualKey.Shift) ? HotkeyModifiers.Shift : 0)
            | (Down(VirtualKey.Menu) ? HotkeyModifiers.Alt : 0) | (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows) ? HotkeyModifiers.Win : 0);

        static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
    }
}
