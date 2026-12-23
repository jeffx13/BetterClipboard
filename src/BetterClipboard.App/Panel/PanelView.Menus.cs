using BetterClipboard.Core.Content;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace BetterClipboard.App.Panel;

/// <summary>The panel's menus, and the small boxes that ask for something.</summary>
public sealed partial class PanelView
{
    private const double BoxWidth = 280;

    /// <summary>A box's padding, its border and the gap to its item.</summary>
    private const double BoxFrame = 38;

    internal void ShowItemMenu(PanelItem item, FrameworkElement target, Point? position)
    {
        if (!item.IsMarked)
        {
            List.Select(item);
        }

        var menu = new MenuFlyout();
        if (List.HasSeveralSelected)
        {
            FillForSeveral(menu.Items);
        }
        else
        {
            FillFor(menu.Items, item);
        }

        Open(menu, target, position);
    }

    private void FillForSeveral(IList<MenuFlyoutItemBase> menu)
    {
        var items = List.Chosen;
        bool allPinned = items.All(item => item.Entry.IsPinned);
        Add(menu, UiText.Translate("Paste"), "\uE77F", () => _ = PasteTogetherAsync(items, tidy: false, paste: true), Keys(PanelShortcuts.Paste));
        Add(menu, UiText.Translate("Tidy"), TidyGlyph, () => _ = PasteTogetherAsync(items, tidy: true, paste: true), Keys(PanelShortcuts.Tidy));
        Add(menu, UiText.Translate("Copy only"), "\uE8C8", () => _ = PasteTogetherAsync(items, tidy: false, paste: false), Keys(PanelShortcuts.CopyOnly));
        Add(menu, UiText.Translate("Copy tidy"), "\uE8C8", () => _ = PasteTogetherAsync(items, tidy: true, paste: false), Keys(PanelShortcuts.CopyTidy));
        menu.Add(new MenuFlyoutSeparator());
        Add(menu, allPinned ? UiText.Translate("Unpin") : UiText.Translate("Pin"), allPinned ? "\uE77A" : PinGlyph, () => SetPinned(items, !allPinned), Keys(PanelShortcuts.Pin));
        menu.Add(GroupsOf(items));
        menu.Add(new MenuFlyoutSeparator());
        Add(menu, DeleteName([.. items]), DeleteGlyph([.. items]), () => _ = DeleteAsync(items), Keys(PanelShortcuts.Delete));
    }

    /// <summary>All of it acts on the item itself: another one may be selected by the time the user has chosen.</summary>
    private void FillFor(IList<MenuFlyoutItemBase> menu, PanelItem item)
    {
        var file = item.Outside as OpenedFile;
        Add(
            menu,
            file is null ? UiText.Translate("Paste") : file.Pick.IsFolder ? UiText.Translate("Paste the folder") : UiText.Translate("Paste the file"),
            "\uE77F",
            () => _ = PasteAsync(item, plainText: false),
            Keys(PanelShortcuts.Paste));
        if (item.Kind == ClipKind.Files || item.Entry.HasRichFormats)
        {
            Add(
                menu,
                file is not null ? UiText.Translate("Paste the path as text") : item.Kind == ClipKind.Files ? UiText.Translate("Paste paths as text") : UiText.Translate("Paste as plain text"),
                "\uE8D2",
                () => _ = PasteAsync(item, plainText: true),
                IfPastes($"Shift+{Keys(PanelShortcuts.Paste)}"));
        }

        if (item.IsText || item.Kind == ClipKind.Color)
        {
            menu.Add(PasteAs(item));
        }
        else if (item.Kind == ClipKind.Image)
        {
            Add(menu, UiText.Translate("Paste text"), TextGlyph, () => _ = PasteTextOfPictureAsync(item, tidy: true, paste: true), Keys(PanelShortcuts.Tidy));
        }

        Add(menu, UiText.Translate("Copy only"), "\uE8C8", () => _ = PasteAsync(item, plainText: false, paste: false), Keys(PanelShortcuts.CopyOnly));
        if (item.IsText)
        {
            Add(menu, UiText.Translate("Copy tidy"), "\uE8C8", () => _ = TransformAsync(item, TextTransform.Tidy, paste: false), Keys(PanelShortcuts.CopyTidy));
        }
        else if (item.Kind == ClipKind.Image)
        {
            Add(menu, UiText.Translate("Copy text"), TextGlyph, () => _ = PasteTextOfPictureAsync(item, tidy: true, paste: false), Keys(PanelShortcuts.CopyTidy));
            Add(menu, UiText.Translate("Copy text as read"), TextGlyph, () => _ = PasteTextOfPictureAsync(item, tidy: false, paste: false));
        }

        menu.Add(new MenuFlyoutSeparator());
        if (CanView(item))
        {
            Add(menu, UiText.Translate("View"), "\uE7B3", () => window.OpenViewer(item, edit: false), Keys(PanelShortcuts.View));
        }

        if (Core.Editing.ClipEdits.CanEdit(item.Entry))
        {
            Add(menu, UiText.Translate("Edit"), "\uE70F", () => window.OpenViewer(item, edit: true), Keys(PanelShortcuts.Edit));
        }

        Add(menu, UiText.Translate("Float on screen"), "\uE8A7", () => _ = FloatAsync(item), Keys(PanelShortcuts.Float));
        Add(menu, UiText.Translate("Title…"), "\uE8AC", () => AskForTitle(item), Keys(PanelShortcuts.Title));
        bool pinned = item.Entry.IsPinned;
        Add(menu, pinned ? UiText.Translate("Unpin") : UiText.Translate("Pin"), pinned ? "\uE77A" : PinGlyph, () => SetPinned([item], !pinned), Keys(PanelShortcuts.Pin));
        menu.Add(GroupsOf([item]));
        AddOpeners(menu, item);
        menu.Add(new MenuFlyoutSeparator());
        if (group is { } shown && FindGroup(shown) is { } open && item.Entry.GroupIds.Contains(shown))
        {
            Add(menu, UiText.Format($"Remove from {open.Name}"), "\uE738", () => _ = SetInGroupAsync([item], open, member: false));
        }

        Add(menu, DeleteName(item), DeleteGlyph(item), () => _ = DeleteAsync([item]), Keys(PanelShortcuts.Delete));
        Add(menu, UiText.Translate("Forget forever…"), "\uE733", () => AskToForget(item));
    }

