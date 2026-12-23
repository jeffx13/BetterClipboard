using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace BetterClipboard.App.Panel;

/// <summary>The panel's keys, handled in one place whether the panel has the keyboard or takes single keys from the app that keeps it.</summary>
public sealed partial class PanelView
{
    private const uint Backspace = 0x08;
    private const uint Escape = 0x1B;

    /// <summary>The last keys moved through the list: the left and right arrow change the tab then, also with a search typed.</summary>
    private bool steering;

    /// <summary>Ctrl, Shift, Alt or Win went down or up. While Ctrl is held, the items show the numbers that paste them.</summary>
    internal void NoteHeld(HotkeyModifiers now)
    {
        if (now == held)
        {
            return;
        }

        held = now;
        bool any = PanelShortcuts.ItemKeys(Current.PanelShortcuts, now).Any(key => key is not null);
        keysTimer.Stop();
        if (any && !showsKeys)
        {
            keysTimer.Start();
        }
        else
        {
            ShowItemKeys(any);
        }
    }

    private void ShowItemKeys(bool show)
    {
        if (show || showsKeys)
        {
            showsKeys = show && openPopups == 0;
            List.ShowKeys(showsKeys ? PanelShortcuts.ItemKeys(Current.PanelShortcuts, held) : []);
        }
    }

    /// <param name="typed">What the key types in the app that keeps the keyboard.</param>
    /// <returns>Whether the key is used up. Otherwise it is for the text in the search box.</returns>
    internal bool OnKey(uint key, HotkeyModifiers held, bool repeat, string? typed = null)
    {
        if (openPopups > 0)
        {
            if (window.TakesKeys && key == Escape)
            {
                ClosePopups();
            }

            return window.TakesKeys;
        }

        // Keyboards have "/" on different keys, so for such a character the key does not count.
        if (typed is [var character] && !char.IsLetterOrDigit(character) && character != ' ')
        {
            (held, key) = HotkeyGesture.TryParseChord(typed, out var named) ? named : default;
        }

        bool focusless = window.TakesKeys;
        if (!HotkeyGesture.IsModifierKey(key))
        {
            // Whoever presses the key at once needs no numbers.
            keysTimer.Stop();
        }

        // With the keyboard in the search box, a key that brings it there is one more letter.
        if (shortcuts.Find(held, key) is not { } action
            || (action == PanelShortcuts.FocusSearch && !focusless && held == HotkeyModifiers.None && HotkeyGesture.KindOf(key) == HotkeyKeyKind.Typing))
        {
            return false;
        }

        var search = new PanelKeyContext(
            SearchIsEmpty,
            SearchAllSelected: focusless && wholeSearchSelected,
            SearchHasSelection: focusless ? wholeSearchSelected : SearchBox.SelectionLength > 0,
            CaretAtEnd: focusless || SearchBox.SelectionStart >= SearchBox.Text.Length,
            focusless,
            steering);
        switch (PanelKeyRules.Decide(action, held, key, search))
        {
            case PanelKeyOutcome.LeaveToText:
                return false;
            case PanelKeyOutcome.ClearSearch:
                SetSearch(string.Empty);
                return true;
            case PanelKeyOutcome.CopySearchText:
                CopySearchText();
                return true;
        }

        return Run(action, key, held, repeat);
    }

    /// <summary>A key for the search box while another app keeps the keyboard.</summary>
    internal void TypeKey(uint key, HotkeyModifiers held, string? text)
    {
        if (FocuslessKeyRules.IsSelectAll(key, held))
        {
            wholeSearchSelected = !SearchIsEmpty;
            ShowTyped();
            return;
        }

        string next = SearchBox.Text;
        if (key == Backspace)
        {
            next = wholeSearchSelected ? string.Empty
                : (held & HotkeyModifiers.Control) != 0 ? SearchTyping.EraseLastWord(next)
                : SearchTyping.EraseLast(next);
        }
        else if (!string.IsNullOrEmpty(text))
        {
            next = wholeSearchSelected ? SearchTyping.ReplaceAll(text) ?? next : SearchTyping.Append(next, text);
        }

        if (next != SearchBox.Text)
        {
            SetSearch(next);
        }
    }

