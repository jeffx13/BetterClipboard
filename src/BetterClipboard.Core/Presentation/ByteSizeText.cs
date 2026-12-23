using BetterClipboard.Core.Localization;

namespace BetterClipboard.Core.Presentation;

/// <summary>As Explorer counts them: 1 KB = 1024 bytes.</summary>
public static class ByteSizeText
{
    public static string Format(long bytes) => UiText.Measure(bytes switch
    {
        < 1024 => UiText.Format($"{bytes} B"),
        < 1024 * 1024 => UiText.Format($"{bytes / 1024.0:0.#} KB"),
        < 1024L * 1024 * 1024 => UiText.Format($"{bytes / (1024.0 * 1024):0.#} MB"),
        _ => UiText.Format($"{bytes / (1024.0 * 1024 * 1024):0.##} GB"),
    });
}
