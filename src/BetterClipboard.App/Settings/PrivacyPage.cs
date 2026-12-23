using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Windows.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BetterClipboard.App.Settings;

public sealed partial class PrivacyPage : SettingsPage
{
    private const double ListHeight = 220;
    private static readonly TimeSpan TypingSettles = TimeSpan.FromMilliseconds(600);

    private readonly DispatcherQueueTimer typing;
    private readonly TextBox ignored = new() { AcceptsReturn = true, IsSpellCheckEnabled = false, Height = 150, TextWrapping = TextWrapping.NoWrap };
    private readonly StackPanel forgotten = new();
    private readonly ScrollViewer forgottenList;
    private readonly SettingsRow forgottenRow;
    private readonly Button allowAll;
    private readonly SettingsRow commandLine;
    private readonly Button addToPath;

    public PrivacyPage(AppController app)
        : base(app)
    {
        ScrollViewer.SetVerticalScrollBarVisibility(ignored, ScrollBarVisibility.Auto);
        typing = DispatcherQueue.CreateTimer();
        typing.Interval = TypingSettles;
        typing.IsRepeating = false;
        typing.Tick += (_, _) => UiCallbacks.Run(KeepIgnoredApps);
        ignored.LostFocus += (_, _) => KeepIgnoredApps();
        ignored.TextChanged += (_, _) =>
        {
            typing.Stop();
            typing.Start();
        };
        string ignoredTitle = UiText.Translate("Ignored apps");
        allowAll = Button(UiText.Translate("Allow all again"), AllowAllAsync);
        string forgottenTitle = UiText.Translate("Forgotten forever");
        forgottenList = new ScrollViewer { Content = forgotten, MaxHeight = ListHeight };
        forgottenRow = new SettingsRow(forgottenTitle, null, allowAll).With(forgottenList, forgottenTitle);
        addToPath = Button(UiText.Translate("Add to PATH"), AddToPathAsync);
        commandLine = Switch(UiText.Translate("Command line (bclip)"), null, s => s.EnableCommandLine, (s, on) => s with { EnableCommandLine = on });
        Intro(UiText.Translate("Your history is encrypted. Only your Windows account on this PC can read it."));
        Group(
            null,
            new SettingsRow(ignoredTitle, UiText.Translate("Nothing copied in these programs is recorded. One program per line, such as keepass.")).With(ignored, ignoredTitle),
            forgottenRow);
        Group(UiText.Translate("Scripts and AI assistants"), commandLine, new SettingsRow(UiText.Translate("Find bclip from every terminal"), null, addToPath));
    }

    public override void Refresh()
    {
        base.Refresh();
        if (ignored.FocusState == FocusState.Unfocused)
        {
            ignored.Text = string.Join("\r", Current.IgnoredApps);
        }

        commandLine.Note = Current.EnableCommandLine && App.CommandLineProblem is { } problem
            ? problem
            : UiText.Translate("They can search, read and change your history with it. So can any other program you run.");
        Run(ShowForgottenAsync);
        Run(ShowPathAsync);
    }

    public override void Leave()
    {
        typing.Stop();
        KeepIgnoredApps();
        base.Leave();
    }

    private void KeepIgnoredApps()
    {
        string[] names = ignored.Text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (!names.SequenceEqual(Current.IgnoredApps))
        {
            App.Settings.Update(s => s with { IgnoredApps = names });
        }
    }

    private async Task ShowForgottenAsync()
    {
        var items = await App.History.GetForgottenAsync();
        var now = DateTimeOffset.UtcNow;
        forgottenRow.Note = items.Count == 0
            ? UiText.Translate("Nothing. To add something, right-click it in the panel and choose Forget forever.")
            : UiText.Plural(items.Count, $"{items.Count:N0} item is never recorded.", $"{items.Count:N0} items are never recorded.");
        allowAll.Visibility = items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        forgottenList.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Fill(forgotten, items.Select(item => new SettingsRow(
            ForgottenText.Title(item), ForgottenText.Details(item, now), Button(UiText.Translate("Allow again"), () => AllowAsync(item)))
        {
            Padding = new Thickness(0, 6, 12, 6),
            BorderBrush = null,
        }));
    }

    private async Task AllowAsync(ForgottenItem item)
    {
        await App.History.AllowAgainAsync(item.Id);
        await ShowForgottenAsync();
    }

    private async Task AllowAllAsync()
    {
        if (await AskAsync(UiText.Translate("Allow all again?"), UiText.Translate("Everything you had BetterClipboard forget is recorded again when it is copied."), UiText.Translate("Allow all again")))
        {
            await App.History.AllowAllAgainAsync();
            await ShowForgottenAsync();
        }
    }

    private async Task ShowPathAsync()
    {
        bool isThere = await Task.Run(() => UserPath.Contains(AppController.CommandLineFolder));
        addToPath.IsEnabled = !isThere;
        addToPath.Content = isThere ? UiText.Translate("On your PATH") : UiText.Translate("Add to PATH");
    }

    private async Task AddToPathAsync()
    {
        await AppController.AddCommandLineToPathAsync();
        await ShowPathAsync();
    }
}
