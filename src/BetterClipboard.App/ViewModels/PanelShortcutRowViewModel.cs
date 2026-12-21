using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;

namespace BetterClipboard.App.ViewModels;

public sealed record PanelChordViewModel(string ActionId, string Text)
{
    public string RemoveName => UiText.Format($"Remove {Text}");
}

public sealed partial class PanelShortcutRowViewModel(string actionId, string label) : ObservableObject, ISearchableItem
{
    public string ActionId { get; } = actionId;

    public string Label { get; } = label;

    [ObservableProperty]
    public partial IReadOnlyList<PanelChordViewModel> Chords { get; private set; } = [];

    [ObservableProperty]
    public partial bool IsChanged { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddText))]
    public partial bool IsRecording { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MessageVisibility))]
    public partial string Message { get; private set; } = string.Empty;

    public IEnumerable<string> SearchTexts => [Label, .. Chords.Select(chord => chord.Text)];

    public string AddText => UiText.Translate(IsRecording ? "Press the keys…" : "Add");

    public string AddName => UiText.Format($"Add a shortcut for {Label}");

    public string ResetName => UiText.Format($"Reset the shortcuts of {Label}");

    public Visibility MessageVisibility => Message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public void Show(IReadOnlyList<string> chords, bool isChanged, bool isRecording, string message)
    {
        if (!Chords.Select(chord => chord.Text).SequenceEqual(chords))
        {
            Chords = chords.Select(text => new PanelChordViewModel(ActionId, text)).ToArray();
        }

        IsChanged = isChanged;
        IsRecording = isRecording;
        Message = message;
    }
}
