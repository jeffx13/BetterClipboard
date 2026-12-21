using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;

namespace BetterClipboard.App;

public sealed partial class AppController
{
    private static readonly SourceAppInfo OwnTextSource = new("BetterClipboard", null, "BetterClipboard");

    public async Task<string?> GetEntryPlainTextAsync(long id)
    {
        var format = await History.GetFirstFormatAsync(id, [ClipFormatNames.UnicodeText]);
        return format is null ? null : UnicodeTextCodec.Decode(format.Data);
    }

    public async Task PasteTextAsync(string text, string? sourceText = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            var formats = PlainTextFormats(text);
            await DeliverAsync(formats, paste: true, PasteTimeline.StartNow());
            if (TextTransforms.IsNewCard(sourceText, text))
            {
                await RecordTextAsync(formats);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Pasting a transformed text failed.", ex);
            flyout?.Dismiss(restoreFocus: true);
        }
    }

    public async Task<string?> CopyPictureTextAsync(ClipEntry entry, bool asRead = false)
    {
        var (read, problem) = await ReadPictureTextAsync(entry);
        if (read is null)
        {
            return problem;
        }

        var text = asRead ? read : TextTransforms.Tidy(read);
        AppLog.Info($"Copying the text of the picture of entry {entry.Id} ({text.Length:N0} characters).");
        return await CopyTextAsync(text, sourceText: null);
    }

    public async Task<string?> PastePictureTextAsync(ClipEntry entry)
    {
        var (read, problem) = await ReadPictureTextAsync(entry);
        if (read is null)
        {
            return problem;
        }

        await PasteTextAsync(TextTransforms.Tidy(read));
        return null;
    }

    public async Task<string?> CopyTextAsync(string text, string? sourceText)
    {
        try
        {
            var formats = PlainTextFormats(text);
            await (monitor ?? throw new InvalidOperationException("The clipboard monitor is not running.")).WriteAsync(formats);
            if (TextTransforms.IsNewCard(sourceText, text))
            {
                await RecordTextAsync(formats);
            }

            AppLog.Info($"Copied a text made from a card ({text.Length:N0} characters).");
            flyout?.Dismiss(restoreFocus: true);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn($"Putting a text made from a card on the clipboard failed ({ex.GetType().Name}: {ex.Message}).");
            return UiText.Translate("Could not put it on the clipboard.");
        }
    }

    private async Task<(string? Text, string? Problem)> ReadPictureTextAsync(ClipEntry entry)
    {
        try
        {
            var read = await History.GetPictureTextAsync(entry.Id);
            if (read.Problem() is { } problem)
            {
                AppLog.Info($"Copy text of the picture of entry {entry.Id}: {read.Outcome}.");
                return (null, problem);
            }

            return (read.Text, null);
        }
        catch (NotSupportedException)
        {
            return (null, PictureTextResult.NoLanguage.Problem());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn($"Reading the text of the picture of entry {entry.Id} failed ({ex.GetType().Name}: {ex.Message}).");
            return (null, PictureTextResult.Failed.Problem());
        }
    }

    private static ClipFormatData[] PlainTextFormats(string text) => [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(text))];

    private async Task RecordTextAsync(IReadOnlyList<ClipFormatData> formats)
    {
        try
        {
            var entry = await History.AddAsync(new ClipCapture
            {
                Formats = formats,
                CapturedAtUtc = DateTimeOffset.UtcNow,
                Origin = ClipOrigin.Captured,
                Source = OwnTextSource,
            });
            if (entry is null)
            {
                AppLog.Info("A text made from a card was not kept in the history (capturing paused, over the size limit, only white space, or forgotten forever).");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Keeping a text made from a card in the history failed.", ex);
        }
    }
}
