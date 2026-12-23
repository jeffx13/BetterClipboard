using BetterClipboard.App.Panel;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Storage;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BetterClipboard.App.Viewer;

/// <summary>Finding a text inside the shown one, from hit to hit.</summary>
public sealed partial class ViewerView
{
    private const int LongestSearch = 200;

    /// <summary>The last search; without hits when it was no regular expression.</summary>
    private (string Text, string Typed, SearchOptions Options, IReadOnlyList<TextSpan>? Hits) found = (string.Empty, string.Empty, SearchOptions.None, []);
    private SearchOptions options;
    private int findRound;

    private bool IsFinding => FindBar.Visibility == Visibility.Visible;

    /// <summary>The next item starts with the panel's search again.</summary>
    internal void ForgetSearch() => FindBar.Visibility = Visibility.Collapsed;

    /// <summary>Goes on with the search that is open here, or with the panel's if the text has it.</summary>
    private async Task CarrySearchAsync(PanelQuery searched)
    {
        options = searched.Options;
        bool goesOn = IsFinding;
        if (!goesOn)
        {
            FindBox.Text = searched.Search;
        }

        await FindAsync(0, go: !IsWriting);
        if (!goesOn && found.Hits is { Count: > 0 })
        {
            FindBar.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Whether the caret stands where someone writes, and has to stay there.</summary>
    private bool IsWriting => editing && Box.SelectionStart > 0;

    private void OpenFind()
    {
        var (text, start, end) = Selection();
        if (end - start is > 0 and <= LongestSearch && !IsHit(start, end) && !text.AsSpan(start, end - start).ContainsAny('\r', '\n', '\v'))
        {
            FindBox.Text = text[start..end];
        }

        FindBar.Visibility = Visibility.Visible;
        window.GrowToFit();
        FindBox.Focus(FocusState.Programmatic);
        FindBox.SelectAll();
        _ = FindAsync(0);
    }

    private void CloseFind()
    {
        FindBar.Visibility = Visibility.Collapsed;
        FocusContent();
    }

    /// <summary>The text changed, or the way it is drawn.</summary>
    private void FindAgain(bool typed = false)
    {
        if (IsFinding)
        {
            _ = FindAsync(0, go: !typed && !IsWriting);
        }
    }

    /// <param name="direction">1 for the next hit, -1 for the previous one, 0 for the first one from the caret on.</param>
    /// <param name="go">Selects the hit; otherwise it is only counted.</param>
    private async Task FindAsync(int direction, bool go = true)
    {
        int round = ++findRound;
        string typed = FindBox.Text;
        var (text, start, end) = Selection();
        if ((found.Text, found.Typed, found.Options) != (text, typed, options))
        {
            IReadOnlyList<TextSpan>? hits;
            try
            {
                var chosen = options;
                hits = await Task.Run(() => TextFinder.Create(typed, chosen)?.FindIn(text) ?? []);
            }
            catch (SearchPatternException)
            {
                hits = null;
            }

            if (round != findRound)
            {
                return;
            }

            found = (text, typed, options, hits);
        }

        int index = TextFinder.Step(found.Hits ?? [], start, end, direction);
        FindCount.Text = found.Hits is not { } all ? UiText.Translate("This is not a regular expression")
            : string.IsNullOrWhiteSpace(typed) ? string.Empty
            : index < 0 ? UiText.Translate("No results")
            : UiText.Format($"{index + 1:N0} of {all.Count:N0}");
        PreviousHitButton.IsEnabled = NextHitButton.IsEnabled = index >= 0;
        if (go && (index >= 0 || !string.IsNullOrWhiteSpace(typed)))
        {
            Select(index >= 0 ? found.Hits![index] : new TextSpan(start, 0));
        }
    }

    private void Select(TextSpan hit)
    {
        Control box = rich is { IsLoaded: true } ? rich : Box;
        box.SelectAndShow(hit.Start, hit.Length);
    }

    private (string Text, int Start, int End) Selection()
    {
        if (rich is not { IsLoaded: true } box)
        {
            return (Box.Text, Box.SelectionStart, Box.SelectionStart + Box.SelectionLength);
        }

        box.Document.GetText(TextGetOptions.None, out string text);
        return (text, Math.Min(box.Document.Selection.StartPosition, text.Length), Math.Min(box.Document.Selection.EndPosition, text.Length));
    }

    private bool IsHit(int start, int end) => found.Hits?.Contains(new TextSpan(start, end - start)) == true;

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsFinding)
        {
            _ = FindAsync(0);
        }
    }

    private void PreviousHitButton_Click(object sender, RoutedEventArgs e) => _ = FindAsync(-1);

    private void NextHitButton_Click(object sender, RoutedEventArgs e) => _ = FindAsync(1);

    private void CloseFindButton_Click(object sender, RoutedEventArgs e) => CloseFind();
}
