using BetterClipboard.Core.Content;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Services;

public sealed partial class ClipHistoryService
{
    public Task<ClipEditOutcome> SaveEditAsync(ClipEditRequest request) => EnqueueAsync(() => SaveEdit(request));

    /// <summary>Whether an edit of this entry can only be stored beside it.</summary>
    public Task<bool> MustSaveEditAsCopyAsync(ClipEntry entry) =>
        Task.Run(() => ClipEdits.MustSaveAsCopy(entry, entry.Id > 0 && store.IsTracked(entry.Id)));

    private ClipEditOutcome SaveEdit(ClipEditRequest request)
    {
        var capture = request.Capture;
        if (capture.TotalBytes > rulesProvider().MaxItemBytes)
        {
            return new ClipEditOutcome(ClipEditOutcomeKind.TooLarge);
        }

        if (ContentClassifier.Classify(capture) is not { Kind: not ClipKind.Image } classified)
        {
            return new ClipEditOutcome(ClipEditOutcomeKind.NotStorable);
        }

        if (ContentClassifier.IsWhitespaceOnly(classified, capture))
        {
            return new ClipEditOutcome(ClipEditOutcomeKind.Empty);
        }

        if (store.IsForgotten(ForgetFingerprint.Of(classified)))
        {
            return new ClipEditOutcome(ClipEditOutcomeKind.Forgotten);
        }

        var original = request.EntryId is { } id ? store.GetEntry(id) : null;
        bool inPlace = !request.AsCopy && original is not null && !ClipEdits.MustSaveAsCopy(original, store.IsTracked(original.Id));

        // An entry deleted while it was edited is stored anew: what the user typed is never lost.
        var write = (inPlace ? store.ReplaceContent(original!.Id, capture, classified) : null) ?? store.InsertEditedCopy(capture, classified, original?.Id);
        var outcome = write.Outcome;
        if (outcome.RemovedId is { } merged)
        {
            Raise(ClipChangeKind.Removed, id: merged);
        }

        if (write.IsNew)
        {
            RaiseAdded(outcome.Entry!);
        }
        else if (outcome.Kind != ClipEditOutcomeKind.Unchanged)
        {
            Raise(ClipChangeKind.Updated, outcome.Entry);
        }

        if (write.GroupsChanged)
        {
            RaiseGroupsChanged();
        }

        return outcome;
    }
}
