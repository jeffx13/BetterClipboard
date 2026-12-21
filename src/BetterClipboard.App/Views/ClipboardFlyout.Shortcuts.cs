using System.Diagnostics;
using BetterClipboard.App.ViewModels;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Windows.Input;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace BetterClipboard.App.Views;

public sealed partial class ClipboardFlyout
{
    private static readonly TimeSpan QuickNumberDelay = TimeSpan.FromMilliseconds(250);

    private PanelShortcutMap? shortcuts;

    private IReadOnlyDictionary<string, IReadOnlyList<string>>? shortcutsFor;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? quickNumberTimer;

    private long ctrlHeldSince;

    private List<ClipItemViewModel> numberedCards = [];

    private PanelShortcutMap Shortcuts
    {
        get
        {
            var current = controller.Settings.Current.PanelShortcuts;
            if (shortcuts is null || !ReferenceEquals(shortcutsFor, current))
            {
                shortcuts = PanelShortcuts.Build(current);
                shortcutsFor = current;
            }

            return shortcuts;
        }
    }

    private HotkeyModifiers HeldModifiers() =>
        (IsKeyDown(VirtualKey.Control) ? HotkeyModifiers.Control : HotkeyModifiers.None)
        | (IsKeyDown(VirtualKey.Shift) ? HotkeyModifiers.Shift : HotkeyModifiers.None)
        | (IsKeyDown(VirtualKey.Menu) ? HotkeyModifiers.Alt : HotkeyModifiers.None)
        | (IsKeyDown(VirtualKey.LeftWindows) || IsKeyDown(VirtualKey.RightWindows) ? HotkeyModifiers.Win : HotkeyModifiers.None);

    private PanelKeyContext KeyContext()
    {
        searchTextBox ??= FindDescendant<TextBox>(SearchBox);
        bool selected = focusless ? searchAllSelected : searchTextBox is { SelectionLength: > 0 };
        return new PanelKeyContext(string.IsNullOrEmpty(ViewModel.SearchText), focusless && searchAllSelected, selected, focusless);
    }

    private bool RunShortcut(string? action, bool repeat, bool shift, uint key)
    {
        bool marked = selection.IsMultiple;
        Action? run = action switch
        {
            PanelShortcuts.MoveDown => () => MoveVertical(1, repeat),
            PanelShortcuts.MoveUp => () => MoveVertical(-1, repeat),
            PanelShortcuts.ExtendDown => () => ExtendSelection(1),
            PanelShortcuts.ExtendUp => () => ExtendSelection(-1),
            PanelShortcuts.PageDown => () => MoveVertical(PanelNavigation.PageStep, repeat),
            PanelShortcuts.PageUp => () => MoveVertical(-PanelNavigation.PageStep, repeat),
            PanelShortcuts.NextTab or PanelShortcuts.PreviousTab => () => CycleTab(forward: action == PanelShortcuts.NextTab, repeat),
            PanelShortcuts.FirstCard or PanelShortcuts.LastCard => () => SelectEdgeCard(last: action == PanelShortcuts.LastCard),
            PanelShortcuts.CopyOnly => marked ? () => _ = PasteMarkedAsync(tidy: false, paste: false) : () => OnSelected(card => _ = PasteItemAsync(card, plainText: false, paste: false)),
            PanelShortcuts.PasteIntoSearch => () => _ = PasteIntoSearchAsync(),
            PanelShortcuts.Close => EscapePressed,
            PanelShortcuts.Delete => marked ? DeleteMarked : () => OnSelected(card => DeleteItem(card)),
            PanelShortcuts.Pin => marked ? PinMarked : () => OnSelected(card => _ = TogglePinAsync(card)),
            PanelShortcuts.Tidy => marked ? () => _ = PasteMarkedAsync(tidy: true) : () => OnSelected(card => _ = TidyCardAsync(card)),
            PanelShortcuts.CopyTidy => marked ? () => _ = PasteMarkedAsync(tidy: true, paste: false) : () => OnSelected(card => _ = CopyTidyCardAsync(card)),
            PanelShortcuts.Groups => () => SetGroupsPane(!groupsPaneOpen),
            // The viewers, the editor and the title dialog take the keyboard themselves when they open.
            PanelShortcuts.View => () => OnSelected(ViewCard),
            PanelShortcuts.Float => () => OnSelected(FloatCard),
            PanelShortcuts.Edit => () => OnSelected(EditCard),
            PanelShortcuts.Title => TitleSelectedCard,
            PanelShortcuts.DeleteListed => () => _ = DeleteListedAsync(),

            // The search box's toggles, with Visual Studio's keys. They never take focus, so this is their keyboard
            // route. Not VS Code's Alt+R for the pattern: GPU overlays (NVIDIA, AMD) own Alt+R globally (see the XAML).
            // Alt+F walks FUZZ's three states like a click (CLAUDE.md §2.78); "Aa" is grayed out under FUZZ, and its key
            // does nothing then, as a click would not (still handled: nothing else should act on it).
            PanelShortcuts.MatchCase when ViewModel.MatchCaseEnabled => () => ViewModel.MatchCase = !ViewModel.MatchCase,
            PanelShortcuts.Pinyin when ViewModel.PinyinEnabled => () => ViewModel.Pinyin = !ViewModel.Pinyin,
            PanelShortcuts.MatchCase or PanelShortcuts.Pinyin => static () => { },
            PanelShortcuts.WholeWord => () => ViewModel.WholeWord = !ViewModel.WholeWord,
            PanelShortcuts.Regex => () => ViewModel.UseRegex = !ViewModel.UseRegex,
            PanelShortcuts.Fuzzy => ViewModel.CycleFuzzy,
            PanelShortcuts.QuickPaste => () =>
            {
                int index = (int)(key - (uint)VirtualKey.Number1);
                if (index is >= 0 and < 9 && index < ViewModel.Items.Count)
                {
                    _ = PasteItemAsync(ViewModel.Items[index], plainText: shift);
                }
            },
            _ => null,
        };
        run?.Invoke();
        return run is not null;
    }