    private MenuFlyoutSubItem PasteAs(PanelItem item)
    {
        var menu = new MenuFlyoutSubItem { Text = UiText.Translate("Paste as"), Icon = new FontIcon { Glyph = "\uE77F" } };
        if (item.Kind == ClipKind.Color && ColorLiteral.TryParse(item.Entry.Preview, out var color))
        {
            foreach (var (name, text) in ColorLiteral.Notations(color))
            {
                Add(menu.Items, name, null, () => _ = PasteColorAsync(item, text), text);
            }

            return menu;
        }

        Transform(UiText.Translate("Tidy"), TextTransform.Tidy, Keys(PanelShortcuts.Tidy));
        Transform(UiText.Translate("Trim"), TextTransform.Trim);
        Transform(UiText.Translate("UPPERCASE"), TextTransform.UpperCase);
        Transform(UiText.Translate("lowercase"), TextTransform.LowerCase);
        Transform(UiText.Translate("Title Case"), TextTransform.TitleCase);
        Transform(UiText.Translate("Join lines"), TextTransform.JoinLines);
        Transform(UiText.Translate("Pretty-print JSON"), TextTransform.PrettyJson);
        Transform(UiText.Translate("Decode URL"), TextTransform.DecodeUrl);
        return menu;

        void Transform(string name, TextTransform transform, string? keys = null) =>
            Add(menu.Items, name, null, () => _ = TransformAsync(item, transform, paste: true), keys);
    }

    /// <summary>What opens an item elsewhere: a link, files, a command, a picture's file.</summary>
    private void AddOpeners(IList<MenuFlyoutItemBase> menu, PanelItem item)
    {
        int before = menu.Count;
        menu.Add(new MenuFlyoutSeparator());
        if (item.Kind == ClipKind.Link && LinkDetector.TryGetLink(item.Entry.Preview, out var link))
        {
            Add(menu, UiText.Translate("Open link"), "\uE8A7", () => _ = OpenAsync(link!.AbsoluteUri));
        }

        if (item.Kind == ClipKind.Files)
        {
            if (item.Outside is OpenedFile file)
            {
                Add(menu, UiText.Translate("Open"), "\uE8E5", () => _ = OpenAsync(file.Pick.FullPath));
            }

            Add(menu, UiText.Translate("Show in Explorer"), "\uE8B7", () => _ = WithPathAsync(item, ShowInExplorerAsync));
            if (app.HasTab(ClipFilter.Everything))
            {
                Add(menu, UiText.Translate("Show in Everything"), "\uE721", () => _ = WithPathAsync(item, ShowInEverythingAsync));
            }
        }

        if (item.Outside is null && item.Entry.HasRunHistory)
        {
            Add(menu, UiText.Translate("Run"), "\uE768", () => _ = RunCommandAsync(item, asAdministrator: false), IfPastes("Ctrl+Enter"));
            _ = DisableUnlessElevatableAsync(item, Add(menu, UiText.Translate("Run as administrator"), "\uE7EF", () => _ = RunCommandAsync(item, asAdministrator: true), IfPastes("Ctrl+Shift+Enter")));
        }

        if (item.Kind == ClipKind.Image)
        {
            menu.Add(PictureFile(item));
        }

        if (menu.Count == before + 1)
        {
            menu.RemoveAt(before);
        }
    }