    /// <summary>The keys of an action as the user set them, for a menu or a tip; empty when it has none.</summary>
    internal string Keys(string action) =>
        PanelShortcuts.Find(action) is { } known ? PanelShortcuts.ChordsOf(Current.PanelShortcuts, known).FirstOrDefault() ?? string.Empty : string.Empty;

    /// <summary>Keys that paste in another way, for a menu; empty when the user gave them another meaning.</summary>
    private string IfPastes(string chord) =>
        HotkeyGesture.TryParseChord(chord, out var keys) && shortcuts.Find(keys.Modifiers, keys.VirtualKey) == PanelShortcuts.Paste ? keys.ToString() : string.Empty;

    internal string WithKeys(string name, string action) => Keys(action) is { Length: > 0 } keys ? UiText.Format($"{name} ({keys})") : name;

    internal void ClosePopups()
    {
        foreach (var popup in XamlRoot is { } root ? VisualTreeHelper.GetOpenPopupsForXamlRoot(root) : [])
        {
            popup.IsOpen = false;
        }
    }

    private bool Run(string action, uint key, HotkeyModifiers held, bool repeat)
    {
        steering |= action is PanelShortcuts.MoveDown or PanelShortcuts.MoveUp or PanelShortcuts.PageDown or PanelShortcuts.PageUp
            or PanelShortcuts.First or PanelShortcuts.Last or PanelShortcuts.NextTab or PanelShortcuts.PreviousTab;
        switch (action)
        {
            case PanelShortcuts.Paste or PanelShortcuts.QuickPaste:
                if (!repeat)
                {
                    var (index, onTop) = PanelShortcuts.Pressed(Current.PanelShortcuts, action, held, key);
                    _ = PasteOnceAsync(action == PanelShortcuts.Paste ? null : index, onTop);
                }

                break;
            case PanelShortcuts.Close:
                StepBack();
                break;
            case PanelShortcuts.MoveDown:
                AfterSearch(() => List.Move(1));
                break;
            case PanelShortcuts.MoveUp:
                AfterSearch(() => List.Move(-1));
                break;
            case PanelShortcuts.PageDown:
                AfterSearch(() => List.Move(PanelNavigation.PageStep));
                break;
            case PanelShortcuts.PageUp:
                AfterSearch(() => List.Move(-PanelNavigation.PageStep));
                break;
            case PanelShortcuts.First:
                AfterSearch(() => List.Move(-List.Items.Count));
                break;
            case PanelShortcuts.Last:
                AfterSearch(() => _ = List.SelectLastAsync());
                break;
            case PanelShortcuts.ExtendDown:
                AfterSearch(() => List.Extend(1));
                break;
            case PanelShortcuts.ExtendUp:
                AfterSearch(() => List.Extend(-1));
                break;
            case PanelShortcuts.NextTab or PanelShortcuts.PreviousTab:
                CycleTab(forward: action == PanelShortcuts.NextTab, repeat);
                break;
            case PanelShortcuts.FocusSearch:
                window.TakeKeyboard();
                FocusSearch();
                break;
            case PanelShortcuts.PasteIntoSearch:
                if (!window.TakesKeys)
                {
                    return false;
                }

                _ = PasteIntoSearchAsync();
                break;
            case PanelShortcuts.Undo:
                if (!List.CanUndo)
                {
                    return false;
                }

                UndoDeletes();
                break;
            case PanelShortcuts.MatchCase:
                ToggleSearch(s => s with { SearchMatchCase = !s.SearchMatchCase });
                break;
            case PanelShortcuts.WholeWord:
                ToggleSearch(s => s with { SearchWholeWord = !s.SearchWholeWord });
                break;
            case PanelShortcuts.Regex:
                ToggleSearch(s => s with { SearchUseRegex = !s.SearchUseRegex, SearchFuzzy = false });
                break;
            case PanelShortcuts.Fuzzy:
                ToggleSearch(s => s with { SearchFuzzy = !s.SearchFuzzy, SearchUseRegex = false });
                break;
            case PanelShortcuts.Pinyin:
                ToggleSearch(s => s with { SearchPinyin = !s.SearchPinyin });
                break;
            case PanelShortcuts.More:
                window.TakeKeyboard();
                ShowMoreMenu();
                break;
            case PanelShortcuts.ClearHistory:
                _ = ClearHistoryAsync();
                break;
            case PanelShortcuts.PauseRecording:
                app.TogglePause();
                break;
            case PanelShortcuts.OpenSettings:
                OpenSettings();
                break;
            case PanelShortcuts.KeepOpen:
                ToggleKeepOpen();
                break;
            case PanelShortcuts.DeleteListed:
                _ = DeleteListedAsync();
                break;
            default:
                AfterSearch(() => RunOnChosen(action));
                break;
        }

        return true;
    }

