using System.Diagnostics;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Windows.Clipboard;
using BetterClipboard.Windows.Input;

namespace BetterClipboard.App;

/// <summary>Putting items on the clipboard and into the app the user came from.</summary>
public sealed partial class AppController
{
    private const long ReadAheadLimit = 4L * 1024 * 1024;

    private static readonly SourceAppInfo OwnSource = new("BetterClipboard", null, "BetterClipboard");

    private readonly HashSet<nint> toldAboutAdministrator = [];
    private (string Key, Task<IReadOnlyList<ClipFormatData>> Formats)? readAhead;

    /// <summary>The window a paste goes to.</summary>
    internal ForegroundContext? PasteTarget { get; set; }

    /// <summary>Reads the selected item before Enter is pressed, so that its paste does not wait for the history.</summary>
    internal void ReadAhead(ClipEntry? entry)
    {
        if (entry is null || entry.SizeBytes > ReadAheadLimit)
        {
            readAhead = null;
        }
        else if (readAhead?.Key != KeyOf(entry))
        {
            var read = History.GetFormatsAsync(entry.Id);
            _ = read.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            readAhead = (KeyOf(entry), read);
        }

        static string KeyOf(ClipEntry entry) => $"{entry.Id} {entry.ContentHash}";
    }

    /// <summary>Reads an item, which takes seconds when it is very large.</summary>
    /// <returns>What then pastes it, or only copies it. That tells what went wrong, in the user's language; null when it worked.</returns>
    public async Task<Func<bool, Task<string?>>> ReadForPasteAsync(ClipEntry entry, bool plainText, PasteTimeline? timeline = null)
    {
        var read = FormatsOfAsync(entry);
        await Task.WhenAny(read);
        timeline?.Mark("read");
        return paste => GuardAsync(async () =>
        {
            var formats = ReplayFormats.Prepare(await read, plainText);
            if (formats.Count == 0)
            {
                return UiText.Translate("There is nothing to paste in this item.");
            }

            var problem = await DeliverAsync(formats, paste, timeline);
            if (problem is null)
            {
                _ = History.MarkUsedAsync(entry.Id, Settings.Current.MoveToTopOnPaste);
            }

            return problem;
        });
    }

    public async Task<Func<bool, Task<string?>>> ReadForPasteAsync(OutsideItem item, bool plainText, PasteTimeline? timeline = null)
    {
        var read = item.FormatsAsync(History, plainText);
        await Task.WhenAny(read);
        timeline?.Mark("read");
        return paste => GuardAsync(async () =>
        {
            var formats = await read;
            if (formats.Count == 0)
            {
                return UiText.Translate("This item is gone.");
            }

            var problem = await DeliverAsync(formats, paste, timeline);
            if (problem is null)
            {
                _ = StoreAsync(item, formats, pin: false);
            }

            return problem;
        });
    }

    /// <summary>Pastes or copies a text made from an item. It becomes an item of its own unless it is <paramref name="madeFrom"/> unchanged.</summary>
    public async Task<string?> PasteTextAsync(string text, string? madeFrom, bool paste) =>
        await GuardAsync(async () =>
        {
            var formats = ClipEdits.TextFormats(text);
            var problem = await DeliverAsync(formats, paste, timeline: null);
            if (problem is null && TextTransforms.IsNewCard(madeFrom, text))
            {
                await History.AddAsync(new ClipCapture { Formats = formats, CapturedAtUtc = DateTimeOffset.UtcNow, Origin = ClipOrigin.Captured, Source = OwnSource });
            }

            return problem;
        });

    /// <summary>Pastes or copies several files at once.</summary>
    public async Task<string?> PasteFilesAsync(IReadOnlyList<string> paths, bool paste) =>
        await GuardAsync(() => DeliverAsync(ClipEdits.FileFormats(paths), paste, timeline: null));

    /// <summary>Puts formats on the clipboard and leaves the windows as they are.</summary>
    public async Task<string?> CopyAsync(IReadOnlyList<ClipFormatData> formats) =>
        await GuardAsync(async () =>
        {
            await Monitor.WriteAsync(formats);
            return null;
        });

    public async Task<string?> CopyAsync(ClipEntry entry) =>
        await GuardAsync(async () => ReplayFormats.Prepare(await FormatsOfAsync(entry), plainTextOnly: false) is { Count: > 0 } formats
            ? await CopyAsync(formats)
            : UiText.Translate("This item was deleted."));

