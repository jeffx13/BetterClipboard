using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BetterClipboard.App.Settings;

/// <summary>A page of Settings: groups of rows that show the settings as they are and change them at once.</summary>
public abstract partial class SettingsPage(AppController app) : StackPanel
{
    private readonly List<Action> refreshers = [];
    private readonly TaskCompletionSource left = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool refreshing;
    private bool asking;

    protected AppController App { get; } = app;

    protected AppSettings Current => App.Settings.Current;

    /// <summary>Shows the settings as they are now.</summary>
    public virtual void Refresh()
    {
        refreshing = true;
        try
        {
            foreach (var refresh in refreshers)
            {
                refresh();
            }
        }
        finally
        {
            refreshing = false;
        }
    }

    /// <summary>The page goes, by itself or with the window: what was typed into it is kept, and an open dialog gets no answer.</summary>
    public virtual void Leave() => left.TrySetResult();

    protected StackPanel Group(string? title, params SettingsRow[] rows)
    {
        if (title is not null)
        {
            Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["GroupTitleStyle"] });
        }

        var list = new StackPanel();
        Fill(list, rows);
        Children.Add(new Border { Style = (Style)Application.Current.Resources["CardStyle"], Child = list });
        return list;
    }

    /// <summary>Shows other rows in a group. Whoever is in it with the keyboard stays at the same place.</summary>
    protected static void Fill(StackPanel group, IEnumerable<SettingsRow> rows)
    {
        var focused = group.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
        var state = focused?.FocusState ?? FocusState.Unfocused;
        int place = group.Children.TakeWhile(row => !IsWithin(focused, row)).Count();
        bool wasInside = place < group.Children.Count;
        group.Children.Clear();
        foreach (var row in rows)
        {
            row.BorderThickness = new Thickness(0, group.Children.Count == 0 ? 0 : 1, 0, 0);
            group.Children.Add(row);
        }

        if (wasInside)
        {
            group.UpdateLayout();
            int start = Math.Min(place, group.Children.Count - 1);
            var next = group.Children.Skip(start).Concat(group.Children.Take(start).Reverse()).Select(FocusManager.FindFirstFocusableElement).OfType<Control>().FirstOrDefault();
            next?.Focus(state);
        }
    }

    private static bool IsWithin(DependencyObject? element, UIElement parent)
    {
        while (element is not null && element != parent)
        {
            element = VisualTreeHelper.GetParent(element);
        }

        return element is not null;
    }

    /// <summary>A line of text above the groups.</summary>
    protected void Intro(string text) =>
        Children.Add(new TextBlock { Text = text, Style = (Style)Application.Current.Resources["NoteTextStyle"], FontSize = 13, Margin = new Thickness(2, 0, 0, 10) });

    protected SettingsRow Switch(string title, string? note, Func<AppSettings, bool> get, Func<AppSettings, bool, AppSettings> set) =>
        Switch(title, note, () => get(Current), on => App.Settings.Update(s => set(s, on)));

    protected SettingsRow Switch(string title, string? note, Func<bool> get, Action<bool> set)
    {
        var toggle = new ToggleSwitch { Style = (Style)Application.Current.Resources["SwitchStyle"] };
        toggle.Toggled += (_, _) =>
        {
            if (!refreshing)
            {
                set(toggle.IsOn);
            }
        };
        refreshers.Add(() => toggle.IsOn = get());
        return new SettingsRow(title, note, toggle);
    }

    /// <param name="mayChange">Asked before a choice is applied; without its yes the former one comes back.</param>
    protected SettingsRow Choice<T>(
        string title,
        string? note,
        IReadOnlyList<T> values,
        Func<T, string> nameOf,
        Func<AppSettings, T> get,
        Func<AppSettings, T, AppSettings> set,
        Func<T, Task<bool>>? mayChange = null)
    {
        var box = new ComboBox { MinWidth = 150 };
        List<T> shown = [];
        refreshers.Add(() =>
        {
            var now = get(Current);
            List<T> wanted = values.Contains(now) ? [.. values] : [now, .. values];
            if (!wanted.SequenceEqual(shown))
            {
                shown = wanted;
                box.ItemsSource = shown.Select(nameOf).ToList();
            }

            box.SelectedIndex = shown.IndexOf(now);
        });
        box.SelectionChanged += (_, _) =>
        {
            if (!refreshing && box.SelectedIndex >= 0)
            {
                Run(() => ChooseAsync(shown[box.SelectedIndex]));
            }
        };
        return new SettingsRow(title, note, box);

        async Task ChooseAsync(T value)
        {
            if (mayChange is null || await mayChange(value))
            {
                App.Settings.Update(s => set(s, value));
            }
            else
            {
                Refresh();
            }
        }
    }

    protected Button Button(string text, Func<Task> act)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => Run(act);
        return button;
    }

    /// <summary>Starts what a control does. A failure is told to the user.</summary>
    protected void Run(Func<Task> act)
    {
        _ = RunAsync();

        async Task RunAsync()
        {
            try
            {
                await act();
            }
            catch (Exception ex)
            {
                AppLog.Error("An action in Settings failed.", ex);
                await TellAsync(UiText.Translate("That did not work"), ex.Message);
            }
        }
    }

    protected Task TellAsync(string title, string text) => ShowAsync(new ContentDialog
    {
        Title = title,
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
        CloseButtonText = UiText.Translate("Close"),
    });

    /// <returns>Whether the user said yes.</returns>
    protected async Task<bool> AskAsync(string title, object content, string yes) => await ShowAsync(new ContentDialog
    {
        Title = title,
        Content = content is string text ? new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } : content,
        PrimaryButtonText = yes,
        CloseButtonText = UiText.Translate("Cancel"),
        DefaultButton = ContentDialogButton.Close,
    }) == ContentDialogResult.Primary;

    /// <summary>One dialog at a time: WinUI refuses a second one with an error.</summary>
    protected async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        if (asking || XamlRoot is null || left.Task.IsCompleted)
        {
            return ContentDialogResult.None;
        }

        asking = true;
        try
        {
            dialog.XamlRoot = XamlRoot;
            dialog.RequestedTheme = ActualTheme;
            dialog.FlowDirection = FlowDirection;

            // WinUI never ends a dialog whose window is closed, and a shortcut's recorder would keep its keyboard hook.
            var answer = dialog.ShowAsync().AsTask();
            if (await Task.WhenAny(answer, left.Task) == answer)
            {
                return await answer;
            }

            dialog.Hide();
            return ContentDialogResult.None;
        }
        finally
        {
            asking = false;
        }
    }
}
