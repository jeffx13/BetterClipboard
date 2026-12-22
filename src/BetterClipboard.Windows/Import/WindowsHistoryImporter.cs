using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Windows.Imaging;
using Windows.ApplicationModel.DataTransfer;
using WinRtClipboard = Windows.ApplicationModel.DataTransfer.Clipboard;

namespace BetterClipboard.Windows.Import;

public enum WindowsHistoryStatus
{
    Read,
    TurnedOff,
    Denied,
    Failed,
}

/// <summary>Brings over what Windows' own clipboard history (Win+V) and its pins hold.</summary>
public sealed class WindowsHistoryImporter(ClipHistoryService history, WindowsPinnedStore? pinnedStore = null)
{
    private const string SeenState = "windows.pins";

    private static readonly TimeSpan WindowsIsLate = TimeSpan.FromSeconds(10);

    private readonly WindowsPinnedStore pinnedStore = pinnedStore ?? new WindowsPinnedStore();

    public DateTimeOffset? SeenUntil => history.Store.GetStateValue(SeenState) switch
    {
        null => null,
        var text when long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long time) => DateTimeOffset.FromUnixTimeMilliseconds(time),
        _ => DateTimeOffset.UtcNow, // version 0.2.16 and before kept something else here, and had imported at every start
    };

    public void See(DateTimeOffset at) => _ = history.SetStateValueAsync(SeenState, at.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));

    /// <param name="seenUntil">Leaves out what was copied before; null brings everything.</param>
    public Task<(int Created, WindowsHistoryStatus Status)> ImportAsync(DateTimeOffset? seenUntil) => Task.Run(async () =>
    {
        var after = seenUntil + WindowsIsLate ?? DateTimeOffset.MinValue;
        var (captures, status) = await ReadHistoryAsync(after).ConfigureAwait(false);
        captures.AddRange(await ReadPinnedAsync(after).ConfigureAwait(false));
        int created = await history.ImportAsync(captures).ConfigureAwait(false);
        AppLog.Info($"Windows' history ({status}): {captures.Count} items to import, {created} of them new.");
        return (created, status);
    });

    internal async Task<IReadOnlyList<ClipCapture>> ReadPinnedAsync(DateTimeOffset after)
    {
        var captures = new List<ClipCapture>();
        foreach (var item in pinnedStore.ReadItems().Where(item => item.Timestamp > after))
        {
            var formats = new List<ClipFormatData>();
            foreach (var format in item.Formats)
            {
                try
                {
                    formats.AddRange(format.Name switch
                    {
                        "Text" => [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(TextOf(format)))],
                        "HTML Format" => [new ClipFormatData(ClipFormatNames.Html, Encoding.UTF8.GetBytes(TextOf(format)))],
                        "Rich Text Format" => [new ClipFormatData(ClipFormatNames.Rtf, Encoding.Latin1.GetBytes(TextOf(format)))],
                        "Bitmap" => await ImageCodec.ToClipboardFormatsAsync(format.Data, CancellationToken.None).ConfigureAwait(false),
                        _ => [],
                    });
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Reading '{format.Name}' of an item pinned in Windows failed: {ex.Message}");
                }
            }

            if (formats.Count > 0)
            {
                captures.Add(new ClipCapture { Formats = formats, CapturedAtUtc = item.Timestamp, Origin = ClipOrigin.WindowsPinned, Pin = true });
            }
        }

        return captures;

        static string TextOf(WindowsPinnedFormat format) => Encoding.Unicode.GetString(format.Data).TrimEnd('\0');
    }

    private static async Task<(List<ClipCapture> Captures, WindowsHistoryStatus Status)> ReadHistoryAsync(DateTimeOffset after)
    {
        var captures = new List<ClipCapture>();
        try
        {
            if (!WinRtClipboard.IsHistoryEnabled())
            {
                return (captures, WindowsHistoryStatus.TurnedOff);
            }

            var read = await WinRtClipboard.GetHistoryItemsAsync().AsTask().ConfigureAwait(false);
            foreach (var item in read.Items.Where(item => item.Timestamp > after))
            {
                try
                {
                    if (await ReadFormatsAsync(item.Content).ConfigureAwait(false) is { Count: > 0 } formats)
                    {
                        captures.Add(new ClipCapture { Formats = formats, CapturedAtUtc = item.Timestamp.ToUniversalTime(), Origin = ClipOrigin.WindowsHistory });
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Reading an item of Windows' history failed: {ex.Message}");
                }
            }

            return (captures, read.Status switch
            {
                ClipboardHistoryItemsResultStatus.Success => WindowsHistoryStatus.Read,
                ClipboardHistoryItemsResultStatus.AccessDenied => WindowsHistoryStatus.Denied,
                _ => WindowsHistoryStatus.TurnedOff,
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Reading Windows' history failed: {ex.Message}");
            return (captures, WindowsHistoryStatus.Failed);
        }
    }

    private static async Task<List<ClipFormatData>> ReadFormatsAsync(DataPackageView content)
    {
        var formats = new List<ClipFormatData>();
        if (content.Contains(StandardDataFormats.StorageItems))
        {
            var paths = (await content.GetStorageItemsAsync()).Select(item => item.Path).Where(path => !string.IsNullOrEmpty(path)).ToList();
            if (paths.Count > 0)
            {
                formats.Add(new ClipFormatData(ClipFormatNames.HDrop, DropFilesCodec.Encode(paths)));
            }
        }

        if (content.Contains(StandardDataFormats.Text))
        {
            formats.Add(new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(await content.GetTextAsync())));
        }

        if (content.Contains(StandardDataFormats.Html) && await content.GetHtmlFormatAsync() is { Length: > 0 } html)
        {
            // Its header counts UTF-8 bytes.
            formats.Add(new ClipFormatData(ClipFormatNames.Html, Encoding.UTF8.GetBytes(html)));
        }

        if (content.Contains(StandardDataFormats.Rtf) && await content.GetRtfAsync() is { Length: > 0 } rtf)
        {
            formats.Add(new ClipFormatData(ClipFormatNames.Rtf, Encoding.Latin1.GetBytes(rtf)));
        }

        if (content.Contains(StandardDataFormats.Bitmap))
        {
            using var stream = await (await content.GetBitmapAsync()).OpenReadAsync();
            using var picture = new MemoryStream();
            await stream.AsStreamForRead().CopyToAsync(picture).ConfigureAwait(false);
            formats.AddRange(await ImageCodec.ToClipboardFormatsAsync(picture.ToArray(), CancellationToken.None).ConfigureAwait(false));
        }

        return formats;
    }
}
