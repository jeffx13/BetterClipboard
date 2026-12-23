using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace BetterClipboard.App.Settings;

/// <summary>One line of a settings page: a name, a note below it, and its controls at the end.</summary>
public sealed partial class SettingsRow : Grid
{
    private readonly TextBlock note = new() { Style = (Style)Application.Current.Resources["NoteTextStyle"] };
    private readonly StackPanel end = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

    public SettingsRow(string title, string? note, params FrameworkElement[] controls)
    {
        Style = (Style)Application.Current.Resources["RowStyle"];
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        texts.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        texts.Children.Add(this.note);
        Children.Add(texts);
        SetColumn(end, 1);
        Children.Add(end);
        foreach (var control in controls)
        {
            Announce(control, title);
            end.Children.Add(control);
        }

        Note = note;
    }

    public string? Note
    {
        get => note.Text;
        set
        {
            note.Text = value ?? string.Empty;
            note.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>The controls stay to be seen, but neither the mouse nor the keyboard reaches them.</summary>
    public void Disable()
    {
        foreach (var control in end.Children.OfType<Control>())
        {
            control.IsEnabled = false;
        }
    }

    /// <summary>Puts something that needs the whole width below the name.</summary>
    public SettingsRow With(FrameworkElement below, string title)
    {
        Announce(below, title);
        below.Margin = new Thickness(0, 10, 0, 2);
        SetRow(below, 1);
        SetColumnSpan(below, 2);
        Children.Add(below);
        return this;
    }

    /// <summary>A button is read out by its own text, every other control by the row's.</summary>
    private void Announce(FrameworkElement control, string title)
    {
        if (control is not Button { Content: string } && AutomationProperties.GetName(control).Length == 0)
        {
            AutomationProperties.SetName(control, title);
        }

        AutomationProperties.GetDescribedBy(control).Add(note);
    }
}
