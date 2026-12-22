using BetterClipboard.Core.Localization;
using Microsoft.UI.Xaml.Controls;

namespace BetterClipboard.App.Settings;

public sealed partial class AboutPage : SettingsPage
{
    private const string ProjectAddress = "https://github.com/jeffx13/BetterClipboard";

    public AboutPage(AppController app)
        : base(app)
    {
        Group(
            null,
            new SettingsRow("BetterClipboard", UiText.Format($"Version {AppController.Version}"), Open(UiText.Translate("Project page"), ProjectAddress)),
            new SettingsRow(
                UiText.Translate("Licenses"),
                UiText.Translate("BetterClipboard was made by Eli Belash and is under the MIT license."),
                Open(UiText.Translate("Open"), Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md"))),
            new SettingsRow(UiText.Translate("Data folder"), app.Paths.DataDirectory, Button(UiText.Translate("Open"), () =>
            {
                app.OpenDataFolder();
                return Task.CompletedTask;
            })),
            new SettingsRow(UiText.Translate("Exit BetterClipboard"), UiText.Translate("Nothing is recorded until you start it again."), Button(UiText.Translate("Exit"), app.ExitAsync)));
    }

    private Button Open(string name, string target) => Button(name, async () =>
    {
        if (await AppController.OpenAsync(target) is { } problem)
        {
            await TellAsync(name, problem);
        }
    });
}