    private void OnSelected(Action<ClipItemViewModel> act)
    {
        if (Selected is { } card)
        {
            act(card);
        }
    }

    private void EscapePressed()
    {
        if (drag is { IsMoving: true } moving)
        {
            // Mid-drag, Esc cancels the move like it does for a title-bar drag — and only that; the
            // flyout stays open and the search is kept.
            AppWindow.Move(new global::Windows.Graphics.PointInt32(moving.WindowStart.X, moving.WindowStart.Y));
            EndDrag();
        }
        else if (UpdateTip.IsOpen)
        {
            // The update tip takes the first Esc, as a viewer does: "Later", like its X; the search and the panel stay
            // (ClipboardFlyout.UpdateReminder.cs).
            LaterUpdateTip("Esc");
        }
        else if (KeepOpenTip.IsOpen)
        {
            // The pin's tip takes the first Esc, as a viewer does: closed for good, like with its X; the search and the
            // panel stay (ClipboardFlyout.KeepOpenTip.cs).
            DismissKeepOpenTip("Esc");
        }
        else if (selection.IsMultiple)
        {
            ClearMarks();
        }
        else if (!string.IsNullOrEmpty(ViewModel.SearchText))
        {
            // At once, not 0.4 s later: ending the search is no typing (ClipboardFlyout.SearchDelay.cs).
            ViewModel.ClearSearch();
        }
        else
        {
            // The user closes the panel: also a pinned one (it opens pinned again at the next summon).
            CloseByUser(restoreFocus: true);
        }
    }

    private void SelectEdgeCard(bool last)
    {
        if (ViewModel.Items.Count == 0)
        {
            return;
        }

        LeaveGroupsNavigation();
        SuspendPointerSelection();
        ClearMarks();
        SelectIndex(last ? ViewModel.Items.Count - 1 : 0);
    }

    private async Task PasteIntoSearchAsync()
    {
        string? text = null;
        try
        {
            var content = global::Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (content.Contains(global::Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                text = await content.GetTextAsync();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Reading the clipboard's text for the search failed: {ex.Message}");
            return;
        }

        if (!presented || string.IsNullOrEmpty(text))
        {
            return;
        }

        string line = text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
        if (focusless)
        {
            TypeIntoSearch(FocuslessKeyRules.Printable(line));
            return;
        }

        searchTextBox ??= FindDescendant<TextBox>(SearchBox);
        if (searchTextBox is { } box)
        {
            int caret = box.SelectionStart + line.Length;
            box.SelectedText = line;
            box.Select(caret, 0);
        }
        else
        {
            ViewModel.SearchText += line;
        }
    }

    private void CopySearchText()
    {
        try
        {
            var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(ViewModel.SearchText);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Copying the search text failed: {ex.Message}");
        }
    }

    private void StartQuickNumberWatch()
    {
        if (quickNumberTimer is not null)
        {
            return;
        }

        quickNumberTimer = DispatcherQueue.CreateTimer();
        quickNumberTimer.Interval = TimeSpan.FromMilliseconds(50);
        quickNumberTimer.IsRepeating = true;
        quickNumberTimer.Tick += QuickNumberTimer_Tick;
        quickNumberTimer.Start();
    }

    private void StopQuickNumberWatch()
    {
        if (quickNumberTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= QuickNumberTimer_Tick;
            quickNumberTimer = null;
        }

        ctrlHeldSince = 0;
        ShowQuickNumbers(false);
    }

    private void QuickNumberTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) => UiCallbacks.Run(() =>
    {
        if (!presented)
        {
            StopQuickNumberWatch();
        }
        else if (!IsKeyDown(VirtualKey.Control))
        {
            ctrlHeldSince = 0;
            ShowQuickNumbers(false);
        }
        else if (ctrlHeldSince == 0)
        {
            ctrlHeldSince = Stopwatch.GetTimestamp();
        }
        else if (Stopwatch.GetElapsedTime(ctrlHeldSince) >= QuickNumberDelay)
        {
            ShowQuickNumbers(true);
        }
    });

    private void ShowQuickNumbers(bool on)
    {
        if (!on && numberedCards.Count == 0)
        {
            return;
        }

        var wanted = on ? ViewModel.Items.Take(9).ToList() : [];
        foreach (var gone in numberedCards.Except(wanted))
        {
            gone.QuickNumber = 0;
        }

        for (int i = 0; i < wanted.Count; i++)
        {
            wanted[i].QuickNumber = i + 1;
        }

        numberedCards = wanted;
    }
}
