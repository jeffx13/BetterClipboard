using BetterClipboard.Core.Integrations;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Shells;

namespace BetterClipboard.Core.Presentation;

/// <summary>
/// The names the app itself gives to places a copy came from. The history keeps them in English, because the tabs and the ignored
/// apps find items by them; only what is shown is translated.
/// </summary>
public static class SourceNames
{
    public static string Display(string? name) => name switch
    {
        null => string.Empty,
        ShellSources.CmdName => UiText.Translate("Command Prompt"),
        WindowsScreenshots.SnippingToolName => UiText.Translate("Snipping Tool"),
        WindowsScreenshots.FolderSourceName => UiText.Translate("Screenshots folder"),
        PsReadLineHistory.VsCodeHostName => UiText.Translate("PowerShell in VS Code"),
        _ => name,
    };
}