    /// <summary>Keeps an item of another app's list in the history.</summary>
    public async Task<ClipEntry?> KeepAsync(OutsideItem item, bool pin) =>
        await StoreAsync(item, await item.FormatsAsync(History, plainText: false), pin, byUser: true);

    private async Task<ClipEntry?> StoreAsync(OutsideItem item, IReadOnlyList<ClipFormatData> formats, bool pin, bool byUser = false)
    {
        try
        {
            return await History.AddAsync(new ClipCapture
            {
                Formats = formats,
                CapturedAtUtc = DateTimeOffset.UtcNow,
                Origin = item.Entry.Origin,
                Source = item.Source,
                Pin = pin,
                IsKept = byUser,
            });
        }
        catch (Exception ex)
        {
            AppLog.Error($"Keeping an item of {item.Source.DisplayName} failed.", ex);
            return null;
        }
    }

    private ClipboardMonitor Monitor => monitor ?? throw new InvalidOperationException("The app has not started.");

    private async Task<IReadOnlyList<ClipFormatData>> FormatsOfAsync(ClipEntry entry)
    {
        if (readAhead is { } ahead && ahead.Key == $"{entry.Id} {entry.ContentHash}")
        {
            try
            {
                return await ahead.Formats;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Reading entry {entry.Id} ahead failed: {ex.Message}");
            }
        }

        return await History.GetFormatsAsync(entry.Id);
    }

    private static async Task<string?> GuardAsync(Func<Task<string?>> work)
    {
        try
        {
            return await work();
        }
        catch (Exception ex)
        {
            AppLog.Error("Putting an item on the clipboard failed.", ex);
            return UiText.Translate("The clipboard did not take it. Another app may be using it: try again.");
        }
    }

    /// <summary>
    /// Writes the clipboard, goes back to the app the panel was opened from and presses Ctrl+V there. The panel leaves the
    /// screen first, and comes back when the clipboard refused.
    /// </summary>
    private async Task<string?> DeliverAsync(IReadOnlyList<ClipFormatData> formats, bool paste, PasteTimeline? timeline)
    {
        nint target = PasteTarget?.TargetWindow ?? 0;
        bool type = paste && target != 0 && Settings.Current.PasteOnSelect;
        var shown = panel is { IsOpen: true } ? panel : null;
        shown?.StepAside();
        PasteOutcome? outcome = null;
        bool written = false;
        try
        {
            outcome = await Task.Run(async () =>
            {
                // Keys typed from now on wait until the paste is in, so that they land after it.
                var guard = type && !ProcessIntegrity.IsAboveCurrent(target) ? PasteKeyGuard.TryGetShared() : null;
                bool guarding = guard is not null && await guard.EngageAsync().ConfigureAwait(false);
                try
                {
                    await Monitor.WriteAsync(formats).ConfigureAwait(false);
                    written = true;
                    timeline?.Mark("clipboard");
                    if (target == 0)
                    {
                        return (PasteOutcome?)null;
                    }

                    ForegroundHelper.Activate(target);
                    long activated = Stopwatch.GetTimestamp();
                    return type ? await PasteInjector.PasteIntoWithOutcomeAsync(target, activated, timeline).ConfigureAwait(false) : null;
                }
                finally
                {
                    if (guarding)
                    {
                        await guard!.ReleaseAsync().ConfigureAwait(false);
                    }
                }
            });
        }
        finally
        {
            if (written)
            {
                shown?.FinishStepAside();
            }
            else
            {
                shown?.StepBack();
            }
        }

        if (outcome is { } way && way != PasteOutcome.Pasted && (way != PasteOutcome.TargetElevated || toldAboutAdministrator.Add(target)))
        {
            Notify(
                UiText.Translate("Copied: press Ctrl+V to paste"),
                way == PasteOutcome.TargetElevated
                    ? UiText.Translate("That window runs as administrator, and Windows does not let BetterClipboard type into it. The item is on the clipboard.")
                    : UiText.Translate("The other window did not come to the front. The item is on the clipboard."));
        }

        if (outcome is not null && (outcome != PasteOutcome.Pasted || timeline is { IsSlow: true }))
        {
            AppLog.Info($"Paste: {outcome}{(timeline is null ? string.Empty : $" after {timeline}")}.");
        }

        return null;
    }
}
