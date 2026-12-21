using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Settings;
using BetterClipboard.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterClipboard.App.ViewModels;

public sealed partial class SettingsViewModel
{
    private IReadOnlyDictionary<string, IReadOnlyList<string>> panelShortcuts = new Dictionary<string, IReadOnlyList<string>>();

    private (string ActionId, string Text)? shortcutMessage;

    public System.Collections.ObjectModel.ObservableCollection<PanelShortcutRowViewModel> PanelShortcutRows { get; } = [];

    [ObservableProperty]
    public partial bool HasPanelShortcutChanges { get; private set; }

    public string? RecordingShortcutActionId { get; private set; }

    private void LoadPanelShortcuts(AppSettings settings)
    {
        panelShortcuts = settings.PanelShortcuts;
        RebuildPanelShortcutRows();
    }

    private void RebuildPanelShortcutRows()
    {
        if (PanelShortcutRows.Count == 0)
        {
            foreach (var action in PanelShortcuts.All)
            {
                PanelShortcutRows.Add(new PanelShortcutRowViewModel(action.Id, UiText.Translate(action.Label)));
            }
        }

        foreach (var (row, action) in PanelShortcutRows.Zip(PanelShortcuts.All))
        {
            string message = shortcutMessage is { } known && known.ActionId == action.Id ? known.Text : string.Empty;
            row.Show(PanelShortcuts.ChordsOf(panelShortcuts, action), panelShortcuts.ContainsKey(action.Id), RecordingShortcutActionId == action.Id, message);
        }

        HasPanelShortcutChanges = panelShortcuts.Count > 0;
    }

    public void StartRecordingShortcut(string actionId)
    {
        RecordingShortcutActionId = actionId;
        shortcutMessage = null;
        RebuildPanelShortcutRows();
    }

    public void StopRecordingShortcut()
    {
        if (RecordingShortcutActionId is not null)
        {
            RecordingShortcutActionId = null;
            RebuildPanelShortcutRows();
        }
    }

    public void AddPanelChord(HotkeyGesture chord)
    {
        if (RecordingShortcutActionId is not { } actionId)
        {
            return;
        }

        string text = chord.ToString();
        var chords = PanelShortcuts.ChordsOf(panelShortcuts, PanelShortcuts.Find(actionId)!);
        if (PanelShortcuts.ClashWith(panelShortcuts, actionId, text) is { } other)
        {
            RecordingShortcutActionId = null;
            shortcutMessage = (actionId, UiText.Format($"{text} is already used by {UiText.Translate(other.Label)}."));
            RebuildPanelShortcutRows();
        }
        else if (chords.Contains(text))
        {
            StopRecordingShortcut();
        }
        else
        {
            ChangePanelShortcuts(shortcuts => PanelShortcuts.With(shortcuts, actionId, [.. chords, text]));
        }
    }

    public void RemovePanelChord(string actionId, string chord)
    {
        var chords = PanelShortcuts.ChordsOf(panelShortcuts, PanelShortcuts.Find(actionId)!);
        ChangePanelShortcuts(shortcuts => PanelShortcuts.With(shortcuts, actionId, chords.Where(text => text != chord).ToArray()));
    }

    public void ResetPanelShortcut(string actionId) => ChangePanelShortcuts(shortcuts => PanelShortcuts.Without(shortcuts, actionId));

    public void ResetAllPanelShortcuts() => ChangePanelShortcuts(_ => new Dictionary<string, IReadOnlyList<string>>());

    private void ChangePanelShortcuts(Func<IReadOnlyDictionary<string, IReadOnlyList<string>>, IReadOnlyDictionary<string, IReadOnlyList<string>>> change)
    {
        shortcutMessage = null;
        RecordingShortcutActionId = null;
        panelShortcuts = change(panelShortcuts);
        Update(s => s with { PanelShortcuts = change(s.PanelShortcuts) });
        RebuildPanelShortcutRows();
    }
}
