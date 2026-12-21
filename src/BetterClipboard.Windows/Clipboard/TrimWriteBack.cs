using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;

namespace BetterClipboard.Windows.Clipboard;

public sealed class TrimWriteBack : IDisposable
{
    private readonly ClipHistoryService history;
    private readonly ClipboardMonitor monitor;

    public TrimWriteBack(ClipHistoryService history, ClipboardMonitor monitor)
    {
        this.history = history;
        this.monitor = monitor;
        history.TextTrimmed += OnTextTrimmed;
    }

    public void Dispose() => history.TextTrimmed -= OnTextTrimmed;

    private async void OnTextTrimmed(object? sender, ClipCapture capture)
    {
        try
        {
            if (!await monitor.ReplaceIfUnchangedAsync(capture.Formats, capture.ClipboardSequence!.Value).ConfigureAwait(false))
            {
                AppLog.Info("Left the clipboard as it is: a newer copy had come before the trimmed text could be put back.");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"The trimmed text could not be put back on the clipboard: {ex.Message}");
        }
    }
}
