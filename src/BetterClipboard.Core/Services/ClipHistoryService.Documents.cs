using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Documents;

namespace BetterClipboard.Core.Services;

public sealed partial class ClipHistoryService
{
    /// <summary>Stores the present text of documents that another app keeps changing.</summary>
    /// <param name="isImport">Whether these texts are older than the watching: pausing does not concern them, and they do not move to the top.</param>
    /// <returns>One outcome for each document.</returns>
    public Task<IReadOnlyList<TrackedDocumentOutcome>> RecordDocumentsAsync(IReadOnlyList<TrackedDocument> documents, bool isImport)
    {
        return EnqueueAsync<IReadOnlyList<TrackedDocumentOutcome>>(() =>
        {
            var outcomes = documents.Select(document => RecordDocument(document, isImport)).ToList();
            var changed = outcomes.Where(outcome => outcome.Entry is not null).ToList();
            if (changed is [{ Entry: { } only } single])
            {
                if (single.IsNewEntry)
                {
                    RaiseAdded(only);
                }
                else
                {
                    Raise(ClipChangeKind.Updated, only);
                }
            }
            else if (changed.Count > 1)
            {
                ApplyLimits();
                Raise(ClipChangeKind.Reset);
            }

            return outcomes;
        });
    }

    public Task<bool> RenameDocumentAsync(string scope, string oldKey, string newKey, string? newTitle) => EnqueueAsync(() =>
    {
        bool moved = store.RenameDocument(scope, oldKey, newKey, newTitle);
        if (moved && newTitle is not null)
        {
            Raise(ClipChangeKind.Reset);
        }

        return moved;
    });

    /// <summary>Stops following documents; what was stored of them stays.</summary>
    /// <param name="keys">Null for all of the scope.</param>
    public Task<int> RemoveDocumentsAsync(string scope, IReadOnlyCollection<string>? keys) => EnqueueAsync(() => store.RemoveDocuments(scope, keys));

    private TrackedDocumentOutcome RecordDocument(TrackedDocument document, bool isImport)
    {
        var rules = rulesProvider();
        var capture = document.Capture;
        if ((rules.IsPaused && !isImport) || rules.IsIgnored(capture.Source) || capture.TotalBytes > rules.MaxItemBytes
            || ContentClassifier.Classify(capture) is not { PlainText: not null } classified
            || ContentClassifier.IsWhitespaceOnly(classified, capture)
            || IsForgotten(classified, capture))
        {
            // The document keeps the text last stored; the next one is compared with that.
            return TrackedDocumentOutcome.Skipped;
        }

        try
        {
            return store.RecordDocument(document, classified, isImport);
        }
        catch (Exception ex)
        {
            AppLog.Error("Storing the text of another app's document failed.", ex);
            return TrackedDocumentOutcome.Skipped;
        }
    }
}