    private void RunOnChosen(string action)
    {
        if (List.Selected is not { } item)
        {
            return;
        }

        switch (action)
        {
            case PanelShortcuts.CopyOnly:
                _ = CopyChosenAsync();
                break;
            case PanelShortcuts.Delete:
                DeleteChosen();
                break;
            case PanelShortcuts.Pin:
                PinChosen();
                break;
            case PanelShortcuts.Tidy:
                TidyChosen(paste: true);
                break;
            case PanelShortcuts.CopyTidy:
                TidyChosen(paste: false);
                break;
            case PanelShortcuts.View:
                ViewSelected();
                break;
            case PanelShortcuts.Edit:
                window.OpenViewer(item, edit: true);
                break;
            case PanelShortcuts.Float:
                _ = FloatAsync(item);
                break;
            case PanelShortcuts.Title:
                AskForTitle(item);
                break;
            case PanelShortcuts.Grouping:
                window.TakeKeyboard();
                ShowGroupsMenu(item);
                break;
            case PanelShortcuts.Menu:
                window.TakeKeyboard();
                ShowItemMenu(item, ContainerOf(item), new(24, 24));
                break;
        }
    }

    /// <summary>Waits until the rows are those the search box asks for. The box tells of typed text only a moment later.</summary>
    private Task SettleAsync()
    {
        if (List.Query != CurrentQuery())
        {
            _ = List.ShowAsync(CurrentQuery());
        }

        return List.SettleAsync();
    }

    /// <summary>A key pressed right after typing acts on what the typed text finds, not on the rows still shown.</summary>
    private void AfterSearch(Action act)
    {
        var settling = SettleAsync();
        if (settling.IsCompleted)
        {
            act();
        }
        else
        {
            _ = RunLaterAsync();
        }

        async Task RunLaterAsync()
        {
            await settling;
            if (window.IsOpen)
            {
                act();
            }
        }
    }

    /// <summary>Esc: one step back at a time, and at last the panel closes.</summary>
    private void StepBack()
    {
        if (drag is { IsMoving: true } moving)
        {
            window.AppWindow.Move(new(moving.WindowStart.X, moving.WindowStart.Y));
            drag = null;
            Root.ReleasePointerCaptures();
        }
        else if (List.HasSeveralSelected)
        {
            List.Select(List.Selected);
        }
        else if (!SearchIsEmpty)
        {
            SetSearch(string.Empty);
        }
        else
        {
            window.CloseByUser();
        }
    }

    private void CopySearchText()
    {
        var package = new DataPackage();
        package.SetText(SearchBox.Text);
        Clipboard.SetContent(package);
    }

    private async Task PasteIntoSearchAsync()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text))
            {
                string text = await content.GetTextAsync();
                TypeKey(0, HotkeyModifiers.None, FocuslessKeyRules.Printable(text.ReplaceLineEndings(" ").Replace('\t', ' ')));
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Reading the clipboard for the search failed: {ex.Message}");
        }
    }

    private FrameworkElement ContainerOf(PanelItem item) => ItemsList.ContainerFromItem(item) as FrameworkElement ?? ItemsList;
}
