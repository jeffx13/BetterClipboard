using BetterClipboard.Core.Localization;

namespace BetterClipboard.Core.Content;

public enum PictureTextOutcome
{
    Text,
    NothingFound,
    NoLanguage,
    Failed,
}

public sealed record PictureTextResult(PictureTextOutcome Outcome, string Text = "")
{
    public static PictureTextResult NothingFound { get; } = new(PictureTextOutcome.NothingFound);

    public static PictureTextResult NoLanguage { get; } = new(PictureTextOutcome.NoLanguage);

    public static PictureTextResult Failed { get; } = new(PictureTextOutcome.Failed);

    public bool HasText => Outcome == PictureTextOutcome.Text;

    public static PictureTextResult FromText(string text) =>
        text.Length == 0 ? NothingFound : new PictureTextResult(PictureTextOutcome.Text, text);

    public static string ReadingMessage() => UiText.Translate("Reading the text in this picture…");

    public string? Problem() => Outcome switch
    {
        PictureTextOutcome.NothingFound => UiText.Translate("No text was found in this picture."),
        PictureTextOutcome.NoLanguage => UiText.Translate("Windows has no text recognition for the needed languages. Add them in Settings › Time & language › Language & region."),
        PictureTextOutcome.Failed => UiText.Translate("Reading the text in this picture failed."),
        _ => null,
    };
}
