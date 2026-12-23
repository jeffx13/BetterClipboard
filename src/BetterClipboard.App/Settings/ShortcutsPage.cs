using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Settings;
using BetterClipboard.Windows.Input;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Windows.UI.Core;

namespace BetterClipboard.App.Settings;

public sealed partial class ShortcutsPage : SettingsPage
{
    private const int AlreadyRegistered = 1409;
    private const uint Escape = 0x1B;

    private readonly nint window;
    private readonly StackPanel opening;
    private readonly List<(PanelAction Action, DropDownButton Button)> actions = [];
    private readonly Button resetAll;

    internal ShortcutsPage(AppController app, nint window)
        : base(app)
    {
        this.window = window;
        opening = Group(UiText.Translate("Open BetterClipboard"));
        foreach (var (title, group) in PanelShortcuts.Groups)
        {
            Group(UiText.Translate(title), [.. group.Select(ActionRow)]);
        }

        resetAll = Button(UiText.Translate("Reset all"), () =>
        {
            App.Settings.Update(s => s with { PanelShortcuts = new Dictionary<string, IReadOnlyList<string>>() });
            return Task.CompletedTask;
        });
        Group(UiText.Translate("Panel keys"), new SettingsRow(UiText.Translate("Use the normal keys again"), null, resetAll));
    }

    public override void Refresh()
    {
        base.Refresh();
        Fill(opening, [.. Current.OpenHotkeys.Select(OpeningRow), .. Current.OpenHotkeys.Count < AppSettings.MaxOpenHotkeys ? [AddRow()] : Array.Empty<SettingsRow>()]);
        resetAll.IsEnabled = Current.PanelShortcuts.Count > 0;
        foreach (var (action, button) in actions)
        {
            string keys = KeysOf(action);
            button.Content = keys;
            AutomationProperties.SetName(button, $"{UiText.Translate(action.Label)}: {keys}");
        }
    }

    // What opens the panel

    private SettingsRow OpeningRow(string text)
    {
        var remove = Button(UiText.Translate("Remove"), () =>
        {
            App.Settings.Update(s => s.WithOpenHotkeys([.. s.OpenHotkeys.Where(other => other != text)]));
            return Task.CompletedTask;
        });
        remove.IsEnabled = Current.OpenHotkeys.Count > 1;
        AutomationProperties.SetName(remove, UiText.Format($"Remove {text}"));
        return new SettingsRow(text, NoteOf(text), remove);
    }

    private string? NoteOf(string text)
    {
        if (!HotkeyGesture.TryParseChord(text, out var gesture))
        {
            return UiText.Translate("There are no such keys.");
        }

        if (HotkeyGesture.Problem(gesture.Modifiers, gesture.VirtualKey) is { } problem)
        {
            return problem;
        }

        if (App.RefusedHotkeys.TryGetValue(gesture, out int error))
        {
            return error == AlreadyRegistered
                ? UiText.Translate("Another app uses it, so it does nothing here.")
                : UiText.Format($"Windows did not accept it (error {error}).");
        }

        return gesture.ToString() == AppSettings.DefaultHotkey
            ? UiText.Translate("In windows that run as administrator, Windows' own history opens instead. Another shortcut works there, too.")
            : null;
    }

    private SettingsRow AddRow() => new(UiText.Translate("Another shortcut"), null, Button(UiText.Translate("Add…"), async () =>
    {
        if (await RecordAsync(UiText.Translate("Open BetterClipboard with"), anywhere: true) is { } gesture)
        {
            App.Settings.Update(s => s.WithOpenHotkeys([.. s.OpenHotkeys, gesture.ToString()]));
        }
    }));

    // Keys in the panel

