using BetterClipboard.App.ViewModels;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Presentation;
using Microsoft.UI.Xaml;

namespace BetterClipboard.App.Views;

public sealed partial class ClipboardFlyout
{
    private ClipItemViewModel? stripCard;

    private void InitializeCards()
    {
        ItemsList.SelectionChanged += (_, _) => UpdateStrip();
        InitializeSelection();
    }

    private void UpdateStrip()
    {
        var selected = selection.IsMultiple ? null : Selected;
        if (ReferenceEquals(selected, stripCard))
        {
            return;
        }

        stripCard?.HideStrip();
        stripCard = selected;
        selected?.ShowStrip(
            Tip(UiText.Translate("Tidy and paste"), PanelShortcuts.Tidy),
            Tip(UiText.Translate("Paste the picture's text"), PanelShortcuts.Tidy),
            Tip(UiText.Translate("Delete"), PanelShortcuts.Delete),
            Tip(UiText.Translate("More actions"), PanelShortcuts.Menu));
    }

    private IReadOnlyList<string> Chords(string actionId) =>
        PanelShortcuts.Find(actionId) is { } action ? PanelShortcuts.ChordsOf(controller.Settings.Current.PanelShortcuts, action) : [];

    private string? KeyHint(string actionId) => Chords(actionId).FirstOrDefault();

    private string Tip(string name, string actionId)
    {
        string keys = string.Join(UiText.Translate(", "), Chords(actionId));
        return keys.Length == 0 ? name : UiText.Format($"{name} ({keys})");
    }

    private void StripTidy_Click(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } card)
        {
            _ = TidyCardAsync(card);
        }
    }

    private void StripDelete_Click(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } card)
        {
            DeleteItem(card);
        }
    }

    private void StripMenu_Click(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } card && sender is FrameworkElement button)
        {
            ShowItemMenu(card, button, new global::Windows.Foundation.Point(0, button.ActualHeight));
        }
    }

    private async Task DeleteListedAsync()
    {
        try
        {
            if (await ViewModel.DeleteListedAsync() is { } result)
            {
                ViewModel.ShowStatusNote(DeleteListed.Summary(result));
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Deleting the listed cards failed.", ex);
        }
    }

    internal void NoteRecycleFailure(int failed) => ViewModel.ShowStatusNote(DeleteListed.RecycleFailure(failed));
}
