using BetterClipboard.App.ViewModels;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace BetterClipboard.App.Views;

public sealed partial class ClipboardFlyout
{
    private readonly CardSelection selection = new();

    private bool movingSelection;

    private long? restingId;

    private void InitializeSelection()
    {
        ItemsList.SelectionChanged += (_, _) => Marks_SelectionChanged();
        ViewModel.Items.CollectionChanged += (_, _) =>
        {
            if (selection.Prune(CardIds()))
            {
                ApplyMarks();
            }
        };
    }

    private List<long> CardIds() => ViewModel.Items.Select(card => card.Id).ToList();

    private List<ClipItemViewModel> MarkedCards() => ViewModel.Items.Where(card => selection.Contains(card.Id)).ToList();

    private void Marks_SelectionChanged()
    {
        if (movingSelection || Selected is not { } card || ((IsKeyDown(VirtualKey.Control) || IsKeyDown(VirtualKey.Shift)) && IsKeyDown(VirtualKey.LeftButton)))
        {
            return;
        }

        restingId = card.Id;
        if (selection.IsMultiple || selection.Anchor != card.Id)
        {
            selection.Reset(card.Id);
            ApplyMarks();
        }
    }

    private void ApplyMarks()
    {
        foreach (var card in ViewModel.Items)
        {
            card.IsMarked = selection.Contains(card.Id);
        }

        ViewModel.SetSelectedCount(selection.Count);
        UpdateStrip();
    }

    private void ClearMarks()
    {
        if (selection.IsMultiple)
        {
            selection.Reset(Selected?.Id);
            ApplyMarks();
        }
    }

    private void MoveSelectionTo(ClipItemViewModel? card)
    {
        movingSelection = true;
        try
        {
            if (!ReferenceEquals(Selected, card))
            {
                ItemsList.SelectedItem = card;
            }

            restingId = card?.Id;
        }
        finally
        {
            movingSelection = false;
        }
    }

    private bool TryMarkByClick(ClipItemViewModel card)
    {
        bool ctrl = IsKeyDown(VirtualKey.Control);
        bool shift = IsKeyDown(VirtualKey.Shift);
        if (!ctrl && !shift)
        {
            return false;
        }

        var order = CardIds();
        ClipItemViewModel? cursor = card;
        if (shift)
        {
            selection.ExtendTo(order, restingId, card.Id);
        }
        else
        {
            long rests = selection.Toggle(order, restingId, card.Id);
            cursor = ViewModel.Items.FirstOrDefault(c => c.Id == rests) ?? card;
        }

        MoveSelectionTo(cursor);
        ApplyMarks();
        DispatcherQueue.TryEnqueueGuarded(() => MoveSelectionTo(cursor));
        return true;
    }

    private void ExtendSelection(int delta)
    {
        var items = ViewModel.Items;
        if (items.Count == 0 || groupsNavigation)
        {
            return;
        }

        arrowNavigating = true;
        int from = Math.Max(ItemsList.SelectedIndex, 0);
        int to = Math.Clamp(from + delta, 0, items.Count - 1);
        selection.ExtendTo(CardIds(), items[from].Id, items[to].Id);

        SuspendPointerSelection();
        MoveSelectionTo(items[to]);
        ItemsList.ScrollIntoView(items[to]);
        ApplyMarks();
    }

    private async Task PasteMarkedAsync(bool tidy, bool paste = true)
    {
        try
        {
            var cards = MarkedCards();
            var (joined, sole) = await MarkedTextAsync(cards);
            if (joined.Length == 0)
            {
                if (tidy)
                {
                    ShowFileProblem(UiText.Translate("This item has no text to paste."));
                }
                else if (cards.Count > 0)
                {
                    await PasteItemAsync(cards[0], plainText: false, paste: paste);
                }

                return;
            }

            string text = tidy ? TextTransforms.Tidy(joined) : joined;
            string? source = tidy ? joined : sole;
            if (paste)
            {
                await controller.PasteTextAsync(text, source);
            }
            else if (await controller.CopyTextAsync(text, source) is { } problem)
            {
                ShowFileProblem(problem);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Error(paste ? "Pasting the selected cards failed." : "Copying the selected cards failed.", ex);
        }
    }

    private async Task<(string Joined, string? Sole)> MarkedTextAsync(IReadOnlyList<ClipItemViewModel> cards)
    {
        var texts = new List<string?>(cards.Count);
        foreach (var card in cards)
        {
            texts.Add(card.IsStored ? await ReadCardTextAsync(card) : null);
        }

        var found = texts.Where(text => !string.IsNullOrEmpty(text)).ToList();
        return (CardSelection.JoinTexts(texts), found.Count == 1 ? found[0] : null);
    }

    private void DeleteMarked()
    {
        var cards = MarkedCards();
        var items = ViewModel.Items;
        var next = items.Skip(items.IndexOf(cards[^1]) + 1).FirstOrDefault(card => !selection.Contains(card.Id))
            ?? items.Take(items.IndexOf(cards[0])).LastOrDefault(card => !selection.Contains(card.Id));
        selection.Reset(next?.Id);
        MoveSelectionTo(next);
        ApplyMarks();
        foreach (var card in cards)
        {
            DeleteItem(card, moveSelection: false);
        }
    }

    private void PinMarked()
    {
        var cards = MarkedCards();
        bool pin = cards.Any(card => !card.IsPinned);
        foreach (var card in cards)
        {
            if (!card.IsStored)
            {
                if (pin)
                {
                    _ = TogglePinAsync(card);
                }
            }
            else if (card.IsPinned != pin)
            {
                _ = controller.History.SetPinnedAsync(card.Id, pin);
            }
        }
    }

    private Task PasteBestOrMarkedAsync(bool ctrl, bool shift, long pressedAt) =>
        selection.IsMultiple ? PasteMarkedAsync(tidy: false) : PasteBestMatchAsync(ctrl, shift, pressedAt);

    private MenuFlyout ShowMarkedMenu(FrameworkElement target, global::Windows.Foundation.Point position)
    {
        var menu = new MenuFlyout();
        bool allPinned = MarkedCards().All(card => card.IsPinned);
        menu.Items.Add(MenuItem(UiText.Translate("Paste"), "\uE77F", "Enter", () => _ = PasteMarkedAsync(tidy: false)));
        menu.Items.Add(MenuItem(UiText.Translate("Tidy"), "\uE77F", KeyHint(PanelShortcuts.Tidy), () => _ = PasteMarkedAsync(tidy: true)));
        menu.Items.Add(MenuItem(UiText.Translate("Copy only"), "\uE8C8", KeyHint(PanelShortcuts.CopyOnly), () => _ = PasteMarkedAsync(tidy: false, paste: false)));
        menu.Items.Add(MenuItem(UiText.Translate("Copy tidy"), "\uE8C8", KeyHint(PanelShortcuts.CopyTidy), () => _ = PasteMarkedAsync(tidy: true, paste: false)));
        menu.Items.Add(MenuItem(allPinned ? UiText.Translate("Unpin") : UiText.Translate("Pin"), allPinned ? "\uE77A" : "\uE718", "Ctrl+P", PinMarked));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem(UiText.Translate("Delete"), "\uE74D", "Del", DeleteMarked));
        menu.Opened += Popup_Opened;
        menu.Closed += Popup_Closed;
        menu.ShowAt(target, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = position });
        return menu;
    }
}