    private async Task DisableUnlessElevatableAsync(PanelItem item, MenuFlyoutItem entry)
    {
        if (await TextOfAsync(item) is { } command)
        {
            entry.IsEnabled = await Task.Run(() => RunCommandLauncher.CanRunAsAdministrator(command)) != false;
        }
    }

    /// <summary>The picture as a file: its own while that exists, otherwise a copy in the temporary folder.</summary>
    private MenuFlyoutSubItem PictureFile(PanelItem item)
    {
        var menu = new MenuFlyoutSubItem { Text = UiText.Translate("As a file"), Icon = new FontIcon { Glyph = "\uE8A5" } };
        bool original = item.Entry.File is { } known && FileOnDisk.Check(known.Path) != FilePresence.Missing;
        if (item.Entry.File is { } file)
        {
            var label = Add(menu.Items, SourceFileText.MenuLabel(file, original, DateTimeOffset.UtcNow), null, () => { });
            label.IsEnabled = false;
            AutomationProperties.SetName(label, label.Text.Replace('\n', ' '));
        }

        Action(UiText.Translate("Copy path"), "\uE62F", async path => Report(await app.CopyAsync(Core.Editing.ClipEdits.TextFormats(path)), copied: true));
        Action(UiText.Translate("Copy image as a file"), "\uE8A5", async path => Report(await app.CopyAsync(ReplayFormats.ForFiles([path], plainTextOnly: false)), copied: true));
        Action(UiText.Translate("Open file"), "\uE8E5", OpenAsync);
        Action(UiText.Translate("Open folder"), "\uE838", ShowInExplorerAsync);
        return menu;

        void Action(string name, string glyph, Func<string, Task> act) => Add(menu.Items, name, glyph, () => _ = WithPictureFileAsync(item, original, act));
    }

    private MenuFlyoutSubItem GroupsOf(IReadOnlyList<PanelItem> items)
    {
        var menu = new MenuFlyoutSubItem { Text = UiText.Translate("Groups"), Icon = new FontIcon { Glyph = "\uE8EC" } };
        FillGroups(menu.Items, items);
        return menu;
    }

    private void FillGroups(IList<MenuFlyoutItemBase> menu, IReadOnlyList<PanelItem> items)
    {
        foreach (var known in groups)
        {
            var toggle = new ToggleMenuFlyoutItem { Text = known.Name, Icon = new FontIcon { Glyph = known.Glyph }, IsChecked = items.All(item => item.Entry.GroupIds.Contains(known.Id)) };
            toggle.Click += (_, _) => _ = SetInGroupAsync(items, known, toggle.IsChecked);
            menu.Add(toggle);
        }

        AddSeparator(menu);
        Add(menu, UiText.Translate("New group…"), "\uE710", () => AskForGroup(existing: null, items));
    }

    private void ShowGroupsMenu(PanelItem item)
    {
        var menu = new MenuFlyout();
        FillGroups(menu.Items, List.HasSeveralSelected ? List.Chosen : [item]);
        Open(menu, ContainerOf(item), new Point(24, 24));
    }

    // The top of the panel

    private void MoreButton_Click(object sender, RoutedEventArgs e) => ShowMoreMenu();

    private void ShowMoreMenu()
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        foreach (var filter in ExistingTabs().Where(filter => !Tabs.Children.Cast<ToggleButton>().Any(button => button.Tag.Equals(filter) && Tabs.Shows(button))))
        {
            Add(menu.Items, TabName(filter), null, () => ShowTab(filter));
        }

