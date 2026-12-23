using System.Threading.Channels;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Services;

/// <summary>
/// The history as the app uses it. Whatever changes it runs on one worker, in the order it was asked for; reading happens
/// on other threads at any time. Events come from the worker, after the change was stored.
/// </summary>
public sealed partial class ClipHistoryService : IAsyncDisposable
{
    private readonly ClipStore store;
    private readonly IImageAnalyzer? imageAnalyzer;
    private readonly Func<CaptureRules> rulesProvider;
    private readonly TimeProvider time;
    private readonly Channel<Func<Task>> queue = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource shutdown = new();
    private Task? worker;

    public ClipHistoryService(ClipStore store, IImageAnalyzer? imageAnalyzer, Func<CaptureRules> rulesProvider, TimeProvider? time = null)
    {
        this.store = store;
        this.imageAnalyzer = imageAnalyzer;
        this.rulesProvider = rulesProvider;
        this.time = time ?? TimeProvider.System;
    }

    public event EventHandler<ClipChangedEventArgs>? Changed;

    public event EventHandler? GroupsChanged;

    /// <summary>A copy lost white space around its text before it was stored; the clipboard still has it.</summary>
    public event EventHandler<ClipCapture>? TextTrimmed;

    public ClipStore Store => store;

    public void Start() => worker ??= Task.Run(async () =>
    {
        await foreach (var work in queue.Reader.ReadAllAsync(shutdown.Token).ConfigureAwait(false))
        {
            await work().ConfigureAwait(false);
        }
    });

    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        if (worker is not null)
        {
            // What was copied last should still be stored, but closing must not hang on it.
            if (await Task.WhenAny(worker, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false) != worker)
            {
                await shutdown.CancelAsync().ConfigureAwait(false);
            }

            try
            {
                await worker.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        shutdown.Dispose();
    }

    /// <returns>The entry that holds the capture now; null when the rules keep it out.</returns>
    public Task<ClipEntry?> AddAsync(ClipCapture capture)
    {
        return EnqueueAsync(async () =>
        {
            if (await StoreAsync(capture).ConfigureAwait(false) is not { } stored)
            {
                return null;
            }

            if (stored.IsNew)
            {
                RaiseAdded(stored.Entry, capture);
            }
            else if (stored.Changed)
            {
                Raise(ClipChangeKind.Updated, stored.Entry, capture: capture);
            }

            return stored.Entry;
        });
    }

    /// <summary>Stores many captures at once, with one event in the end.</summary>
    /// <returns>How many entries are new.</returns>
    public Task<int> ImportAsync(IReadOnlyList<ClipCapture> captures)
    {
        return EnqueueAsync(async () =>
        {
            int created = 0;
            bool changed = false;
            foreach (var capture in captures)
            {
                try
                {
                    var stored = await StoreAsync(capture).ConfigureAwait(false);
                    created += stored is { IsNew: true } ? 1 : 0;
                    changed |= stored is { Changed: true };
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    AppLog.Error("Importing one item failed.", ex);
                }
            }

            if (changed)
            {
                ApplyLimits();
                Raise(ClipChangeKind.Reset);
            }

            return created;
        });
    }

    public Task SetPinnedAsync(long id, bool pinned) => EnqueueAsync(() =>
    {
        if (store.SetPinned(id, pinned, time.GetUtcNow()))
        {
            RaiseUpdated(id);
        }
    });

    /// <summary>Counts a use: the entry moves to the top.</summary>
    /// <param name="toTop">Also moves it above the others, as a new copy of it would.</param>
    public Task MarkUsedAsync(long id, bool toTop = true) => EnqueueAsync(() =>
    {
        if (store.Touch(id, time.GetUtcNow(), toTop))
        {
            RaiseUpdated(id);
        }
    });

    /// <param name="title">Null or empty takes the title away.</param>
    public Task<ClipEntry?> SetTitleAsync(long id, string? title) => EnqueueAsync(() =>
    {
        var entry = store.SetTitle(id, title);
        if (entry is not null)
        {
            Raise(ClipChangeKind.Updated, entry);
        }

        return entry;
    });

    public Task<IReadOnlyList<ClipEntry>> QueryAsync(ClipQuery query, CancellationToken cancellationToken = default) =>
        Task.Run(() => store.Query(query, cancellationToken), cancellationToken);

    public Task<int> CountAsync(ClipQuery query, CancellationToken cancellationToken = default) =>
        Task.Run(() => store.Count(query, cancellationToken), cancellationToken);

    public Task<ClipEntry?> GetEntryAsync(long id) => Task.Run(() => store.GetEntry(id));

    public Task<IReadOnlyList<(long Id, string? Title, string Text)>> GetSearchTextsAsync(ClipQuery query) => Task.Run(() => store.GetSearchTexts(query));

    public Task<IReadOnlyList<ClipFormatData>> GetFormatsAsync(long id) => Task.Run(() => store.GetFormats(id));

    public Task<ClipFormatData?> GetFirstFormatAsync(long id, IReadOnlyList<string> names) => Task.Run(() => store.GetFirstFormat(id, names));

    public Task<byte[]?> GetThumbnailAsync(long id) => Task.Run(() => store.GetThumbnail(id));

    public Task<StoreStats> GetStatsAsync() => Task.Run(store.GetStats);

    /// <summary>Which of these tabs have something to show.</summary>
    public Task<IReadOnlySet<ClipFilter>> FindFilledAsync(params ClipFilter[] tabs) => Task.Run(() => store.FindFilled(tabs));

    public Task<string?> GetStateValueAsync(string name) => Task.Run(() => store.GetStateValue(name));

    public Task SetStateValueAsync(string name, string value) => EnqueueAsync(() => store.SetStateValue(name, value));

    public Task<IReadOnlyList<ClipGroup>> GetGroupsAsync() => Task.Run(store.GetGroups);

    public Task<ClipGroup> CreateGroupAsync(string name, string glyph) => EnqueueAsync(() =>
    {
        var group = store.CreateGroup(name, glyph, time.GetUtcNow());
        RaiseGroupsChanged();
        return group;
    });

    public Task<bool> UpdateGroupAsync(long id, string? name, string? glyph) => EnqueueAsync(() =>
    {
        bool exists = store.UpdateGroup(id, name, glyph);
        RaiseGroupsChanged();
        return exists;
    });

    public Task<int> DeleteGroupAsync(long id) => EnqueueAsync(() =>
    {
        int members = store.DeleteGroup(id, time.GetUtcNow());
        Raise(ClipChangeKind.Reset);
        RaiseGroupsChanged();
        return members;
    });

    /// <returns>How many were not in the group yet, or were being deleted.</returns>
    public Task<int> AddToGroupAsync(IReadOnlyList<long> clipIds, long groupId)
    {
        return EnqueueAsync(() =>
        {
            var added = clipIds.Distinct().Where(id => store.AddToGroup(id, groupId, time.GetUtcNow())).ToList();
            added.ForEach(RaiseUpdated);
            RaiseGroupsChanged();
            return added.Count;
        });
    }

    public Task<bool> RemoveFromGroupAsync(long clipId, long groupId) => EnqueueAsync(() =>
    {
        bool removed = store.RemoveFromGroup(clipId, groupId, time.GetUtcNow());
        if (removed)
        {
            RaiseUpdated(clipId);
            RaiseGroupsChanged();
        }

        return removed;
    });

    /// <returns>How many entries the file holds; without a pinned or grouped one no file is written.</returns>
    public Task<int> ExportPinnedAsync(string path, string password) => Task.Run(() => PinnedTransfer.Export(store, path, password));

    /// <exception cref="PinnedTransferException">The password is wrong, or the file is no export.</exception>
    public async Task<PinnedImportResult> ImportPinnedAsync(string path, string password)
    {
        var export = await Task.Run(() => PinnedTransfer.Read(path, password)).ConfigureAwait(false);
        return await EnqueueAsync(() =>
        {
            var imported = PinnedTransfer.Apply(store, export, time.GetUtcNow());
            Raise(ClipChangeKind.Reset);
            RaiseGroupsChanged();
            return imported;
        }).ConfigureAwait(false);
    }

    private async Task<UpsertResult?> StoreAsync(ClipCapture copied)
    {
        var rules = rulesProvider();
        if (!copied.IsKept && ((rules.IsPaused && !copied.IsImport) || rules.IsIgnored(copied.Source)))
        {
            return null;
        }

        var capture = rules.TrimCopiedText && CaptureTrim.TrimPlainText(copied) is { } trimmed ? trimmed : copied;
        if (capture.TotalBytes > rules.MaxItemBytes)
        {
            AppLog.Info($"Skipped a copy of {capture.TotalBytes:N0} bytes (the limit is {rules.MaxItemBytes:N0}).");
            return null;
        }

        if (ContentClassifier.Classify(capture) is not { } classified
            || (!copied.IsKept && !rules.Records(classified))
            || ContentClassifier.IsWhitespaceOnly(classified))
        {
            return null;
        }

        var image = classified.Kind == ClipKind.Image ? await AnalyzeAsync(capture).ConfigureAwait(false) : null;
        if (image?.PixelHash is { } pixels)
        {
            // The same picture comes as a bitmap from one app and as PNG from another.
            classified = classified with { ContentHash = pixels };
        }

        if (IsForgotten(classified, capture))
        {
            return null;
        }

        var stored = store.Upsert(capture, classified, image, bumpIfExists: !capture.IsImport);
        if (stored is not null && capture != copied && CaptureTrim.WritesBack(copied))
        {
            Notify(() => TextTrimmed?.Invoke(this, capture));
        }

        return stored;
    }

    private async Task<ImageAnalysis?> AnalyzeAsync(ClipCapture capture)
    {
        try
        {
            return imageAnalyzer is null ? null : await imageAnalyzer.AnalyzeAsync(capture, shutdown.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Worth keeping without its thumbnail: the app that copied it may still read it.
            AppLog.Warn($"Reading a copied picture failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Whether the user said never to keep this. A new copy of it is counted.</summary>
    private bool IsForgotten(ClassifiedClip classified, ClipCapture capture)
    {
        string fingerprint = ForgetFingerprint.Of(classified);
        if (!store.IsForgotten(fingerprint))
        {
            return false;
        }

        if (!capture.IsImport)
        {
            store.RecordForgottenBlock(fingerprint, capture.CapturedAtUtc);
            RaiseForgottenChanged();
        }

        return true;
    }

    private Task EnqueueAsync(Action work) => EnqueueAsync(() =>
    {
        work();
        return true;
    });

    private Task<T> EnqueueAsync<T>(Func<T> work) => EnqueueAsync(() => Task.FromResult(work()));

    private Task<T> EnqueueAsync<T>(Func<Task<T>> work)
    {
        // Without this option the caller's next lines would run on the worker and hold it up.
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool queued = queue.Writer.TryWrite(async () =>
        {
            try
            {
                completion.TrySetResult(await work().ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                AppLog.Error("Changing the history failed.", ex);
                completion.TrySetException(ex);
            }
        });
        return queued ? completion.Task : Task.FromException<T>(new InvalidOperationException("The history is closing."));
    }

    /// <summary>Tells about a new entry, and applies the limits now that there is one more.</summary>
    private void RaiseAdded(ClipEntry entry, ClipCapture? capture = null)
    {
        Raise(ClipChangeKind.Added, entry, capture: capture);
        if (ApplyLimits() > 0)
        {
            Raise(ClipChangeKind.Reset);
        }
    }

    private void RaiseUpdated(long id)
    {
        if (store.GetEntry(id) is { } entry)
        {
            Raise(ClipChangeKind.Updated, entry);
        }
    }

    private void Raise(ClipChangeKind kind, ClipEntry? entry = null, long? id = null, ClipCapture? capture = null) =>
        Notify(() => Changed?.Invoke(this, new ClipChangedEventArgs(kind, entry, id, capture)));

    private void RaiseGroupsChanged() => Notify(() => GroupsChanged?.Invoke(this, EventArgs.Empty));

    /// <summary>A listener that fails must not turn a stored change into a failed one.</summary>
    private static void Notify(Action raise)
    {
        try
        {
            raise();
        }
        catch (Exception ex)
        {
            AppLog.Error("A listener of the history failed.", ex);
        }
    }
}
