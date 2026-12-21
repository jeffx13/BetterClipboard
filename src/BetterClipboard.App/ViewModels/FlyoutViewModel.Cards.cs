using System.Diagnostics;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.App.ViewModels;

public sealed partial class FlyoutViewModel
{
    private static readonly TimeSpan StatusNoteLifetime = TimeSpan.FromSeconds(12);

    private (string Text, ViewKey View, long At)? statusNote;

    public void ShowStatusNote(string text)
    {
        statusNote = (text, CurrentViewKey, Stopwatch.GetTimestamp());
        StatusText = text;
    }

    private string? CurrentStatusNote()
    {
        if (selectedCount > 1)
        {
            return CardSelection.CountText(selectedCount);
        }

        if (statusNote is { } note && note.View == CurrentViewKey && Stopwatch.GetElapsedTime(note.At) < StatusNoteLifetime)
        {
            return note.Text;
        }

        statusNote = null;
        return null;
    }

    public async Task<ListedDeletion?> DeleteListedAsync()
    {
        if (IsShellView || IsPromptView || IsEverythingView)
        {
            return null;
        }

        await SettleSearchAsync();
        List<Core.Model.ClipEntry> listed;
        try
        {
            listed = await QueryEveryEntryAsync(CreateQuery(0), CancellationToken.None);
        }
        catch (Exception ex) when (ex is SearchPatternException or SearchTooSlowException)
        {
            return null;
        }

        var ids = DeleteListed.Select(listed);
        return ids.Count == 0 ? new ListedDeletion(0, 0, 0) : await controller.History.DeleteListedAsync(ids);
    }

    public const string MarkedKeyHint = "↵ paste · Del delete · Ctrl+P pin · Esc deselect";

    private int selectedCount;

    public void SetSelectedCount(int count)
    {
        if (selectedCount == count)
        {
            return;
        }

        selectedCount = count;
        KeyHint = CurrentKeyHint();
        _ = UpdateStatusAsync();
    }

    private void RefreshHeadings()
    {
        bool timeOrdered = string.IsNullOrWhiteSpace(ShownSearchText) || (!Fuzzy && !Pinyin);
        bool ordered = timeOrdered && !IsShellView && !IsPromptView && !IsEverythingView && Items.All(card => card.IsStored);
        var starts = ordered
            ? DayHeadings.FirstOfSections(Items.Select(card => (card.IsPinned, card.Entry.LastUsedUtc)).ToList(), controller.Settings.Current.PinnedOnTop, DateTimeOffset.Now)
            : new DaySection?[Items.Count];
        for (int i = 0; i < starts.Length; i++)
        {
            Items[i].Heading = starts[i] is { } section ? DayHeadings.Text(section) : string.Empty;
        }
    }
}