        AddSeparator(menu.Items);
        var groupMenu = new MenuFlyoutSubItem { Text = UiText.Translate("Groups"), Icon = new FontIcon { Glyph = "\uE8EC" } };
        foreach (var known in groups)
        {
            var toggle = new ToggleMenuFlyoutItem { Text = known.Name, Icon = new FontIcon { Glyph = known.Glyph }, IsChecked = group == known.Id };
            toggle.Click += (_, _) => ShowGroup(known.Id);
            groupMenu.Items.Add(toggle);
        }

        AddSeparator(groupMenu.Items);
        Add(groupMenu.Items, UiText.Translate("New group…"), "\uE710", () => AskForGroup(existing: null, []));
        AddGroupActions(groupMenu.Items);
        menu.Items.Add(groupMenu);

        var tabMenu = new MenuFlyoutSubItem { Text = UiText.Translate("Tabs"), Icon = new FontIcon { Glyph = "\uE71D" } };
        foreach (var filter in ExistingTabs().Where(filter => filter != ClipFilter.All))
        {
            var toggle = new ToggleMenuFlyoutItem { Text = TabName(filter), IsChecked = !IsHidden(filter) };
            toggle.Click += (_, _) => SetHidden(filter, !toggle.IsChecked);
            tabMenu.Items.Add(toggle);
        }

