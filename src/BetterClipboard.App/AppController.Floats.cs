using BetterClipboard.App.Views;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;

namespace BetterClipboard.App;

public sealed partial class AppController
{
    private readonly List<FloatWindow> floats = [];

    private int openFloatCount;

    public void OpenFloat(string? text, FloatPicture? picture, Func<Task> copy, FloatRect workArea, double scale, FloatRect anchor)
    {
        FloatWindow? window = null;
        try
        {
            window = new FloatWindow(this, text, picture, copy, workArea, scale, anchor, floats.Count);
            floats.Add(window);
            Volatile.Write(ref openFloatCount, floats.Count);
            window.Closed += (sender, _) =>
            {
                floats.Remove((FloatWindow)sender);
                Volatile.Write(ref openFloatCount, floats.Count);
            };
            window.Present();
        }
        catch (Exception ex)
        {
            AppLog.Error("Opening a floating clip failed.", ex);
            window?.Close();
        }
    }

    private void CloseFloats()
    {
        foreach (var window in floats.ToArray())
        {
            window.Close();
        }
    }

    private void ApplyThemeToFloats()
    {
        foreach (var window in floats)
        {
            window.ApplyTheme();
        }
    }

    public async Task CopyForFloatAsync(ClipEntry entry)
    {
        try
        {
            var formats = ReplayFormats.Prepare(await TakeFormatsAsync(entry), plainTextOnly: false);
            if (formats.Count > 0 && monitor is { } writer)
            {
                await writer.WriteAsync(formats);
                if (Settings.Current.MoveToTopOnPaste)
                {
                    _ = History.MarkUsedAsync(entry.Id);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"Copying entry {entry.Id} from a floating clip failed.", ex);
        }
    }
}