    private SettingsRow ActionRow(PanelAction action)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => FillMenu(menu, action);
        var button = new DropDownButton { Flyout = menu };
        actions.Add((action, button));
        return new SettingsRow(UiText.Translate(action.Label), null, button);
    }

    private string KeysOf(PanelAction action)
    {
        List<List<string>> runs = [[]];
        foreach (string chord in PanelShortcuts.ChordsOf(Current.PanelShortcuts, action))
        {
            if (chord.Length > 0)
            {
                runs[^1].Add(chord);
            }
            else
            {
                runs.Add([]);
            }
        }

        string keys = string.Join(", ", runs.Where(run => run.Count > 0).Select(run => run is [var first, _, _, .., var last] ? $"{first} … {last}" : string.Join(", ", run)));
        return keys.Length > 0 ? keys : UiText.Translate("None");
    }

    private void FillMenu(MenuFlyout menu, PanelAction action)
    {
        menu.Items.Clear();
        Add(UiText.Translate("Add keys…"), () => Run(() => AddKeysAsync(action)));
        foreach (string chord in PanelShortcuts.ChordsOf(Current.PanelShortcuts, action).Where(chord => chord.Length > 0))
        {
            Add(UiText.Format($"Remove {chord}"), () => Set(PanelShortcuts.WithoutKey(Current.PanelShortcuts, action, chord)));
        }

        if (Current.PanelShortcuts.ContainsKey(action.Id))
        {
            Add(UiText.Translate("Reset"), () => Set(PanelShortcuts.Without(Current.PanelShortcuts, action.Id)));
        }

        void Add(string name, Action act)
        {
            var item = new MenuFlyoutItem { Text = name };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
    }

    private async Task AddKeysAsync(PanelAction action)
    {
        string name = UiText.Translate(action.Label);
        if (await RecordAsync(name, anywhere: false) is not { } gesture)
        {
            return;
        }

        string chord = gesture.ToString();
        var current = Current.PanelShortcuts;
        if (PanelShortcuts.ClashWith(current, action.Id, chord) is { } owner)
        {
            string other = UiText.Translate(owner.Label);
            if (!await AskAsync(UiText.Format($"{chord} is used for “{other}”"), UiText.Format($"Use it for “{name}” instead?"), UiText.Translate("Use it here")))
            {
                return;
            }

            current = PanelShortcuts.WithoutKey(current, owner, chord);
        }

        Set(PanelShortcuts.WithKey(current, action, chord));
    }

    private void Set(IReadOnlyDictionary<string, IReadOnlyList<string>> keys) => App.Settings.Update(s => s with { PanelShortcuts = keys });

    /// <summary>Waits for the user to press the keys of a shortcut.</summary>
    /// <param name="anywhere">For a shortcut that works in every program: those Windows and other programs react to are caught before them.</param>
    private async Task<HotkeyGesture?> RecordAsync(string title, bool anywhere)
    {
        HotkeyGesture? recorded = null;
        var text = new TextBlock { Text = UiText.Translate("Press the keys now. Esc cancels."), MinWidth = 280, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(text, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        var dialog = new ContentDialog { Title = title, Content = text, CloseButtonText = UiText.Translate("Cancel") };
        dialog.PreviewKeyDown += (_, e) =>
        {
            uint key = (uint)e.Key;
            var held = Held();
            if (HotkeyGesture.IsModifierKey(key) || (key == Escape && held == HotkeyModifiers.None))
            {
                return;
            }

            e.Handled = true;
            var gesture = new HotkeyGesture(held, key);
            if (anywhere && HotkeyGesture.Problem(held, key) is { } problem)
            {
                text.Text = problem;
            }
            else if (anywhere || HotkeyGesture.TryParseChord(gesture.ToString(), out var _))
            {
                Take(gesture);
            }
        };

        await using var recorder = anywhere ? await HotkeyRecorder.StartAsync(window, gesture => DispatcherQueue.TryEnqueueGuarded(() => Take(gesture))) : null;
        await ShowAsync(dialog);
        return recorded;

        void Take(HotkeyGesture gesture)
        {
            recorded = gesture;
            dialog.Hide();
        }
    }

    private static HotkeyModifiers Held() =>
        (IsDown(VirtualKey.Control) ? HotkeyModifiers.Control : 0)
        | (IsDown(VirtualKey.Menu) ? HotkeyModifiers.Alt : 0)
        | (IsDown(VirtualKey.Shift) ? HotkeyModifiers.Shift : 0);

    private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}