        menu.Items.Add(tabMenu);
        menu.Items.Add(new MenuFlyoutSeparator());
        bool paused = Current.IsCapturePaused;
        Add(menu.Items, paused ? UiText.Translate("Resume recording") : UiText.Translate("Pause recording"), paused ? "\uE768" : PauseSign, app.TogglePause, Keys(PanelShortcuts.PauseRecording));
        Add(menu.Items, UiText.Translate("Clear history"), "\uE74D", () => _ = ClearHistoryAsync(), Keys(PanelShortcuts.ClearHistory));
        Track(menu);
        menu.ShowAt(MoreButton);
    }

    private void ShowSearchOptions()
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        Option(UiText.Translate("Match case"), PanelShortcuts.MatchCase, Current.SearchMatchCase);
        Option(UiText.Translate("Match whole word"), PanelShortcuts.WholeWord, Current.SearchWholeWord);
        Option(UiText.Translate("Use regular expression"), PanelShortcuts.Regex, Current.SearchUseRegex && !Current.SearchFuzzy);
        Option(UiText.Translate("Fuzzy search"), PanelShortcuts.Fuzzy, Current.SearchFuzzy);
        Option(UiText.Translate("Search Chinese by pinyin"), PanelShortcuts.Pinyin, Current.SearchPinyin);
        Track(menu);
        menu.ShowAt(SearchOptionsButton);

        void Option(string name, string action, bool on)
        {
            var toggle = new ToggleMenuFlyoutItem { Text = name, IsChecked = on, KeyboardAcceleratorTextOverride = Keys(action) };
            toggle.Click += (_, _) => Run(action, key: 0, HotkeyModifiers.None, repeat: false);
            menu.Items.Add(toggle);
        }
    }

    private void Tab_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var button = (ToggleButton)sender;
        e.Handled = true;
        var menu = new MenuFlyout();
        if (button.Tag is ClipFilter filter && filter != ClipFilter.All)
        {
            Add(menu.Items, UiText.Translate("Move left"), "\uE72B", () => MoveTab(filter, toRight: false)).IsEnabled = CanMoveTab(filter, toRight: false);
            Add(menu.Items, UiText.Translate("Move right"), "\uE72A", () => MoveTab(filter, toRight: true)).IsEnabled = CanMoveTab(filter, toRight: true);
            Add(menu.Items, UiText.Translate("Hide tab"), "\uED1A", () => SetHidden(filter, hidden: true));
        }
        else if (button.Tag is long)
        {
            AddGroupActions(menu.Items);
        }

        if (menu.Items.Count > 0)
        {
            Open(menu, button, e.GetPosition(button));
        }
    }

    private void AddGroupActions(IList<MenuFlyoutItemBase> menu)
    {
        if (group is { } id && FindGroup(id) is { } shown)
        {
            Add(menu, UiText.Translate("Edit group…"), "\uE8AC", () => AskForGroup(shown, []));
            Add(menu, UiText.Translate("Delete group…"), "\uE74D", () => AskToDeleteGroup(shown));
        }
    }

    private bool CanMoveTab(ClipFilter filter, bool toRight) =>
        TabArrangement.CanMove(TabArrangement.Arrange(TabNames, Current.TabOrder), filter.ToString(), toRight, name => IsListed(AppSettings.ParseTab(name)));

    private void MoveTab(ClipFilter filter, bool toRight)
    {
        var order = TabArrangement.Move(TabArrangement.Arrange(TabNames, Current.TabOrder), filter.ToString(), toRight, name => IsListed(AppSettings.ParseTab(name)));
        app.Settings.Update(s => s with { TabOrder = TabArrangement.ToStored(order, TabNames) });
        BuildTabs();
    }

    private void SetHidden(ClipFilter filter, bool hidden)
    {
        app.Settings.Update(s => s with { HiddenTabs = hidden ? [.. s.HiddenTabs.Append(filter.ToString()).Distinct()] : [.. s.HiddenTabs.Where(name => name != filter.ToString())] });
        if (hidden && tab == filter)
        {
            ShowTab(ClipFilter.All);
        }
        else
        {
            BuildTabs();
        }
    }

    // Questions

    private void AskForTitle(PanelItem item)
    {
        var box = NewTextBox(item.Entry.Title, CardTitles.MaxLength, UiText.Translate("Title"));
        Ask(
            ContainerOf(item),
            UiText.Translate("Title"),
            UiText.Translate("Shown above the item and found by the search. Leave it empty to remove it."),
            UiText.Translate("Save"),
            () => _ = SetTitleAsync(item, box.Text),
            box);
    }

    private void AskToForget(PanelItem item) => Ask(
        ContainerOf(item),
        UiText.Translate("Forget this forever?"),
        item.Outside is null
            ? UiText.Translate("It is deleted now, and BetterClipboard never records it again, whichever app copies it. You can allow it again in Settings › Privacy.")
            : UiText.Translate("It leaves this list, and BetterClipboard never records it again, whichever app copies it. The other app's own list is not changed. You can allow it again in Settings › Privacy."),
        UiText.Translate("Forget forever"),
        () => _ = ForgetAsync(item));

    private void AskToDeleteGroup(ClipGroup shown) => Ask(
        MoreButton,
        UiText.Format($"Delete “{shown.Name}”?"),
        shown.ItemCount == 0
            ? UiText.Translate("The group is empty.")
            : UiText.Translate("Its items stay in your history. Those in no other group are no longer kept like pinned items."),
        UiText.Translate("Delete group"),
        () => _ = app.History.DeleteGroupAsync(shown.Id));

    /// <summary>Asks for a group's name and icon. New groups take <paramref name="items"/> in.</summary>
    private void AskForGroup(ClipGroup? existing, IReadOnlyList<PanelItem> items)
    {
        var name = NewTextBox(existing?.Name, ClipGroup.MaxNameLength, UiText.Translate("Group name"));
        var icons = new GridView { Height = 168, Margin = new Thickness(-4, 0, -12, 0), SelectionMode = ListViewSelectionMode.Single };
        AutomationProperties.SetName(icons, UiText.Translate("Icon"));
        foreach (var icon in GroupIconCatalog.All)
        {
            string label = UiText.Translate(icon.Name);
            var choice = new GridViewItem { Width = 36, Height = 36, MinWidth = 0, MinHeight = 0, Margin = new Thickness(2), Tag = icon, Content = new FontIcon { Glyph = icon.Glyph, FontSize = 16 } };
            AutomationProperties.SetName(choice, label);
            ToolTipService.SetToolTip(choice, label);
            icons.Items.Add(choice);
            if (icon.Glyph == (existing?.Glyph ?? GroupIconCatalog.Default.Glyph))
            {
                icons.SelectedItem = choice;
            }
        }

        icons.Loaded += (_, _) => icons.ScrollIntoView(icons.SelectedItem);
        Ask(
            items is [var first, ..] ? ContainerOf(first) : MoreButton,
            existing is null ? UiText.Translate("New group") : UiText.Translate("Edit group"),
            note: null,
            UiText.Translate("Save"),
            () => _ = SaveGroupAsync(existing, name.Text.Trim(), (icons.SelectedItem as GridViewItem)?.Tag as GroupIcon, items),
            name,
            icons);
    }

    private async Task SaveGroupAsync(ClipGroup? existing, string name, GroupIcon? icon, IReadOnlyList<PanelItem> items)
    {
        string glyph = icon?.Glyph ?? existing?.Glyph ?? GroupIconCatalog.Default.Glyph;
        name = name.Length > 0 ? name : existing?.Name ?? UiText.Translate((icon ?? GroupIconCatalog.Default).Name);
        if (existing is not null)
        {
            await app.History.UpdateGroupAsync(existing.Id, name, glyph);
        }
        else
        {
            var created = await app.History.CreateGroupAsync(name, glyph);
            await SetInGroupAsync(items, created, member: true);
            if (items.Count == 0)
            {
                await LoadGroupsAsync();
                ShowGroup(created.Id);
            }
        }
    }

    private static TextBox NewTextBox(string? text, int maxLength, string name)
    {
        var box = new TextBox { Text = text ?? string.Empty, MaxLength = maxLength, PlaceholderText = name, IsSpellCheckEnabled = false };
        AutomationProperties.SetName(box, name);
        return box;
    }

    /// <summary>Opens a small box with a question and the one button that answers it.</summary>
    private void Ask(FrameworkElement anchor, string title, string? note, string button, Action answer, params Control[] inputs)
    {
        var confirm = new Button { Content = button, HorizontalAlignment = HorizontalAlignment.Right, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var content = new StackPanel { Width = BoxWidth, Spacing = 12 };
        content.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        if (note is not null)
        {
            content.Children.Add(new TextBlock { Text = note, Style = (Style)Application.Current.Resources["NoteTextStyle"], FontSize = 13 });
        }

        foreach (var input in inputs)
        {
            content.Children.Add(input);
        }

        content.Children.Add(confirm);
        var box = new Flyout { Placement = FlyoutPlacementMode.Bottom };
        confirm.Click += (_, _) => Finish();
        content.KeyDown += (_, e) =>
        {
            if (e is { Key: VirtualKey.Enter, OriginalSource: TextBox })
            {
                e.Handled = true;
                Finish();
            }
        };
        box.Opened += (_, _) =>
        {
            window.TakeKeyboard();
            var first = inputs.FirstOrDefault() ?? confirm;
            first.Focus(FocusState.Programmatic);
            (first as TextBox)?.SelectAll();
        };
        Track(box);

        // The menu this was chosen from is still closing.
        DispatcherQueue.TryEnqueueGuarded(() =>
        {
            // It has its real height only inside the window, and there only a canvas leaves the list as it is.
            var canvas = new Canvas { Children = { content } };
            Root.Children.Add(canvas);
            content.UpdateLayout();
            double height = content.ActualHeight + BoxFrame;
            Root.Children.Remove(canvas);
            canvas.Children.Clear();
            box.Content = content;
            box.ShowAt(anchor, new FlyoutShowOptions { Position = PlaceOver(anchor, height) });
        });

        void Finish()
        {
            box.Hide();
            answer();
        }
    }

    /// <summary>Where a box opens that has no room below its item or above it: over it, as Windows would cut the box off beside it.</summary>
    /// <returns>A point relative to the item; null for a box that fits beside it.</returns>
    private Point? PlaceOver(FrameworkElement item, double height)
    {
        double above = item.TransformToVisual(this).TransformPoint(default).Y;
        double below = ActualHeight - above - item.ActualHeight;
        return Math.Max(above, below) >= height ? null : new Point(item.ActualWidth / 2, (below > above ? Math.Max(0, ActualHeight - height) : 0) - above);
    }

    // Popups

    private static MenuFlyoutItem Add(IList<MenuFlyoutItemBase> menu, string name, string? glyph, Action act, string? keys = null)
    {
        var item = new MenuFlyoutItem { Text = name, Icon = glyph is null ? null : new FontIcon { Glyph = glyph } };
        if (!string.IsNullOrEmpty(keys))
        {
            item.KeyboardAcceleratorTextOverride = keys;
        }

        item.Click += (_, _) => act();
        menu.Add(item);
        return item;
    }

    private static void AddSeparator(IList<MenuFlyoutItemBase> menu)
    {
        if (menu.Count > 0)
        {
            menu.Add(new MenuFlyoutSeparator());
        }
    }

    private void Open(MenuFlyout menu, FrameworkElement target, Point? position)
    {
        Track(menu);

        // The Menu key and Shift+F10 also open the focused text box's own menu, which would close this one.
        SearchBox.ContextFlyout = null;
        menu.Closed += (_, _) => SearchBox.ClearValue(ContextFlyoutProperty);
        menu.ShowAt(target, new FlyoutShowOptions { Position = position });
    }

    private void Track(FlyoutBase popup)
    {
        popup.Opened += (_, _) =>
        {
            openPopups++;
            ShowTyped();
            NoteHeld(HotkeyModifiers.None);
        };
        popup.Closed += (_, _) =>
        {
            openPopups = Math.Max(0, openPopups - 1);
            IgnorePointerUntilItMoves();
            ShowTyped();
            FocusSearch();
            window.CheckWhetherLeft();
        };
    }
}
