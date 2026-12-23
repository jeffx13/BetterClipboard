using BetterClipboard.Core.Prompts;

namespace BetterClipboard.Core.Services;

public sealed partial class ClipHistoryService
{
    /// <summary>So many prompts go into one transaction: an import of many thousands must not hold up copies.</summary>
    public const int PromptSliceSize = 1000;

    /// <summary>The archive of this agent has more prompts, or fewer.</summary>
    public event EventHandler<PromptAgent>? PromptsChanged;

    /// <summary>Stores what was read from one file of an agent.</summary>
    public async Task<PromptIngestResult> IngestPromptsAsync(PromptBatch batch)
    {
        var total = PromptIngestResult.None;
        var slices = batch.Prompts.Count == 0 ? [[]] : batch.Prompts.Chunk(PromptSliceSize).ToList();
        for (int i = 0; i < slices.Count; i++)
        {
            bool last = i == slices.Count - 1;
            var part = batch with { Prompts = slices[i] };
            var stored = await EnqueueAsync(() =>
            {
                var rules = rulesProvider();
                bool skip = batch.SkipPrompts || (rules.IsPaused && !batch.IsImport) || rules.IsIgnored(PromptAgents.SourceOf(batch.Agent));
                var result = store.IngestPrompts(part with { SkipPrompts = skip }, rules.MaxItemBytes, writeCheckpoint: last, time.GetUtcNow());
                if (result.Added > 0)
                {
                    RaisePromptsChanged(batch.Agent);
                }

                return result;
            }).ConfigureAwait(false);
            total = new PromptIngestResult(total.Added + stored.Added, total.Merged + stored.Merged, total.Skipped + stored.Skipped);
        }

        return total;
    }

    public Task<IReadOnlyList<PromptSummary>> QueryPromptsAsync(PromptQuery query, bool includeText = false, CancellationToken cancellationToken = default) =>
        Task.Run(() => store.QueryPrompts(query, includeText, cancellationToken), cancellationToken);

    public Task<int> CountPromptsAsync(PromptQuery query, CancellationToken cancellationToken = default) =>
        Task.Run(() => store.CountPrompts(query, cancellationToken), cancellationToken);

    public Task<PromptSummary?> GetPromptAsync(long id) => Task.Run(() => store.GetPrompt(id));

    /// <param name="agent">Null for both.</param>
    public Task<PromptStats> GetPromptStatsAsync(PromptAgent? agent) => Task.Run(() => store.GetPromptStats(agent));

    public Task<IReadOnlyList<PromptFile>> GetPromptFilesAsync(PromptAgent agent) => Task.Run(() => store.GetPromptFiles(agent));

    /// <summary>Deletes every sending of a text.</summary>
    public Task<int> DeletePromptsAsync(PromptAgent agent, string textHash) => EnqueueAsync(() =>
    {
        int deleted = store.DeletePrompts(agent, textHash, time.GetUtcNow());
        if (deleted > 0)
        {
            RaisePromptsChanged(agent);
        }

        return deleted;
    });

    private void RaisePromptsChanged(PromptAgent agent) => Notify(() => PromptsChanged?.Invoke(this, agent));
}
