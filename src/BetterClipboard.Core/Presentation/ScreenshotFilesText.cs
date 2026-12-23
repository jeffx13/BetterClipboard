using BetterClipboard.Core.Localization;

namespace BetterClipboard.Core.Presentation;

/// <summary>What the user hears about the screenshot files that go to the Recycle Bin with their items.</summary>
public static class ScreenshotFilesText
{
    public static string NotMoved(int files) =>
        UiText.Plural(files, $"{files:N0} screenshot file could not be moved to the Recycle Bin", $"{files:N0} screenshot files could not be moved to the Recycle Bin");

    /// <summary>The second half of the note after clearing.</summary>
    public static string Go(int files) =>
        UiText.Plural(files, $"{files:N0} screenshot file goes to the Recycle Bin", $"{files:N0} screenshot files go to the Recycle Bin");

    /// <summary>A sentence for the question before clearing; empty without such files.</summary>
    public static string WillMove(int files) => files <= 0
        ? string.Empty
        : UiText.Plural(files, $"{files:N0} screenshot file moves to the Recycle Bin.", $"{files:N0} screenshot files move to the Recycle Bin.");
}
