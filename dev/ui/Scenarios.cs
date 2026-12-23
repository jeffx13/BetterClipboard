using System.Diagnostics;
using System.Reflection;
using System.Text;
using BetterClipboard.App.Panel;
using BetterClipboard.App.Settings;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Diagnostics;
using BetterClipboard.Windows.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;

namespace BetterClipboard.App.Dev;

internal static class Scenarios
{
    private const uint Right = 0x27;
    private const uint Up = 0x26;
    private const uint Down = 0x28;
    private const uint Home = 0x24;
    private const uint End = 0x23;
    private const uint Delete = 0x2E;
    private const uint Enter = 0x0D;
    private const uint Escape = 0x1B;
    private const uint MenuKey = 0x5D;
    private const uint F4 = 0x73;
    private const uint F5 = 0x74;
    private const uint F10 = 0x79;

    public static readonly Dictionary<string, Func<Harness, Task>> All = new()
    {
        ["panel"] = h => PanelAsync(h, ""),
        ["panel-light"] = h => PanelAsync(Light(h), "-light"),
        ["open"] = OpenAsync,
        ["deleting"] = DeletingAsync,
        ["clearing"] = ClearingAsync,
        ["pinning"] = PinningAsync,
        ["menus"] = MenusAsync,
        ["pasting"] = PastingAsync,
        ["keys"] = KeysAsync,
        ["converting"] = ConvertingAsync,
        ["searching"] = SearchingAsync,
        ["trouble"] = TroubleAsync,
        ["staying"] = StayingAsync,
        ["floating"] = FloatingAsync,
        ["beside-start"] = BesideStartAsync,
        ["closed-windows"] = ClosedWindowsAsync,
        ["reading"] = ReadingAsync,
        ["finding"] = FindingAsync,
        ["paging"] = PagingAsync,
        ["editing"] = EditingAsync,
        ["limits"] = LimitsAsync,
        ["remembering"] = RememberingAsync,
        ["boxes"] = h => BoxesAsync(h, ""),
        ["boxes-light"] = h => BoxesAsync(Light(h), "-light"),
        ["boxes-he"] = h => BoxesAsync(In("he", h), "-he"),
        ["boxes-ru"] = h => BoxesAsync(In("ru", h), "-ru"),
        ["empty"] = EmptyAsync,
        ["bclip"] = BclipAsync,
        ["edges"] = EdgesAsync,
        ["long"] = LongAsync,
        ["viewer"] = h => ViewerAsync(h, ""),
        ["viewer-light"] = h => ViewerAsync(Light(h), "-light"),
        ["settings"] = h => SettingsAsync(h, ""),
        ["settings-light"] = h => SettingsAsync(Light(h), "-light"),
        ["viewer-he"] = h => ViewerAsync(In("he", h), "-he"),
        ["panel-he"] = h => PanelAsync(In("he", h), "-he"),
        ["panel-ru"] = h => PanelAsync(In("ru", h), "-ru"),
        ["panel-es"] = h => PanelAsync(In("es", h), "-es"),
        ["panel-zh"] = h => PanelAsync(In("zh-Hans", h), "-zh"),
        ["settings-he"] = h => SettingsAsync(In("he", h), "-he"),
        ["settings-ru"] = h => SettingsAsync(In("ru", h), "-ru"),
        ["settings-es"] = h => SettingsAsync(In("es", h), "-es"),
        ["settings-zh"] = h => SettingsAsync(In("zh-Hans", h), "-zh"),

        // The last one: it ends the program.
        ["closing"] = ClosingAsync,
    };

    private static Harness Light(Harness h)
    {
        h.Set(s => s with { Theme = AppTheme.Light });
        return h;
    }

    private static Harness In(string language, Harness h)
    {
        h.Set(s => s with { InterfaceLanguage = language });
        return h;
    }

    private static async Task PanelAsync(Harness h, string look)
    {
        await h.SeedDemoAsync();
        var panel = await h.OpenPanelAsync();
        var view = panel.View;
        await h.ShotAsync("panel" + look);
        h.Inspect("panel" + look, view);

        h.Key(Down);
        h.Key(Down);
        await h.ShotAsync("panel-second" + look);
        h.Hold(HotkeyModifiers.Control);
        await h.SettleAsync(250);
        await h.ShotAsync("panel-numbers" + look);
        h.Hold(HotkeyModifiers.None);

        h.Key(Down, HotkeyModifiers.Shift);
        h.Key(Down, HotkeyModifiers.Shift);
        await h.ShotAsync("panel-several" + look);

        h.Type("garden");
        await h.SettleAsync(250);
        await h.ShotAsync("panel-search" + look);
        h.Type("zzz");
        await h.SettleAsync(250);
        await h.ShotAsync("panel-search-none" + look);
        h.Key(0x1B);
        await h.SettleAsync(200);

        await h.ShotMenuAsync("panel-menu" + look, () => h.Key(0x5D));
        await h.ShotMenuAsync("panel-more" + look, () => h.Key(0x79));

        h.Set(s => s with { KeepPanelOpen = true, IsCapturePaused = true });
        await h.ShotAsync("panel-pinned-paused" + look);

        h.Key(0x2E);
        await h.ShotAsync("panel-undo" + look);
        Harness.Click(Harness.Find<Button>(view, "ClearButton"));
        await h.ShotAsync("panel-cleared" + look);
    }

    /// <summary>However the panel opens, the newest item is selected and stands at the top.</summary>
    private static async Task OpenAsync(Harness h)
    {
        await h.SeedDemoAsync();
        await CheckAsync("first opening");
        h.Key(Down);
        h.Panel.CloseByUser();
        await h.AddTextAsync("copied while the panel was away");
        await CheckAsync("right after a copy", "copied while");
        h.Panel.CloseByUser();
        await h.SettleAsync(400);
        await h.AddTextAsync("copied long before");
        await h.SettleAsync(400);
        await CheckAsync("a while after a copy", "copied long");
        h.Key(End, HotkeyModifiers.Control);
        await h.SettleAsync();
        h.Panel.CloseByUser();
        await h.SettleAsync();
        await CheckAsync("closed at the end of the list", "copied long");

        async Task CheckAsync(string when, string? start = null)
        {
            var list = (await h.OpenPanelAsync()).View.List;
            await h.SettleAsync(200);
            double top = h.TopOf(list.Selected!);
            h.Log($"{when}: '{list.Selected!.Entry.Preview}' at {top:0}, item {list.Items.IndexOf(list.Selected)} of {list.Items.Count}");
            h.Check(Math.Abs(top) < 2, $"{when}: the selected item stands {top:0} below the top");
            h.Check(start is null || list.Selected.Entry.Preview.StartsWith(start, StringComparison.Ordinal), $"{when}: '{list.Selected.Entry.Preview}' is selected");
        }
    }

    private static async Task<PanelList> RowsAsync(Harness h, int rows)
    {
        await h.SeedDemoAsync();
        for (int i = rows; i > 0; i--)
        {
            await h.AddTextAsync($"qrow {i}", minutesAgo: i / 100.0);
        }

        var list = (await h.OpenPanelAsync()).View.List;
        await h.SettleAsync(200);
        h.Check(Name(list.Selected) == "qrow 1", $"'{Name(list.Selected)}' is selected at the start");
        return list;
    }

    private static string? Name(PanelItem? item) => item?.Entry.Preview;

    private static string Rows(PanelList list) => string.Join(' ', list.Items.Select(Name).Where(name => name!.StartsWith("qrow ", StringComparison.Ordinal)).Select(name => name![5..]));

    private static async Task<string> StoredRowsAsync(Harness h)
    {
        var entries = await Task.WhenAll(Enumerable.Range(1, 300).Select(id => h.App.History.GetEntryAsync(id)));
        return string.Join(' ', entries.Select(entry => entry?.Preview ?? string.Empty).Where(text => text.StartsWith("qrow ", StringComparison.Ordinal)).Select(text => text[5..]).Order());
    }

    /// <summary>Deletes can be undone for a while, also after the panel was closed; pinned and grouped items and what a search does not show are safe.</summary>
    private static async Task DeletingAsync(Harness h)
    {
        var list = await RowsAsync(h, 9);
        h.Key(Delete);
        h.Key(Delete);
        h.Check(Rows(list) == "3 4 5 6 7 8 9" && Name(list.Selected) == "qrow 3", $"after two deletes: {Rows(list)}, '{Name(list.Selected)}' selected");
        await h.AddTextAsync("copied meanwhile");
        await h.SettleAsync(200);
        h.Check(Rows(list) == "3 4 5 6 7 8 9" && Name(list.Selected) == "qrow 3", $"after a copy: {Rows(list)}, '{Name(list.Selected)}' selected");
        h.Check(await StoredRowsAsync(h) == "1 2 3 4 5 6 7 8 9", "deleted before the time to undo was over");
        h.Key('Z', HotkeyModifiers.Control);
        await h.SettleAsync(200);
        h.Check(Rows(list) == "1 2 3 4 5 6 7 8 9" && Name(list.Selected) == "qrow 1", $"after undo: {Rows(list)}, '{Name(list.Selected)}' selected");

        h.Key(Down, HotkeyModifiers.Shift);
        h.Check(list.Chosen.Count == 2, $"Shift+Down selects {list.Chosen.Count}");
        list.Toggle(list.Items.First(item => Name(item) == "qrow 5"));
        h.Check(string.Join(' ', list.Chosen.Select(Name)) == "qrow 1 qrow 2 qrow 5", "Ctrl+click adds one: " + string.Join(' ', list.Chosen.Select(Name)));
        h.Key(Escape);
        h.Check(list.Chosen.Count == 1 && h.Panel.IsOpen, "Esc gives up the selection first");

        await h.App.History.SetPinnedAsync(list.Items.First(item => Name(item) == "qrow 3").Id, true);
        var group = (await h.App.History.GetGroupsAsync())[0];
        await h.App.History.AddToGroupAsync([list.Items.First(item => Name(item) == "qrow 4").Id], group.Id);
        long before = (await h.App.History.GetStatsAsync()).Count;
        h.Type("qrow");
        h.Key('D', HotkeyModifiers.Control | HotkeyModifiers.Shift);
        await h.SettleAsync(250);
        h.Check(Rows(list) == "3 4", $"left by Delete listed: {Rows(list)}");
        h.Panel.CloseByUser();
        await h.SettleAsync(250);
        h.Check(await StoredRowsAsync(h) == "1 2 3 4 5 6 7 8 9", $"stored after the panel closed: {await StoredRowsAsync(h)}");
        await h.OpenPanelAsync();
        h.Check(Rows(list) == "3 4" && h.Notes() == "Deleted 7 items", $"opened again: {Rows(list)}, '{h.Notes()}'");
        await UndoIsOverAsync(h);
        h.Check(await StoredRowsAsync(h) == "3 4", $"stored once the time to undo was over: {await StoredRowsAsync(h)}");
        h.Check((await h.App.History.GetStatsAsync()).Count == before - 7, $"{before - (await h.App.History.GetStatsAsync()).Count} deleted, not 7");

        // What the user does with an item after deleting it keeps it.
        var edited = list.Items.First(item => Name(item) == "qrow 4");
        list.Select(edited);
        h.Key(Delete);
        await h.SettleAsync(200);
        h.Check(Rows(list) == "3", $"after one more delete: {Rows(list)}");
        await h.ChangeTextAsync(edited.Id, "qrow 4 typed on");
        await h.SettleAsync(250);
        h.Check(Rows(list) == "3 4 typed on" && h.Notes().Length == 0, $"after its text was edited: {Rows(list)}, '{h.Notes()}'");
        await h.AddTextAsync("qrow 8");
        await h.AddTextAsync("qrow 9");
        await h.SettleAsync(250);
        list.Select(list.Items.First(item => Name(item) == "qrow 9"));
        h.Key(Delete);
        h.Key(Delete);
        await h.AddTextAsync("qrow 8");
        await h.SettleAsync(250);
        h.Check(Rows(list) == "3 8 4 typed on" && h.Notes() == "Deleted 1 item", $"after one of two was copied again: {Rows(list)}, '{h.Notes()}'");
        await UndoIsOverAsync(h);
        await h.App.History.DeleteAsync([list.Items.First(item => Name(item) == "qrow 8").Id]);
        await h.SettleAsync(250);
        h.Check(await StoredRowsAsync(h) == "3 4 typed on", $"stored after an edit: {await StoredRowsAsync(h)}");
        await DeletingInAnotherAppsTabAsync(h);
    }

    /// <summary>A kept command does not come back from PowerShell's own list while its deletion can be undone, nor after.</summary>
    private static async Task DeletingInAnotherAppsTabAsync(Harness h)
    {
        string folder = Path.Combine(h.App.Paths.DataDirectory, "sources", "PSREADLINE");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "ConsoleHost_history.txt"), "qrow first\nqrow second\nqrow third\n");
        h.Key(Escape);
        h.Key(Escape);
        var view = (await h.OpenPanelAsync()).View;
        Harness.Call(view, "ShowTab", ClipFilter.PowerShell);
        await h.SettleAsync(300);
        h.Check(Rows(view.List) == "third second first", $"typed in PowerShell: {Rows(view.List)}");
        var second = view.List.Items.First(item => Name(item) == "qrow second");
        view.TogglePin(second);
        await h.SettleAsync(250);
        view.TogglePin(view.List.Items.First(item => Name(item) == "qrow second"));
        await h.SettleAsync(250);
        view.List.Select(view.List.Items.First(item => Name(item) == "qrow second"));
        h.Check(view.List.Selected!.Outside is null, "the pinned command is not in the history");
        h.Key(Delete);
        await h.SettleAsync(300);
        h.Check(!Rows(view.List).Contains("second", StringComparison.Ordinal), $"after deleting the kept one: {Rows(view.List)}");
        h.Key('Z', HotkeyModifiers.Control);
        await h.SettleAsync(300);
        h.Check(Rows(view.List).Contains("second", StringComparison.Ordinal) && Name(view.List.Selected) == "qrow second", $"after undo: {Rows(view.List)}, '{Name(view.List.Selected)}' selected");
        h.Key(Delete);
        await UndoIsOverAsync(h);
        await view.List.RefreshAsync();
        h.Check(!Rows(view.List).Contains("second", StringComparison.Ordinal), $"once the time to undo was over: {Rows(view.List)}");
    }

    /// <summary>What happens 8 seconds after a delete.</summary>
    private static async Task UndoIsOverAsync(Harness h)
    {
        h.Check(Harness.Member<Microsoft.UI.Dispatching.DispatcherQueueTimer>(h.Panel.View, "undoTimer").IsRunning, "nothing ends the time to undo");
        await (Task)Harness.Call(h.Panel.View, "CommitDeletesAsync")!;
        await h.SettleAsync();
        h.Check(h.Notes().Length == 0, $"after the time to undo: '{h.Notes()}'");
    }

    /// <summary>The trash can empties the list at once, and Undo brings all back. What is copied, pinned or grouped stays.</summary>
    private static async Task ClearingAsync(Harness h)
    {
        var list = await RowsAsync(h, 9);
        var view = h.Panel.View;
        await h.App.History.SetPinnedAsync(list.Items.First(item => Name(item) == "qrow 3").Id, true);
        var group = (await h.App.History.GetGroupsAsync())[0];
        await h.App.History.AddToGroupAsync([list.Items.First(item => Name(item) == "qrow 4").Id], group.Id);
        await h.SettleAsync(200);
        int all = list.Items.Count;
        int kept = list.Items.Count(item => item.Entry.IsPinned || item.Entry.IsGrouped);
        Harness.Click(Harness.Find<Button>(view, "ClearButton"));
        await h.SettleAsync();
        h.Check(Rows(list) == "3 4" && list.Items.Count == kept, $"after clearing: {Rows(list)} of {list.Items.Count}, {kept} are pinned or grouped");
        h.Check(h.Notes() == $"Deleted {all - kept} items", $"after clearing: '{h.Notes()}'");
        h.Check(Harness.Find<TextBox>(view, "SearchBox").PlaceholderText == $"Search {kept} items", $"after clearing: '{Harness.Find<TextBox>(view, "SearchBox").PlaceholderText}'");
        h.Check(await StoredRowsAsync(h) == "1 2 3 4 5 6 7 8 9", $"stored after clearing: {await StoredRowsAsync(h)}");

        h.Panel.CloseByUser();
        await h.AddTextAsync("qrow new");
        await h.AddTextAsync("qrow 7");
        await h.OpenPanelAsync();
        h.Check(Rows(list) == "3 7 new 4" && h.Notes().StartsWith("Deleted ", StringComparison.Ordinal), $"copied since: {Rows(list)}, '{h.Notes()}'");
        Harness.Click(Harness.Find<Button>(view, "UndoButton"));
        await h.SettleAsync();
        h.Check(Rows(list) == "3 7 new 1 2 4 5 6 8 9" && Name(list.Selected) == "qrow 7", $"after undo: {Rows(list)}, '{Name(list.Selected)}' selected");
        h.Check(Math.Abs(h.TopOf(list.Selected!)) < 2 && h.Notes().Length == 0, $"after undo the newest item stands at {h.TopOf(list.Selected!):0}, '{h.Notes()}'");

        h.Key(Delete, HotkeyModifiers.Control | HotkeyModifiers.Shift);
        await h.SettleAsync();
        h.Check(Rows(list) == "3 4", $"after clearing by key: {Rows(list)}");
        await h.AddTextAsync("qrow 5");
        await UndoIsOverAsync(h);
        h.Check(Rows(list) == "3 5 4" && await StoredRowsAsync(h) == "3 4 5", $"after the time to undo: {Rows(list)}, stored {await StoredRowsAsync(h)}");

        // Other tabs and a search hide nothing from it.
        await h.AddTextAsync("qrow 6");
        h.Type("nothing like that");
        h.Key(Delete, HotkeyModifiers.Control | HotkeyModifiers.Shift);
        await h.SettleAsync();
        h.Check(h.Notes() == "Deleted 2 items", $"cleared during a search: '{h.Notes()}'");
        await h.Panel.CloseForExitAsync();
        h.Check(await StoredRowsAsync(h) == "3 4", $"stored after the exit: {await StoredRowsAsync(h)}");
    }

    /// <summary>A pinned item goes up, and the list stays where it is with the next one selected.</summary>
    private static async Task PinningAsync(Harness h)
    {
        var list = await RowsAsync(h, 40);
        for (int i = 0; i < 14; i++)
        {
            h.Key(Down);
        }

        await h.SettleAsync();
        double place = h.TopOf(list.Selected!);
        h.Check(Name(list.Selected) == "qrow 15", $"'{Name(list.Selected)}' is selected after 14 steps");
        foreach (string next in new[] { "qrow 16", "qrow 17", "qrow 18" })
        {
            h.Key('P', HotkeyModifiers.Control);
            await h.SettleAsync(250);
            h.Check(Name(list.Selected) == next && Math.Abs(h.TopOf(list.Selected!) - place) < 2, $"after pinning '{Name(list.Selected)}' is selected at {h.TopOf(list.Selected!):0}, the pinned one was at {place:0}");
        }

        h.Check(Rows(list).StartsWith("15 16 17 1 2 3 ", StringComparison.Ordinal), "pinned: " + Rows(list));
        await h.ShotAsync("pinning");

        // With several selected, all stay selected.
        h.Key(Down, HotkeyModifiers.Shift);
        h.Key(Down, HotkeyModifiers.Shift);
        h.Key('P', HotkeyModifiers.Control);
        await h.SettleAsync(250);
        h.Check(string.Join(' ', list.Chosen.Select(Name)) == "qrow 18 qrow 19 qrow 20" && list.Chosen.All(item => item.Entry.IsPinned), "several pinned: " + string.Join(' ', list.Chosen.Select(Name)));
        h.Key('P', HotkeyModifiers.Control);
        await h.SettleAsync(250);
        h.Check(string.Join(' ', list.Chosen.Select(Name)) == "qrow 18 qrow 19 qrow 20" && !list.Chosen.Any(item => item.Entry.IsPinned), "several unpinned: " + string.Join(' ', list.Chosen.Select(Name)));
        h.Key(Escape);

        // The button works without selecting the item first.
        var other = list.Items.First(item => Name(item) == "qrow 22");
        var card = (FrameworkElement)Harness.Find<ListView>(h.Panel.View, "ItemsList").ContainerFromItem(other);
        var selected = list.Selected;
        Harness.Click(Harness.Find<Button>(card, "PinButton"));
        await h.SettleAsync(250);
        h.Check(other.Entry.IsPinned && list.Selected == selected, $"the button on 'qrow 22': pinned {other.Entry.IsPinned}, '{Name(list.Selected)}' selected");

        // At the top edge there is no item above to hold on to.
        for (int i = 0; i < 30; i++)
        {
            h.Key(i < 10 ? Down : Up);
        }

        await h.SettleAsync();
        foreach (var (how, key, held) in new[] { ("deleted", Delete, HotkeyModifiers.None), ("pinned", (uint)'P', HotkeyModifiers.Control) })
        {
            place = h.TopOf(list.Selected!);
            string next = Name(list.Items[list.Items.IndexOf(list.Selected!) + 1])!;
            h.Key(key, held);
            await h.SettleAsync(250);
            h.Check(Math.Abs(place) < 2 && Name(list.Selected) == next && Math.Abs(h.TopOf(list.Selected!) - place) < 2, $"{how} at the top edge: '{Name(list.Selected)}' at {h.TopOf(list.Selected!):0} instead of '{next}' at {place:0}");
        }

        // A panel that stays open: a paste and copies elsewhere move nothing, but at its top it shows the new copies.
        h.Set(s => s with { KeepPanelOpen = true });
        await h.SettleAsync();
        place = h.TopOf(list.Selected!);
        string after = Name(list.Items[list.Items.IndexOf(list.Selected!) + 1])!;
        h.Key(Enter);
        await Harness.UntilAsync(() => Headless.KeysSent > 0);
        await h.AddTextAsync("copied meanwhile");
        await h.SettleAsync(250);
        h.Check(Name(list.Selected) == after && Math.Abs(h.TopOf(list.Selected!) - place) < 2, $"after a paste: '{Name(list.Selected)}' at {h.TopOf(list.Selected!):0} instead of '{after}' at {place:0}");
        list.SelectFirst();
        await h.SettleAsync();
        await h.AddTextAsync("copied while at the top");
        await h.SettleAsync(250);
        h.Check(Name(list.Selected) == "copied while at the top" && h.TopOf(list.Selected!) >= -2, $"a copy at the top: '{Name(list.Selected)}' selected at {h.TopOf(list.Selected!):0}");
    }

    /// <summary>A menu acts on the items it was opened for and does what it says, also when they moved, changed or went away meanwhile.</summary>
    private static async Task MenusAsync(Harness h)
    {
        var list = await RowsAsync(h, 9);
        var view = h.Panel.View;

        await ChooseAsync("Delete", async item => await h.AddTextAsync(Name(item)!), "qrow 3");
        h.Check(Rows(list) == "1 2 4 5 6 7 8 9", $"Delete for the copied-again 3: {Rows(list)}");
        await ChooseAsync("Pin", item => h.App.History.SetPinnedAsync(item.Id, true), "qrow 4");
        h.Check(Pinned() == "4", $"Pin for the 4 pinned meanwhile: {Pinned()}");
        await ChooseAsync("Pin", async item => await h.AddTextAsync(Name(item)!), "qrow 5");
        h.Check(Pinned() == "4 5", $"Pin for the copied-again 5: {Pinned()}");
        list.Select(list.Items.First(item => Name(item) == "qrow 6"));
        h.Key(MenuKey);
        await h.SettleAsync(200);
        await h.App.History.DeleteAsync([list.Selected!.Id]);
        await h.SettleAsync(250);
        h.Check(h.MenuText().Length == 0, "the menu of an item that is gone stays: " + h.MenuText());

        await ChooseAsync("Copy tidy", async item => await h.AddTextAsync(Name(item)!), "qrow 7");
        await CopiedAsync("qrow 7");
        await ChooseAsync("Copy only", async item => await h.AddTextAsync(Name(item)!), "qrow 1", "qrow 2");
        await CopiedAsync("qrow 2\r\nqrow 1");
        await ChooseAsync("Unpin", async item => await h.AddTextAsync(Name(item)!), "qrow 4", "qrow 5");
        h.Check(Pinned().Length == 0, $"Unpin for two: {Pinned()}");
        await ChooseAsync("Delete", async item => await h.AddTextAsync(Name(item)!), "qrow 8", "qrow 9");
        h.Check(!Rows(list).Contains('8') && !Rows(list).Contains('9') && Rows(list).Contains('7'), $"Delete for two: {Rows(list)}");

        h.App.History.PictureReader = (_, _) => Task.FromResult("words in the picture");
        await h.SeedPictureAsync();
        await h.AddTextAsync("copied after the picture");
        await h.SettleAsync(250);
        var picture = list.Items.First(item => item.Kind == ClipKind.Image);
        list.Select(picture);
        await ChooseAsync("Copy text", item => h.App.History.MarkUsedAsync(item.Id));
        await CopiedAsync("words in the picture");
        list.Select(picture);
        await ChooseAsync("View", item => h.App.History.MarkUsedAsync(item.Id));
        h.Check(h.Panel.Viewer is { IsOpen: true } viewer && viewer.View.Item == picture, $"View shows '{Name(h.Panel.Viewer?.View.Item)}'");

        string Pinned() => string.Join(' ', list.Items.Where(item => item.Entry.IsPinned && Name(item)!.StartsWith("qrow ", StringComparison.Ordinal)).Select(item => Name(item)![5..]).Order());

        async Task ChooseAsync(string choice, Func<PanelItem, Task> meanwhile, params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                var named = list.Items.First(item => Name(item) == names[i]);
                if (i == 0)
                {
                    list.Select(named);
                }
                else
                {
                    list.Toggle(named);
                }
            }

            await h.SettleAsync();
            var first = list.Chosen[0];
            h.Key(MenuKey);
            await h.SettleAsync(200);
            await meanwhile(first);
            await h.SettleAsync(250);
            h.Check(list.HasSeveralSelected || list.Selected != first, $"{choice}: '{Name(first)}' is still selected, so this shows nothing");
            Harness.Click(Harness.InPopup(view.XamlRoot, choice));
            view.ClosePopups();
            await h.SettleAsync(250);
        }

        async Task CopiedAsync(string wanted)
        {
            await Harness.UntilAsync(() => Headless.Written is not null);
            await h.OpenPanelAsync();
            string? written = h.TakeWritten();
            h.Check(written == wanted, $"copied '{Harness.Short(written)}' instead of '{Harness.Short(wanted)}'");
        }
    }

    /// <summary>Enter right after typing pastes what the typed text finds, and several items go in one paste.</summary>
    private static async Task PastingAsync(Harness h)
    {
        var list = await RowsAsync(h, 9);
        h.Type("qrow 7");
        h.Key(Enter);
        await PastedAsync("qrow 7", "typing and Enter at once");
        h.Check(!await PasteKeyGuard.TryGetShared()!.EngageAsync(), "this run holds back the keys of whoever works on the PC");

        await h.OpenPanelAsync();
        h.Key('3', HotkeyModifiers.Control);
        await PastedAsync(Name(list.Items[list.FirstIndex + 2])!, "Ctrl+3");

        await h.OpenPanelAsync();
        h.Key(Escape);
        h.Check(!h.Panel.IsOpen, "Esc closes an idle panel");

        await h.OpenPanelAsync();
        string first = Name(list.Selected)!;
        h.Key(Down, HotkeyModifiers.Shift);
        string second = Name(list.Selected)!;
        h.Key(Enter);
        await PastedAsync($"{second}\r\n{first}", "two items, the one copied first on top");

        // Pictures and files go in as files, and a text among them leaves the pictures out.
        await h.SeedPictureAsync();
        await h.App.History.AddAsync(new ClipCapture { Formats = ReplayFormats.ForFiles([@"C:\Garden\map.pdf", @"C:\Garden\gate.jpg"], plainTextOnly: false) });
        await h.OpenPanelAsync();
        h.Key(Down, HotkeyModifiers.Shift);
        h.Key(Enter);
        await Harness.UntilAsync(() => Headless.KeysSent > 0);
        await h.SettleAsync();
        var files = DropFilesCodec.Decode(Headless.Written!.Single(format => format.Name == ClipFormatNames.HDrop).Data);
        h.Check(files is [var png, @"C:\Garden\map.pdf", @"C:\Garden\gate.jpg"] && File.Exists(png), $"a picture and files: {string.Join(", ", files)}");
        h.TakeWritten();

        await h.AddTextAsync("beside a picture");
        await h.OpenPanelAsync();
        h.Key(Down, HotkeyModifiers.Shift);
        h.Key(Down, HotkeyModifiers.Shift);
        h.Key(Enter);
        await PastedAsync("C:\\Garden\\map.pdf\r\nC:\\Garden\\gate.jpg\r\nbeside a picture", "texts and a picture");
        h.Check(Headless.Notified?.EndsWith("Texts only: 1 picture was left out", StringComparison.Ordinal) == true, $"told: '{Headless.Notified}'");

        h.Set(s => s with { KeepPanelOpen = true });
        await h.OpenPanelAsync();
        string kept = Name(list.Selected)!;
        h.Key(Enter);
        await PastedAsync(kept, "a pinned panel");
        h.Check(h.Panel.IsOpen, "the pinned panel closed after a paste");

        // With only a copy nothing else shows that something happened.
        await h.OpenPanelAsync();
        h.Key('C', HotkeyModifiers.Control);
        await h.SettleAsync(200);
        h.Check(h.Notes() == "Copied" && h.TakeWritten() is not null, $"copied from a pinned panel: '{h.Notes()}'");

        async Task PastedAsync(string wanted, string how)
        {
            await Harness.UntilAsync(() => Headless.KeysSent > 0);
            await h.SettleAsync();
            h.Check(Headless.KeysSent > 0, $"{how}: no Ctrl+V");
            string? written = h.TakeWritten();
            h.Check(written?.ReplaceLineEndings() == wanted.ReplaceLineEndings(), $"{how}: '{Harness.Short(written)}' instead of '{Harness.Short(wanted)}'");
        }
    }

    /// <summary>The user's own keys work and are the ones shown; what a key types counts, not where it is.</summary>
    private static async Task KeysAsync(Harness h)
    {
        var list = await RowsAsync(h, 4);
        var view = h.Panel.View;
        h.Hold(HotkeyModifiers.Control);
        h.Check(Numbers().Length == 0, "the numbers show at once: " + Numbers());
        await h.SettleAsync(250);
        h.Check(Numbers() == "1 2 3 4 5 6 7 8 9", "the numbers with Ctrl held: " + Numbers());
        h.Key('D', HotkeyModifiers.Control);
        await h.SettleAsync();
        h.Check(Name(list.Items[list.FirstIndex]) == "qrow 2" && Numbers() == "1 2 3 4 5 6 7 8 9", "the numbers after a delete: " + Numbers());
        h.Hold(HotkeyModifiers.Control | HotkeyModifiers.Alt);
        h.Check(Numbers().Length == 0, "numbers with Ctrl+Alt held: " + Numbers());
        h.Key('Z', HotkeyModifiers.Control);
        await h.SettleAsync();
        h.Hold(HotkeyModifiers.Control);
        h.Key('C', HotkeyModifiers.Control);
        await h.SettleAsync(250);
        h.Check(Numbers().Length == 0, "numbers after Ctrl+C: " + Numbers());
        h.Hold(HotkeyModifiers.None);
        h.Hold(HotkeyModifiers.Control | HotkeyModifiers.Shift);
        await h.SettleAsync(250);
        h.Key(MenuKey);
        await h.SettleAsync(200);
        h.Check(Numbers().Length == 0, "numbers while a menu is open: " + Numbers());
        view.ClosePopups();
        await h.SettleAsync(200);
        h.Panel.CloseByUser();
        h.TakeWritten();

        h.Set(s => s with { LeaveFocusInApp = false });
        await h.OpenPanelAsync();
        await h.SettleAsync();
        Native.PretendFocus(h.Panel.Handle);
        Native.SendHeld(h.Panel.Handle, 0x11, down: true);
        await h.SettleAsync(250);
        h.Check(h.Panel.HasKeyboard && Numbers() == "1 2 3 4 5 6 7 8 9", "the numbers with the keyboard in the panel: " + Numbers());
        Native.SendHeld(h.Panel.Handle, 0x11, down: false);
        await h.SettleAsync();
        h.Check(Numbers().Length == 0, "the numbers stay when Ctrl goes up: " + Numbers());
        h.Panel.CloseByUser();
        h.Set(s => s with { LeaveFocusInApp = true });
        await h.OpenPanelAsync();

        h.Set(s => s with
        {
            PanelShortcuts = new Dictionary<string, IReadOnlyList<string>>
            {
                [PanelShortcuts.Pin] = ["Ctrl+K"],
                [PanelShortcuts.QuickPaste] = ["F5", "F6"],
                [PanelShortcuts.Paste] = ["Ctrl+Shift+V"],
                [PanelShortcuts.View] = [],
            },
        });
        await h.SettleAsync();

        h.Key('P', HotkeyModifiers.Control);
        await h.SettleAsync(200);
        h.Check(!list.Selected!.Entry.IsPinned, "Ctrl+P still pins");
        h.Key(MenuKey);
        await h.SettleAsync(200);
        string menu = h.MenuText();
        h.Check(menu.Contains("Paste Ctrl+Shift+V |") && menu.Contains("Pin Ctrl+K") && menu.Contains("| View |") && menu.Contains("Delete Delete"), "keys in the menu: " + menu);
        h.Check(h.Panel.HasKeyboard, "a menu opened by key cannot be walked by key");
        view.ClosePopups();
        await h.SettleAsync(200);
        h.Check(((string)ToolTipService.GetToolTip(Harness.Find<Button>(view, "ViewButton"))) == "View", "a key in the tip of View");

        h.Key('K', HotkeyModifiers.Control);
        await h.SettleAsync(200);
        h.Check(list.Items.First(item => Name(item) == "qrow 1").Entry.IsPinned, "Ctrl+K does not pin");
        h.Key(F5 + 1);
        await PastedAsync(Name(list.Items[list.FirstIndex + 1]), "the second key for item 1 to 9");
        await h.OpenPanelAsync();
        string? selected = Name(list.Selected);
        h.Key('V', HotkeyModifiers.Control | HotkeyModifiers.Shift);
        await PastedAsync(selected, "own keys for Paste");

        // A German keyboard has "#" where a US one has "/", and "/" on Shift+7.
        await h.OpenPanelAsync();
        h.Check(h.Panel.TakesKeys, "the panel took the keyboard");
        h.Key(0xBF, text: "#");
        h.Check(Harness.Find<TextBox>(view, "SearchBox").Text == "#" && h.Panel.TakesKeys, "# is not typed");
        h.Key(0x08);
        h.Key('7', HotkeyModifiers.Shift, "/");
        await h.SettleAsync();
        h.Check(Harness.Find<TextBox>(view, "SearchBox").Text.Length == 0 && h.Panel.HasKeyboard, "/ does not go to the search box");
        h.Key(0xBF);
        h.Check(!view.OnKey(0xBF, HotkeyModifiers.None, repeat: false), "/ cannot be searched for");

        h.Key(0x79);
        await h.SettleAsync(200);
        menu = h.MenuText();
        h.Check(menu.Contains("Pause recording Ctrl+Shift+R") && menu.Contains("Clear history Ctrl+Shift+Delete"), "More by key: " + menu);
        view.ClosePopups();
        h.Panel.CloseByUser();
        await h.SettleAsync();

        // With a search typed, the arrows change the tab where no text cursor is, and after a step through the list.
        await h.OpenPanelAsync();
        h.Type("qrow");
        h.Key(Right);
        h.Check(CurrentTab() == ClipFilter.Pinned, $"Right, with a search typed, goes to {CurrentTab()}");
        h.Key('F', HotkeyModifiers.Control);
        await h.SettleAsync();
        h.Check(!view.OnKey(Right, HotkeyModifiers.None, repeat: false), "Right does not move the text cursor");
        h.Key(Down);
        h.Check(view.OnKey(Right, HotkeyModifiers.None, repeat: false), "Right moves the text cursor after a step through the list");

        ClipFilter CurrentTab() => Harness.Member<ClipFilter>(view, "tab");

        string Numbers() => string.Join(' ', list.Items.Skip(list.FirstIndex).TakeWhile(item => item.Key is not null).Select(item => item.Key));

        async Task PastedAsync(string? wanted, string how)
        {
            await h.SettleAsync(250);
            string? written = h.TakeWritten();
            h.Check(written?.ReplaceLineEndings() == wanted?.ReplaceLineEndings(), $"{how}: '{written}' instead of '{wanted}'");
        }
    }

    /// <summary>A color pastes in another notation, and a picture's menu has its text.</summary>
    private static async Task ConvertingAsync(Harness h)
    {
        await h.AddTextAsync("hsl(166, 45%, 34%)", minutesAgo: 3);
        await h.AddTextAsync("rgba(47, 125, 107, 0.5)", minutesAgo: 2);
        await h.AddTextAsync("#2F7D6B", minutesAgo: 1);
        await h.SeedPictureAsync(1280, 720);
        var view = (await h.OpenPanelAsync()).View;
        await h.ShotAsync("converting");
        h.Key(MenuKey);
        await h.SettleAsync(200);
        h.Check(h.MenuText().Contains("Paste text Ctrl+T | Copy only Ctrl+C | Copy text Ctrl+Shift+C | Copy text as read"), "a picture's menu: " + h.MenuText());
        await h.ShotAsync("converting-picture");
        view.ClosePopups();
        await h.OpenPanelAsync();
        await h.SettleAsync(200);

        h.Key(Down);
        await PasteAsAsync("HEX #2f7d6b | RGB rgb(47, 125, 107) | HSL hsl(166.2, 45.3%, 33.7%)", "HSL", "hsl(166.2, 45.3%, 33.7%)");
        await PasteAsAsync("HEX #2f7d6b | RGB rgb(47, 125, 107) | HSL hsl(166.2, 45.3%, 33.7%)", "HEX", "#2f7d6b");
        view.List.Select(view.List.Items.First(item => Name(item)!.StartsWith("rgba", StringComparison.Ordinal)));
        await PasteAsAsync("HEX #2f7d6b | RGB rgba(47, 125, 107, 0.5) | HSL hsla(166.2, 45.3%, 33.7%, 0.5)", "HSL", "hsla(166.2, 45.3%, 33.7%, 0.5)");
        await h.ShotAsync("converting-after");

        async Task PasteAsAsync(string choices, string choice, string pasted)
        {
            h.Key(MenuKey);
            await h.SettleAsync(200);
            var menu = (MenuFlyoutSubItem)Harness.InPopup(view.XamlRoot, "Paste as");
            var items = menu.Items.Cast<MenuFlyoutItem>().ToList();
            string shown = string.Join(" | ", items.Select(item => $"{item.Text} {item.KeyboardAcceleratorTextOverride}"));
            h.Check(shown == choices, $"'{Name(view.List.Selected)}' pastes as {shown}");
            Harness.Click(items.First(item => item.Text == choice));
            await h.SettleAsync(250);
            string? written = h.TakeWritten();
            h.Check(written == pasted, $"{choice}: '{written}'");
            view.ClosePopups();
            await h.OpenPanelAsync();
            await h.SettleAsync(200);
            h.Check(view.List.Items.Any(item => Name(item) == pasted && item.Kind == ClipKind.Color), $"no color '{pasted}' in the list");
        }
    }

    /// <summary>An item shows what the search found in it, and the end of a long list can be reached.</summary>
    private static async Task SearchingAsync(Harness h)
    {
        for (int i = 150; i > 0; i--)
        {
            await h.AddTextAsync($"note {i}", minutesAgo: i);
        }

        await h.AddTextAsync(string.Join('\n', Enumerable.Range(1, 40).Select(i => i == 30 ? "the beehive stands by the pond" : $"log entry {i}")), minutesAgo: 0.9);
        await h.AddTextAsync(string.Concat(Enumerable.Repeat("one long paragraph goes on and on, ", 12)) + "until it comes to the beehive and ends", minutesAgo: 0.8);
        await h.SeedPictureAsync(2400, 300);
        var invoice = await h.AddTextAsync("number 4711", minutesAgo: 0.7);
        await h.App.History.SetTitleAsync(invoice!.Id, "Invoice of the garden shed");
        var view = (await h.OpenPanelAsync()).View;
        var list = view.List;

        h.Key(End, HotkeyModifiers.Control);
        await h.SettleAsync(250);
        h.Check(Name(list.Selected) == "note 150" && h.TopOf(list.Selected!) > 0, $"Ctrl+End goes to '{Name(list.Selected)}'");
        h.Key(Home, HotkeyModifiers.Control);

        h.Type("shed 4711");
        await h.SettleAsync(250);
        h.Check(list.Items.Count == 1, $"words of the title and the text together find {list.Items.Count} items");
        h.Key(0x1B);
        h.Type("beehive");
        await h.SettleAsync(250);
        var shown = list.Items.Select(item => Harness.Find<TextBlock>(Harness.Find<ListView>(view, "ItemsList").ContainerFromItem(item), "ItemText").Text).ToList();
        h.Check(shown.Count == 2 && shown.All(text => text.StartsWith("… ", StringComparison.Ordinal) && text.Contains("beehive")), "shown of two hits further down: " + string.Join(" / ", shown));
        await h.ShotAsync("searching");
        h.Key(0x1B);

        h.Set(s => s with { SearchUseRegex = true });
        h.Type("[a-");
        await h.SettleAsync(250);
        h.Check(Harness.Find<TextBlock>(view, "EmptyTitle").Text == "This is not a regular expression", $"a wrong pattern: '{Harness.Find<TextBlock>(view, "EmptyTitle").Text}'");
        await h.ShotAsync("searching-pattern");
        Harness.Click(Harness.Find<Button>(view, "EmptyButton"));
        await h.SettleAsync(250);
        h.Check(!h.App.Settings.Current.SearchUseRegex && Harness.Find<TextBlock>(view, "EmptyTitle").Text == "No matches", "the pattern is not searched for as typed");
        h.Key(0x1B);
        await h.SettleAsync(250);

        ToolTip? Peek() => ToolTipService.GetToolTip(Harness.Tree(view).OfType<Border>().First(border => border.Name == "PictureFrame" && border.ActualWidth > 0)) as ToolTip;
        Peek()!.IsOpen = true;
        await h.SettleAsync(400);
        await h.ShotAsync("searching-peek");
        Peek()!.IsOpen = false;
        h.Set(s => s with { PeekPicturesOnHover = false });
        await h.SettleAsync();
        h.Check(Peek() is null, "switched off, the large picture still comes up over items already drawn");
    }

    /// <summary>What goes wrong is told, and nothing is lost by it.</summary>
    private static async Task TroubleAsync(Harness h)
    {
        var list = await RowsAsync(h, 3);
        Headless.ClipboardIsHeld = true;
        h.Key(Enter);
        await h.SettleAsync(250);
        h.Check(h.Panel.IsOpen && h.Notes().StartsWith("The clipboard did not take it", StringComparison.Ordinal), $"a refused paste: open {h.Panel.IsOpen}, '{h.Notes()}'");
        h.Check(Headless.KeysSent == 0, "Ctrl+V was sent although the clipboard was refused");
        await h.ShotAsync("trouble-paste");
        Headless.ClipboardIsHeld = false;
        h.Key(Enter);
        await Harness.UntilAsync(() => Headless.KeysSent > 0);
        await h.SettleAsync();
        h.Check(!h.Panel.IsOpen && h.TakeWritten() == "qrow 1", "the second try did not paste");

        await h.OpenPanelAsync();
        await (Task)Harness.Call(h.Panel.View, "OpenAsync", Path.Combine(h.App.Paths.DataDirectory, "no such file.txt"))!;
        await h.SettleAsync();
        h.Check(h.Panel.IsOpen && h.Notes().StartsWith("Could not open it", StringComparison.Ordinal), $"a file that is gone: open {h.Panel.IsOpen}, '{h.Notes()}'");
        h.Panel.CloseByUser();
        await h.SettleAsync(200);

        // A pinned panel has the keys again, so that Enter tries once more and does not go into the document.
        h.Set(s => s with { KeepPanelOpen = true });
        await h.OpenPanelAsync();
        Headless.ClipboardIsHeld = true;
        h.Key(Enter);
        await h.SettleAsync(250);
        h.Check(h.Panel.HasKeys, "after a refused paste the pinned panel has no keys");
        Headless.ClipboardIsHeld = false;
        h.Panel.CloseByUser();

        // The click on the tray icon that takes the panel away must not open it again.
        Harness.Call(h.App, "OnTrayClicked");
        await h.SettleAsync();
        h.Check(!h.Panel.IsOpen, "the click on the tray icon opened the panel again");
        await Task.Delay(500);
        Harness.Call(h.App, "OnTrayClicked");
        await h.SettleAsync();
        h.Check(h.Panel.IsOpen, "a click on the tray icon does not open the panel");
        h.Panel.CloseByUser();
        await TrayTargetAsync(h);

        // Read for one window, the text of a picture is not typed into another. The app reads new pictures by itself: the reader is set first.
        var slow = new TaskCompletionSource<string>();
        h.App.History.PictureReader = (_, _) => slow.Task;
        await h.SeedPictureAsync();
        await h.OpenPanelAsync();
        h.Key('T', HotkeyModifiers.Control);
        await h.SettleAsync();
        h.App.PasteTarget = ForegroundContext.ForWindow(h.Panel.Handle);
        slow.SetResult("read late");
        await Harness.UntilAsync(() => Headless.Written is not null);
        await h.SettleAsync(200);
        h.Check(Headless.KeysSent == 0 && h.TakeWritten() == "read late" && h.Notes().StartsWith("On the clipboard now", StringComparison.Ordinal), $"in another window by then: {Headless.KeysSent} keys, '{h.Notes()}'");

        // Nor are several pictures, which are saved as files first.
        await h.App.History.ClearAsync(includePinned: true);
        await h.SeedPictureAsync();
        await h.SeedPictureAsync(800, 450);
        await h.OpenPanelAsync();
        h.Key(Down, HotkeyModifiers.Shift);
        h.Check(list.Chosen.All(item => item.Kind == ClipKind.Image) && list.HasSeveralSelected, "two pictures are not selected");
        _ = Harness.Call(h.Panel.View, "PasteTogetherAsync", list.Chosen, false, true);
        h.App.PasteTarget = ForegroundContext.ForWindow(h.Panel.Handle);
        await Harness.UntilAsync(() => Headless.Written is not null);
        await h.SettleAsync(200);
        h.Check(Headless.KeysSent == 0 && h.Notes().StartsWith("On the clipboard now", StringComparison.Ordinal), $"two pictures, in another window by then: {Headless.KeysSent} keys, '{h.Notes()}'");
        h.TakeWritten();

        // Nor is one very large item, which takes seconds to read, also not after the panel was closed.
        string large = string.Concat(Enumerable.Repeat("a very large item ", 120_000));
        await h.AddTextAsync(large);
        await h.OpenPanelAsync();
        foreach (var (how, arguments) in new[] { ("PasteAsync", new object?[] { list.Selected, false, true, null }), ("TransformAsync", [list.Selected, TextTransform.Trim, true]) })
        {
            _ = Harness.Call(h.Panel.View, how, arguments);
            h.App.PasteTarget = ForegroundContext.ForWindow(h.Panel.Handle);
            await Harness.UntilAsync(() => Headless.Written is not null);
            await h.SettleAsync(200);
            h.Check(Headless.KeysSent == 0 && h.TakeWritten()?.Length >= large.Length - 1 && h.Notes().StartsWith("On the clipboard now", StringComparison.Ordinal), $"{how} of a very large item, in another window by then: {Headless.KeysSent} keys, '{h.Notes()}'");
            await h.OpenPanelAsync();
            _ = Harness.Call(h.Panel.View, how, arguments);
            h.Panel.CloseByUser();
            await h.SettleAsync(400);
            h.Check(h.TakeWritten() is null, $"{how} of a very large item goes on after the panel was closed");
            await h.OpenPanelAsync();
        }

        h.Key(Enter);
        await Harness.UntilAsync(() => Headless.KeysSent > 0);
        h.Check(Headless.KeysSent > 0 && h.TakeWritten()?.Length >= large.Length - 1, "Enter does not paste a very large item");
        h.Set(s => s with { KeepPanelOpen = false });
        h.Panel.CloseByUser();
        await h.App.History.ClearAsync(includePinned: true);

        // The text of a picture can take seconds to read. By then the panel may be closed, or open for something else.
        var reading = new TaskCompletionSource<string>();
        h.App.History.PictureReader = (_, _) => reading.Task;
        await h.SeedPictureAsync();
        await h.OpenPanelAsync();
        h.Check(list.Selected!.Kind == ClipKind.Image, "the picture is not the newest item");
        h.Key('T', HotkeyModifiers.Control);
        await h.SettleAsync();
        h.Panel.CloseByUser();
        await h.SettleAsync();
        await h.OpenPanelAsync();
        reading.SetResult("words in the picture");
        await h.SettleAsync(250);
        string? pasted = h.TakeWritten();
        h.Check(h.Panel.IsOpen && pasted is null, $"text read for an earlier opening was pasted: '{pasted}', the panel is {(h.Panel.IsOpen ? "open" : "closed")}");

        h.Panel.CloseByUser();
        string settings = Path.Combine(h.App.Paths.DataDirectory, "settings.json");
        File.SetAttributes(settings, FileAttributes.ReadOnly);
        var window = await h.OpenSettingsAsync("History");
        Harness.Click(Harness.Find<ToggleSwitch>(window.View, "Pause recording"));
        await h.SettleAsync(250);
        h.Check(h.App.Settings.Current.IsCapturePaused && Harness.Find<InfoBar>(window.View, "Problem").IsOpen, "a failed save is not told");
        await h.ShotAsync("trouble-settings");
        File.SetAttributes(settings, FileAttributes.Normal);
        Harness.Click(Harness.Find<ToggleSwitch>(window.View, "Pause recording"));
        await h.SettleAsync(250);
        h.Check(!Harness.Member<InfoBar>(window.View, "Problem").IsOpen, "the message stays after a save that worked");
    }

    /// <summary>Opened from the tray, the panel pastes into the window that was last in front, also into one that floats above all others.</summary>
    private static async Task TrayTargetAsync(Harness h)
    {
        await CheckAsync(Native.OtherWindow, "the last one floats", floats: true);
        await CheckAsync(0, "none is known", floats: false);
        await CheckAsync(h.Panel.Handle, "the last one is gone", floats: false);

        async Task CheckAsync(nint last, string when, bool floats)
        {
            Native.SetFloating(Native.OtherWindow, floats);
            typeof(AppController).GetField("lastWindow", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(h.App, last);
            Harness.Call(h.App, "OpenFromTray");
            await h.SettleAsync();
            h.Check(h.App.PasteTarget!.TargetWindow == Native.OtherWindow, $"opened from the tray when {when}, the panel pastes into {h.App.PasteTarget.TargetWindow:x}");
            h.Panel.CloseByUser();
            Native.SetFloating(Native.OtherWindow, false);
            await h.SettleAsync();
        }
    }

    /// <summary>A pinned panel stays right while other things happen.</summary>
    private static async Task StayingAsync(Harness h)
    {
        h.Set(s => s with { KeepPanelOpen = true });
        var list = await RowsAsync(h, 3);
        await Task.WhenAll(h.AddTextAsync("quick one"), h.AddTextAsync("quick two"), h.AddTextAsync("quick three"));
        await h.SettleAsync(250);
        h.Check(list.Items.Count(item => Name(item)!.StartsWith("quick ", StringComparison.Ordinal)) == 3, $"after three quick copies: {string.Join(", ", list.Items.Take(4).Select(Name))}");
        for (int i = 0; i < 6; i++)
        {
            await h.AddTextAsync($"later {i}");
            await Task.Delay(60);
        }

        await h.SettleAsync(250);
        h.Check(Name(list.Items.First(item => !item.Entry.IsPinned)) == "later 5" && list.Items.Count(item => Name(item)!.StartsWith("later ", StringComparison.Ordinal)) == 6, $"after copies during loading: {string.Join(", ", list.Items.Take(7).Select(Name))}");

        h.App.TogglePause();
        await h.SettleAsync();
        h.Check(h.Notes() == "Recording is paused.", $"paused elsewhere: '{h.Notes()}'");
        h.App.TogglePause();
        await h.SettleAsync();
        h.Check(h.Notes().Length == 0, $"resumed elsewhere: '{h.Notes()}'");

        h.App.ShowFlyout(ForegroundContext.CursorOnly());
        await h.SettleAsync();
        h.Key(Enter);
        await Harness.UntilAsync(() => Headless.KeysSent > 0);
        await h.SettleAsync();
        int once = Headless.KeysSent;
        h.Check(once > 0 && h.TakeWritten() is not null, "opened again from the tray, the pinned panel forgot where to paste");

        h.Panel.View.OnKey('1', HotkeyModifiers.Control, repeat: false);
        h.Panel.View.OnKey('1', HotkeyModifiers.Control, repeat: true);
        await Harness.UntilAsync(() => Headless.KeysSent > 0);
        await h.SettleAsync();
        h.Panel.View.OnKey('1', HotkeyModifiers.Control, repeat: true);
        await h.SettleAsync(250);
        h.Check(Headless.KeysSent == once, $"a held Ctrl+1 sent {Headless.KeysSent} keys, one paste {once}");
        h.TakeWritten();

        h.Panel.AppWindow.Resize(new(h.Panel.AppWindow.Size.Width - 150, h.Panel.AppWindow.Size.Height));
        await h.ShotAsync("staying-narrow");

        h.Panel.View.ShowItemMenu(list.Items[0], h.Panel.View, new(60, 60));
        await h.SettleAsync();
        h.Check(h.MenuText().Length > 0, "no menu");
        Harness.Call(h.Panel, "PutAwayAfterLaunch");
        await h.SettleAsync();
        h.Check(h.Panel.IsOpen && h.MenuText().Length == 0, "a pinned panel's menu stays when the user goes to another app");
        h.Set(s => s with { KeepPanelOpen = false });
        await h.SettleAsync();
        h.Check(!h.Panel.IsOpen, "no longer pinned, the panel stays although nothing would close it");
    }

    /// <summary>Start stays open beside the panel and gets the paste. It goes when the panel needs the keyboard or finds no room.</summary>
    private static async Task BesideStartAsync(Harness h)
    {
        await RowsAsync(h, 3);
        h.Panel.CloseByUser();
        await h.SettleAsync();
        nint shell = Native.OtherWindow;
        var (screen, scale) = MonitorLookup.FromWindow(shell);
        var start = new ScreenRect(screen.Left, screen.Top + 100, screen.Right - (int)(400 * scale), screen.Bottom);
        var over = ForegroundContext.ForWindow(shell) with { IsShellSurface = true, SearchBounds = start };

        h.App.ShowFlyout(over);
        await h.SettleAsync();
        var (corner, size) = (h.Panel.AppWindow.Position, h.Panel.AppWindow.Size);
        h.Check(h.Panel.TakesKeys && corner.X > start.Right && corner.X + size.Width <= screen.Right, $"beside Start: at {corner.X}, {size.Width} wide, keys {h.Panel.TakesKeys}");
        h.Key(Enter);
        await Harness.UntilAsync(() => Headless.KeysSent > 0);
        await h.SettleAsync();
        h.Check(Headless.Foreground == shell && h.TakeWritten() is not null, "Start's search box got no paste");

        h.App.ShowFlyout(over);
        await h.SettleAsync();
        h.Key('F', HotkeyModifiers.Control);
        await h.SettleAsync();
        h.Check(h.Panel.HasKeyboard && h.App.PasteTarget!.SearchBounds is null, "the panel takes the keyboard while Start is open");
        h.Panel.CloseByUser();
        await h.SettleAsync();

        h.App.ShowFlyout(over with { SearchBounds = screen });
        await h.SettleAsync();
        h.Check(h.Panel.IsOpen && h.App.PasteTarget!.SearchBounds is null, "without room beside it, Start stays open");
    }

    /// <summary>Floating items copy what they show, and the viewer's text and pictures can be used by key.</summary>
    private static async Task FloatingAsync(Harness h)
    {
        await h.AddTextAsync("git status --short && git log --oneline -5", minutesAgo: 1);
        await h.AddTextAsync(string.Join('\n', Enumerable.Range(1, 60).Select(i => $"Line {i} of a note that floats.")));
        var list = (await h.OpenPanelAsync()).View.List;
        long note = list.Selected!.Id;
        h.Key(F4);
        await h.SettleAsync(250);
        h.Check(!h.Panel.IsOpen && Headless.Foreground == Native.OtherWindow, $"when an item floats: the panel is {(h.Panel.IsOpen ? "open" : "closed")}, window {Headless.Foreground:x} has the keyboard");
        await h.App.History.DeleteAsync([note]);
        var floats = Harness.Member<List<Viewer.FloatWindow>>(h.App, "floats");
        await (Task)Harness.Call(floats[0], "CopyAsync")!;
        h.Check(h.TakeWritten()?.StartsWith("Line 1 of a note", StringComparison.Ordinal) == true, "a floating item does not copy what it shows");
        await (Task)Harness.Call(floats[0], "CopyAsync")!;
        await h.SettleAsync();
        var root = (FrameworkElement)floats[0].Content;
        var notes = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Select(popup => popup.Child).OfType<ToolTip>().ToList();
        double top = notes.Count == 0 ? 0 : notes[0].TransformToVisual(root).TransformPoint(default).Y;
        h.Check(notes.Count == 1 && notes[0].Content as string == "Copied" && top >= root.ActualHeight, $"after copying twice there are {notes.Count} notes, '{notes.FirstOrDefault()?.Content}' at {top:0} of {root.ActualHeight:0}");
        await Harness.UntilAsync(() => VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count == 0);
        h.Check(VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count == 0, "the note of a floating item stays");
        await h.OpenPanelAsync();
        h.Key(F4);
        await h.ShotAsync("floats");
        foreach (var one in floats)
        {
            var (wanted, real) = (Harness.Member<FloatRect>(one, "bounds"), one.AppWindow.ClientSize);
            h.Check(real.Width == wanted.Width && real.Height == wanted.Height, $"a floating item is {real.Width} x {real.Height} instead of {wanted.Width} x {wanted.Height}");
        }

        var close = Harness.Find<Button>((FrameworkElement)floats[1].Content, "Close");
        h.Check(close.ActualWidth >= 24 && close.Opacity == 1, "the close button hides");
        Harness.Click(close);
        await h.SettleAsync();
        h.Check(floats.Count == 1, "Close does not close");

        await h.SeedPictureAsync();
        await h.OpenPanelAsync();
        h.Key(0x72);
        await h.SettleAsync(250);
        var picture = h.Panel.Viewer!.View;
        var scroller = Harness.Find<ScrollViewer>(picture, "PictureScroller");
        float before = scroller.ZoomFactor;
        Harness.Call(picture, "ZoomPicture", 1.25, null);
        await h.SettleAsync(150);
        h.Check(scroller.ZoomFactor > before && scroller.IsTabStop, $"zoom {before} then {scroller.ZoomFactor}");
        await h.ShotAsync("viewer-zoomed");
    }

    /// <summary>Alt+F4 closes only the panel; when Windows or another program closes the app's windows, the app ends by itself.</summary>
    private static async Task ClosingAsync(Harness h)
    {
        var settings = await h.OpenSettingsAsync("Shortcuts");
        var recording = (Task)Harness.Call(Harness.Member<SettingsPage>(settings.View, "page"), "RecordAsync", "A shortcut", false)!;
        await h.SettleAsync();
        h.Check(!recording.IsCompleted, "no shortcut is waited for");
        Native.SendClose(settings.Handle);
        await Harness.UntilAsync(() => recording.IsCompleted);
        h.Check(recording.IsCompletedSuccessfully, $"after Settings was closed, waiting for a shortcut is {recording.Status}: its keyboard hook would stay");

        await h.AddTextAsync("something");
        var panel = await h.OpenPanelAsync();
        Native.SendClose(panel.Handle);
        await h.SettleAsync();
        h.Check(!panel.IsOpen, "Alt+F4 leaves the panel open");
        await h.OpenPanelAsync();
        h.Check(panel.IsOpen && h.Panel == panel, "after Alt+F4 the panel does not come back");
        await h.ShotAsync("closing");
        if (h.HasFailed)
        {
            return;
        }

        h.EndsProgram = true;
        await Task.Run(() => Native.SendClose(panel.Handle));
        await Task.Delay(TimeSpan.FromSeconds(10));
        h.EndsProgram = false;
        h.Fail("the app went on for 10 s after another program closed it");
    }

    /// <summary>Windows that open and close for as long as the app runs do not stay in memory.</summary>
    private static async Task ClosedWindowsAsync(Harness h)
    {
        await h.SeedPictureAsync();
        var picture = (await h.App.History.QueryAsync(new() { Limit = 1 }))[0];
        byte[] encoded = (await h.App.GetPictureAsync(picture.Id))!;
        var closed = new List<WeakReference>();
        foreach (string page in new[] { "General", "History", "Privacy", "Shortcuts", "Apps", "About" })
        {
            await OpenAndCloseAsync(page);
        }

        for (int round = 0; round < 20 && closed.Any(window => window.IsAlive); round++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            await h.SettleAsync(100);
        }

        h.Check(!closed.Any(window => window.IsAlive), $"closed, but still in memory: {string.Join(", ", closed.Select(window => window.Target?.GetType().Name).OfType<string>())}");

        async Task OpenAndCloseAsync(string page)
        {
            var settings = await h.OpenSettingsAsync(page);
            Viewer.FloatPicture? shown = page is "General" ? null : new(picture.ImageWidth!.Value, picture.ImageHeight!.Value, encoded);
            h.App.OpenFloat(shown is null ? "a text" : null, false, shown, () => Task.FromResult<string?>(null), new(0, 0, 1000, 800), 1.5, new(100, 100, 200, 200));
            var floating = Harness.Member<List<Viewer.FloatWindow>>(h.App, "floats").Single();
            await h.SettleAsync();
            closed.AddRange([new(settings), new(Harness.Member<object>(settings.View, "page")), new(floating)]);
            settings.Close();
            floating.Close();
            await h.SettleAsync();
        }
    }

    /// <summary>The view window goes from hit to hit in every look of a text, and knows its links.</summary>
    private static async Task FindingAsync(Harness h)
    {
        const string Plan = "# Links\n\nThe [garden plan](https://garden.example/plan) shows the pond.\n\n| Plant | Page |\n|---|---|\n| Rose | [about roses](https://rose.example) |\n| Reed | grows at the pond |";
        await h.AddTextAsync(Plan, minutesAgo: 2);
        await h.AddTextAsync(string.Join('\n', Enumerable.Range(1, 200).Select(i => i % 60 == 0 ? $"Line {i}: the pond freezes." : $"Line {i} of a note.")), minutesAgo: 1);
        var panel = await h.OpenPanelAsync();
        h.Type("pond");
        h.Key(0x72);
        await h.SettleAsync(300);
        Native.PretendFocus(panel.Viewer!.Handle);
        await h.SettleAsync();
        var view = panel.Viewer.View;
        var box = Harness.Find<TextBox>(view, "Box");
        CheckHit("opened from a search", "1 of 3", 60);
        view.OnKey(VirtualKey.Enter, HotkeyModifiers.None, box);
        await h.SettleAsync();
        CheckHit("Enter", "2 of 3", 120);
        await h.ShotAsync("finding");

        view.OnKey(VirtualKey.F, HotkeyModifiers.Control, box);
        await h.SettleAsync();
        var find = Harness.Find<TextBox>(view, "FindBox");
        h.Check(find.FocusState != FocusState.Unfocused && find.SelectedText == "pond", $"Ctrl+F leaves the keyboard elsewhere, with '{find.SelectedText}' selected");
        view.OnKey(VirtualKey.Enter, HotkeyModifiers.None, find);
        await h.SettleAsync();
        CheckHit("Enter in the box", "3 of 3", 180);
        view.OnKey(VirtualKey.Enter, HotkeyModifiers.None, find);
        await h.SettleAsync();
        CheckHit("Enter after the last hit", "1 of 3", 60);
        view.OnKey(VirtualKey.Enter, HotkeyModifiers.Shift, find);
        await h.SettleAsync();
        CheckHit("Shift+Enter", "3 of 3", 180);
        find.Text = "line 7";
        await h.SettleAsync();
        CheckHit("other words", "1 of 11", 7);
        find.Text = "lake";
        await h.SettleAsync();
        h.Check(Count() == "No results", $"without a hit the bar says '{Count()}'");
        await h.ShotAsync("finding-nothing");
        box.Text = "";
        find.Text = "nothing";
        await h.SettleAsync();
        h.Check(Count() == "No results", $"in an empty text the bar says '{Count()}'");
        box.Text = Harness.Member<string>(view, "baseText");
        view.OnKey(VirtualKey.Escape, HotkeyModifiers.None, find);
        await h.SettleAsync();
        h.Check(panel.Viewer.IsOpen && box.FocusState != FocusState.Unfocused, "Esc in the bar does not go back to the text");

        // Editing goes on with the search, and counts what is typed.
        find.Text = "pond";
        view.OnKey(VirtualKey.F2, HotkeyModifiers.None, box);
        await h.SettleAsync();
        view.OnKey(VirtualKey.F, HotkeyModifiers.Control, box);
        await h.SettleAsync();
        CheckHit("editing", "1 of 3", 60);
        await h.ShotAsync("finding-editing");
        box.Text = "a pond, " + box.Text;
        box.Select(8, 0);
        await h.SettleAsync();
        h.Check(Count() == "2 of 4", $"after typing one more the bar says '{Count()}'");
        view.OnKey(VirtualKey.Escape, HotkeyModifiers.None, box);
        await h.SettleAsync();

        panel.OpenViewer(panel.View.List.Items[^1], edit: false);
        await h.SettleAsync(250);
        Harness.Click(Harness.Find<ToggleButton>(view, "FormattedButton"));
        await h.SettleAsync(250);
        var rich = Harness.Tree(view).OfType<RichEditBox>().Single();
        h.Check(Count() == "1 of 2" && rich.Document.Selection.Text == "pond", $"the formatted look has '{rich.Document.Selection.Text}' selected, {Count()}");
        await h.ShotAsync("finding-formatted");
        rich.Document.GetText(TextGetOptions.None, out string text);
        foreach (var (part, link) in new[] { ("garden plan", "https://garden.example/plan"), ("about roses", "https://rose.example/"), ("the pond", null), ("Page", null) })
        {
            var range = rich.Document.GetRange(text.IndexOf(part, StringComparison.Ordinal) + 4, text.IndexOf(part, StringComparison.Ordinal) + 5);
            range.GetRect(PointOptions.ClientCoordinates, out var place, out _);
            var found = (Uri?)Harness.Call(view, "LinkAt", new global::Windows.Foundation.Point(place.X + (place.Width / 2), place.Y + (place.Height / 2)));
            h.Check(found?.AbsoluteUri == link, $"'{part}' at {place} opens {found}");
        }

        var first = rich.Document.GetRange(0, 1);
        var before = first.CharacterFormat.ForegroundColor;
        view.RequestedTheme = ElementTheme.Light;
        await h.SettleAsync(250);
        h.Check(rich.Document.GetRange(0, 1).CharacterFormat.ForegroundColor != before, "another theme keeps the colors of the old one");
        view.RequestedTheme = ElementTheme.Dark;

        await h.ChangeTextAsync(view.Item!.Id, "# Other links\n\n- the pond\n- a last point that is so long that it takes more than one line of this window, and stays indented");
        await h.SettleAsync(400);
        rich = Harness.Tree(view).OfType<RichEditBox>().Single();
        rich.Document.GetText(TextGetOptions.None, out text);
        h.Check(text.StartsWith("Other links\r", StringComparison.Ordinal), $"changed elsewhere, the formatted look still says '{Harness.Short(text)}'");
        await h.ShotAsync("finding-changed");

        string Count() => Harness.Find<TextBlock>(view, "FindCount").Text;

        void CheckHit(string what, string count, int line)
        {
            var scroller = Harness.Tree(box).OfType<ScrollViewer>().First();
            double high = scroller.ExtentHeight / 200;
            double top = scroller.VerticalOffset / high;
            double bottom = (scroller.VerticalOffset + scroller.ViewportHeight) / high;
            h.Check(Count() == count && box.Text[..box.SelectionStart].Count(c => c == '\r') == line - 1 && top <= line - 0.9 && bottom >= line - 0.1,
                $"{what}: {Count()}, '{box.SelectedText}' in line {box.Text[..box.SelectionStart].Count(c => c == '\r') + 1}, the lines {top:0.0} to {bottom:0.0} show");
        }
    }

    /// <summary>The view window goes on with the next item, and the panel goes with it.</summary>
    private static async Task PagingAsync(Harness h)
    {
        await h.AddTextAsync("The oldest one.", minutesAgo: 5);
        await h.AddTextAsync("#336699", minutesAgo: 4);
        await h.AddTextAsync(string.Join('\n', Enumerable.Range(1, 60).Select(i => $"Line {i} of a note.")), minutesAgo: 3);
        await h.SeedPictureAsync(200, 12_000);
        await Demo.AddWritingAsync(h.App, 0xFF202020);
        await Demo.AddWritingAsync(h.App, 0xFFF0F0F0);
        await h.SeedPictureAsync(1600, 900);
        await h.AddTextAsync("The newest one.");
        var panel = await h.OpenPanelAsync();
        await h.ShotAsync("paging-panel");
        h.Key(0x72);
        await h.SettleAsync(250);
        var viewer = panel.Viewer!;
        var view = viewer.View;
        var small = viewer.AppWindow.Size;
        h.Check(!Harness.Find<Button>(view, "PreviousButton").IsEnabled && Harness.Find<Button>(view, "NextButton").IsEnabled, "the buttons are wrong at the newest item");
        await StepAsync(VirtualKey.PageDown, HotkeyModifiers.Control, "paging-picture", picture: true);
        var scroller = Harness.Find<ScrollViewer>(view, "PictureScroller");
        var large = viewer.AppWindow.Size;
        h.Check(large.Width > small.Width && large.Height > small.Height, $"for a picture the window stays {large.Width} x {large.Height}");
        await StepAsync(VirtualKey.Right, HotkeyModifiers.None, "paging-light-writing", picture: true);
        await StepAsync(VirtualKey.Down, HotkeyModifiers.None, "paging-dark-writing", picture: true);
        await StepAsync(VirtualKey.PageDown, HotkeyModifiers.None, "paging-tall", picture: true);
        h.Check(scroller.ScrollableHeight < 1, $"a tall picture is {scroller.ExtentHeight:0} high in {scroller.ViewportHeight:0}, zoom {scroller.ZoomFactor}");
        var tall = viewer.AppWindow.Size;
        view.OnKey(VirtualKey.C, HotkeyModifiers.Control, null);
        await h.SettleAsync();
        h.Check(Headless.Written is { Count: > 0 } && Harness.Find<TextBlock>(view, "Footer").Text == "Copied", $"Ctrl+C on a picture: {Harness.Find<TextBlock>(view, "Footer").Text}");
        Headless.Written = null;
        await StepAsync(VirtualKey.Right, HotkeyModifiers.None, "paging-text", picture: false);
        h.Check(viewer.AppWindow.Size == tall, "for a small text the window gets smaller");

        // A color cannot be viewed, so the item after it is next.
        await StepAsync(VirtualKey.PageDown, HotkeyModifiers.Control, "paging-last", picture: false);
        h.Check(Harness.Find<TextBox>(view, "Box").Text == "The oldest one." && !Harness.Find<Button>(view, "NextButton").IsEnabled, $"'{Harness.Find<TextBox>(view, "Box").Text}' is the last item");
        view.OnKey(VirtualKey.PageDown, HotkeyModifiers.Control, null);
        await h.SettleAsync();
        h.Check(viewer.IsOpen && Harness.Find<TextBox>(view, "Box").Text == "The oldest one.", "behind the last item there is another one");
        viewer.CloseByUser();
        await h.SettleAsync(200);
        h.Check(panel.IsOpen && panel.View.List.Selected?.Entry.Preview == "The oldest one.", $"the panel has '{panel.View.List.Selected?.Entry.Preview}' selected afterwards");

        async Task StepAsync(VirtualKey key, HotkeyModifiers held, string name, bool picture)
        {
            var before = view.Item;
            h.Check(view.OnKey(key, held, null), $"{key} does nothing");
            await h.SettleAsync(300);
            h.Check(view.Item != before && view.IsPicture == picture && panel.View.List.Selected == view.Item, $"{key} shows {Harness.Short(view.Item?.Entry.Preview)}, the panel has {Harness.Short(panel.View.List.Selected?.Entry.Preview)}");
            await h.ShotAsync(name);
        }
    }

    /// <summary>The viewer shows what a search found, another text size keeps the place, and the keyboard stays with the text.</summary>
    private static async Task ReadingAsync(Harness h)
    {
        const int Lines = 200;
        await h.AddTextAsync("# A title\n\nSome **bold** text.");
        await h.AddTextAsync(string.Join('\n', Enumerable.Range(1, Lines).Select(i => $"    public int Value{i} => {i};").Prepend("class Long {").Append("}")), "Code");
        await h.AddTextAsync(string.Join('\n', Enumerable.Range(1, Lines).Select(i => $"Note{i} of a long text.").Prepend("Notes").Append("End")));
        var panel = await h.OpenPanelAsync();
        h.Key('F', HotkeyModifiers.Control);
        Native.PretendFocus(panel.Handle);
        await h.SettleAsync();
        CheckClickBeside(panel.View, "the panel");
        foreach (var (search, colored) in new[] { ("Note150", false), ("Value150", true) })
        {
            h.Type(search);
            h.Key(0x72);
            await h.SettleAsync(500);
            Native.PretendFocus(panel.Viewer!.Handle);
            await h.SettleAsync();
            var view = panel.Viewer.View;
            var found = Seen();
            h.Check(found.First <= 150 && found.Last >= 151 && Selected() == search, $"'{Selected()}' was found in line 151, and the lines {found} show");
            CheckClickBeside(view, "the viewer of " + search);

            await ChangeSizeAsync();
            var larger = Seen();
            h.Check(larger.First <= 150 && larger.Last >= 151 && Selected() == search, $"with another text size '{Selected()}' is selected in line 151, and the lines {larger} show");

            Scroller().ChangeView(null, Scroller().ExtentHeight * 60 / (Lines + 2), null, disableAnimation: true);
            await h.SettleAsync();
            var before = Seen();
            await ChangeSizeAsync();
            var after = Seen();
            h.Check(Math.Abs(before.First - after.First) < 1.5, $"another text size went from the lines {before} to {after}");
            h.Check(Harness.Tree(view).Contains(Focused(view)), $"after another text size the keyboard is at {Focused(view)}");
            Harness.Call(view, "ChangeTextSize", 0);
            await h.ShotAsync(colored ? "reading-code" : "reading");
            panel.Viewer.CloseByUser();
            h.Key(Escape);
            await h.SettleAsync(200);

            async Task ChangeSizeAsync()
            {
                foreach (double step in new[] { 0.1, 0.1, -0.1 })
                {
                    Harness.Call(view, "ChangeTextSize", step);
                    await h.SettleAsync(150);
                }
            }

            Control Text() => colored ? Harness.Tree(view).OfType<RichEditBox>().Single() : Harness.Find<TextBox>(view, "Box");
            ScrollViewer Scroller() => Harness.Tree(Text()).OfType<ScrollViewer>().First();
            string Selected() => Text() is RichEditBox rich ? rich.Document.Selection.Text : ((TextBox)Text()).SelectedText;

            // Every line is as high as the others.
            (double First, double Last) Seen()
            {
                double line = Scroller().ExtentHeight / (Lines + 2);
                return (Math.Round(Scroller().VerticalOffset / line, 1), Math.Round((Scroller().VerticalOffset + Scroller().ViewportHeight) / line, 1));
            }
        }

        panel.OpenViewer(panel.View.List.Items.First(item => item.Entry.Preview.StartsWith("# A title", StringComparison.Ordinal)), edit: false);
        await h.SettleAsync(250);
        foreach (string look in new[] { nameof(TextBox), nameof(RichEditBox), nameof(TextBox) })
        {
            var focused = Focused(panel.Viewer!.View);
            h.Check(focused?.GetType().Name == look, $"with the formatted look switched, the keyboard is at {focused} instead of a {look}");
            Harness.Click(Harness.Find<ToggleButton>(panel.Viewer.View, "FormattedButton"));
            await h.SettleAsync(200);
        }

        // What WinUI does with a click on a tooltip or anything else that takes no keyboard.
        void CheckClickBeside(FrameworkElement view, string name)
        {
            Control? around = null;
            for (var up = VisualTreeHelper.GetParent(view); up is not null; up = VisualTreeHelper.GetParent(up))
            {
                around = up as Control ?? around;
            }

            var before = Focused(view);
            around!.Focus(FocusState.Pointer);
            h.Check(Focused(view) == before && Harness.Tree(view).Contains(before), $"a click beside everything takes the keyboard of {name} from {before} to {Focused(view)}");
        }

        static FrameworkElement? Focused(FrameworkElement view) => Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(view.XamlRoot) as FrameworkElement;
    }

    /// <summary>What was typed into the editor is never lost: saved, kept as a draft, or saved as a new item when the old one is gone.</summary>
    private static async Task EditingAsync(Harness h)
    {
        var list = await RowsAsync(h, 3);
        var item = list.Selected!;
        var box = await OpenAsync();
        box.Text = "qrow 1 changed";
        await h.SettleAsync();
        Harness.Click(Harness.Find<Button>(h.Panel.Viewer!.View, "SaveButton"));
        await h.SettleAsync(250);
        h.Check(!h.Panel.Viewer.IsOpen && h.Panel.IsOpen, "saving did not go back to the panel");
        h.Check(Name(list.Selected) == "qrow 1 changed", $"'{Name(list.Selected)}' is selected after saving");
        h.Check(Rows(list) == "1 changed 2 3", $"after saving: {Rows(list)}");

        item = list.Selected!;
        box = await OpenAsync();
        box.Text = "qrow 1 not saved";
        h.Panel.Viewer.CloseByUser();
        await h.SettleAsync();
        h.Check(await StoredRowsAsync(h) == "1 changed 2 3", "closing the editor saved the text");
        box = await OpenAsync();
        h.Check(box.Text == "qrow 1 not saved", $"the draft came back as '{box.Text}'");
        await h.ShotAsync("editor-draft");

        await h.App.History.DeleteAsync([item.Id]);
        await h.SettleAsync(200);
        await h.ShotAsync("editor-deleted");
        h.Panel.Viewer.CloseByUser();
        await h.SettleAsync(250);
        h.Check(await StoredRowsAsync(h) == "1 not saved 2 3", $"typed into a deleted item: {await StoredRowsAsync(h)}");

        async Task<TextBox> OpenAsync()
        {
            h.Panel.OpenViewer(item, edit: true);
            await h.SettleAsync(200);
            return Harness.Find<TextBox>(h.Panel.Viewer!.View, "Box");
        }
    }

    /// <summary>A smaller limit asks before it deletes, and what was typed in Settings is kept.</summary>
    private static async Task LimitsAsync(Harness h)
    {
        await h.AddTextAsync("qrow old", minutesAgo: 60 * 24 * 40);
        await h.AddTextAsync("qrow new");
        var window = await h.OpenSettingsAsync("History");
        var age = Harness.Find<ComboBox>(window.View, "Keep items for");
        age.SelectedItem = "30 days";
        await h.SettleAsync(250);
        await h.ShotAsync("settings-limit");
        Harness.Click(Harness.InPopup(window.View.XamlRoot, "Cancel"));
        await h.SettleAsync(200);
        h.Check(h.App.Settings.Current.RetentionDays == 0 && (string)age.SelectedItem == "Forever", $"after Cancel: {h.App.Settings.Current.RetentionDays} days, '{age.SelectedItem}'");
        h.Check(await StoredRowsAsync(h) == "new old", "Cancel deleted something");
        age.SelectedItem = "30 days";
        await h.SettleAsync(250);
        Harness.Click(Harness.InPopup(window.View.XamlRoot, "Delete"));
        await h.SettleAsync(400);
        h.Check(h.App.Settings.Current.RetentionDays == 30 && await StoredRowsAsync(h) == "new", $"after Delete: {h.App.Settings.Current.RetentionDays} days, {await StoredRowsAsync(h)}");

        await h.OpenSettingsAsync("Privacy");
        Harness.Find<TextBox>(window.View, "Ignored apps").Text = "keepass\rmy secret app";
        await h.OpenSettingsAsync("General");
        h.Check(string.Join('|', h.App.Settings.Current.IgnoredApps) == "keepass|my secret app", "ignored apps: " + string.Join('|', h.App.Settings.Current.IgnoredApps));
    }

    /// <summary>Settings opens where it was closed, a typed name counts at once, and in a list that changes the keyboard stays at its place.</summary>
    private static async Task RememberingAsync(Harness h)
    {
        var quickPaste = PanelShortcuts.Find(PanelShortcuts.QuickPaste)!;
        h.Set(s => s with
        {
            ExtraOpenHotkeys = ["Ctrl+Alt+Shift+F23", "Ctrl+Alt+Shift+F22"],
            PanelShortcuts = PanelShortcuts.WithoutKey(null, quickPaste, "Ctrl+3"),
        });
        foreach (string text in new[] { "qrow one", "qrow two", "qrow three" })
        {
            await h.App.History.ForgetTextAsync(text, null);
        }

        var window = await h.OpenSettingsAsync("Privacy");
        var names = Harness.Find<TextBox>(window.View, "Ignored apps");
        names.Focus(FocusState.Keyboard);
        names.Text = "keepass";
        await h.SettleAsync(900);
        h.Check(h.App.Settings.Current.IgnoredApps.SequenceEqual(["keepass"]), "a typed name does not count before the box is left");
        await h.ShotAsync("settings-forgotten");

        string[] forgotten = [.. Rows("Allow again").Select(row => row.Title)];
        await PressAsync("Allow again", 1);
        h.Check(Place() == ("Allow again", forgotten[2]), $"after the middle one of three: {Place()}");
        await PressAsync("Allow again", 1);
        h.Check(Place() == ("Allow again", forgotten[0]), $"after the last one of two: {Place()}");
        await PressAsync("Allow again", 0);
        h.Log($"after the only one, the keyboard is at {Place()}");

        await h.OpenSettingsAsync("Shortcuts");
        await h.ShotAsync("settings-shortcuts-several");
        h.Check(Harness.Tree(window.View).OfType<DropDownButton>().Any(b => b.Content is "Ctrl+1, Ctrl+2, Ctrl+4 … Ctrl+9"), "a key that was taken away is not shown as a gap");
        h.Check(Harness.Call(Harness.Member<SettingsPage>(window.View, "page"), "NoteOf", "Win+V") is string { Length: > 0 }, "nothing is said about Win+V in windows of an administrator");
        await PressAsync("Remove", 0);
        h.Check(Place() == ("Remove", "Ctrl+Alt+Shift+F23"), $"after the first shortcut: {Place()}");
        await PressAsync("Remove", 1);
        h.Check(Place() == ("Add…", "Another shortcut"), $"with one shortcut left: {Place()}");

        window.AppWindow.MoveAndResize(new RectInt32(260, 90, 940, 700));
        await h.SettleAsync();
        var (corner, size) = (window.AppWindow.Position, window.AppWindow.Size);
        window.Close();
        await h.SettleAsync();
        var again = await h.OpenSettingsAsync();
        h.Check(again != window && again.AppWindow.Position == corner && again.AppWindow.Size == size, $"Settings was at {corner} with {size} and opened at {again.AppWindow.Position} with {again.AppWindow.Size}");

        async Task PressAsync(string button, int row)
        {
            var pressed = Rows(button)[row].Button;
            pressed.Focus(FocusState.Keyboard);
            Harness.Click(pressed);
            await h.SettleAsync(250);
        }

        List<(Button Button, string Title)> Rows(string button) =>
            [.. Harness.Tree(window.View).OfType<Button>().Where(b => b.Content is string text && text == button).Select(b => (b, TitleOf(b)))];

        (string Button, string Row) Place() =>
            FocusManager.GetFocusedElement(window.View.XamlRoot) is Button { Content: string text } focused ? (text, TitleOf(focused)) : (FocusManager.GetFocusedElement(window.View.XamlRoot)?.GetType().Name ?? "nowhere", string.Empty);

        static string TitleOf(DependencyObject element)
        {
            while (element is not SettingsRow)
            {
                element = VisualTreeHelper.GetParent(element);
            }

            return Harness.Tree(element).OfType<TextBlock>().First().Text;
        }
    }

    /// <summary>The questions of the panel and of Settings.</summary>
    private static async Task BoxesAsync(Harness h, string look)
    {
        await h.SeedDemoAsync();
        var view = (await h.OpenPanelAsync()).View;
        SettingsView? settings = null;
        h.Key(Down);
        h.Key('T', HotkeyModifiers.Control | HotkeyModifiers.Shift);
        await h.SettleAsync();
        await h.ShotAsync("box-title" + look);
        h.Inspect("box-title" + look, view);
        var input = VisualTreeHelper.GetOpenPopupsForXamlRoot(view.XamlRoot).SelectMany(popup => Harness.Tree(popup.Child)).OfType<TextBox>().Single();
        input.Text = "Files for the garden";
        Harness.Click(Named("Save"));
        await h.SettleAsync(200);
        h.Check(view.List.Selected!.Entry.Title == "Files for the garden", $"the title is '{view.List.Selected.Entry.Title}'");

        await PanelBoxAsync("group", () => h.Key('G', HotkeyModifiers.Control), "New group…");
        await PanelBoxAsync("forget", () => h.Key(MenuKey), "Forget forever…");

        Harness.Call(view, "AskForGroup", null, Array.Empty<PanelItem>());
        await h.SettleAsync();
        await h.ShotAsync("box-new-group" + look);
        VisualTreeHelper.GetOpenPopupsForXamlRoot(view.XamlRoot).SelectMany(popup => Harness.Tree(popup.Child)).OfType<TextBox>().Single().Text = "Seeds";
        Harness.Click(Named("Save"));
        await h.SettleAsync(250);
        h.Check(view.List.Query.Group is not null && view.List.Items.Count == 0, "a new group is not opened");
        await h.ShotAsync("box-new-group-open" + look);

        h.Panel.CloseByUser();
        settings = (await h.OpenSettingsAsync("History")).View;
        await SettingsBoxAsync("export", "Export…");
        Harness.Click(Named("Continue"));
        await h.SettleAsync();
        await h.ShotAsync("box-export-problem" + look);
        await CancelAsync();
        await SettingsBoxAsync("clear-settings", "Clear…");
        await CancelAsync();

        await h.OpenSettingsAsync("Apps");
        await h.SettleAsync(200);
        Harness.Click(Harness.Find<DropDownButton>(settings, UiText.Translate("Choose a list")));
        await h.SettleAsync();
        await h.ShotAsync("box-stored-lists" + look);
        Harness.Click(VisualTreeHelper.GetOpenPopupsForXamlRoot(settings.XamlRoot).SelectMany(popup => Harness.Tree(popup.Child)).OfType<MenuFlyoutItem>().First());
        await h.SettleAsync();
        await h.ShotAsync("box-stored" + look);
        h.Inspect("box-stored" + look, settings);
        await CancelAsync();

        FrameworkElement Named(string english) => Harness.InPopup((settings ?? (FrameworkElement)view).XamlRoot, UiText.Translate(english));

        async Task PanelBoxAsync(string name, Action openMenu, string choice)
        {
            openMenu();
            await h.SettleAsync();
            Harness.Click(Named(choice));
            await h.SettleAsync();
            await h.ShotAsync($"box-{name}{look}");
            h.Inspect($"box-{name}{look}", view);
            var box = VisualTreeHelper.GetOpenPopupsForXamlRoot(view.XamlRoot).SelectMany(popup => Harness.Tree(popup.Child)).OfType<FlyoutPresenter>().Single();
            var place = box.TransformToVisual(view).TransformBounds(new Rect(0, 0, box.ActualWidth, box.ActualHeight));
            double content = ((FrameworkElement)box.Content).ActualHeight;
            h.Check(place.Height > content && place.Top >= 0 && place.Bottom <= view.ActualHeight, $"the box '{name}' is cut off: from {place.Top:0} to {place.Bottom:0} of {view.ActualHeight:0}, its content is {content:0} high");
            view.ClosePopups();
            await Harness.UntilAsync(() => !view.HasOpenPopup);
            await h.SettleAsync();
        }

        async Task SettingsBoxAsync(string name, string button)
        {
            Harness.Click(Harness.Find<Button>(settings!, UiText.Translate(button)));
            await h.SettleAsync();
            await h.ShotAsync($"box-{name}{look}");
            h.Inspect($"box-{name}{look}", settings!);
        }

        async Task CancelAsync()
        {
            Harness.Click(Named("Cancel"));
            await h.SettleAsync(200);
        }
    }

    /// <summary>The real bclip asks this program through the pipe.</summary>
    private static async Task BclipAsync(Harness h)
    {
        await h.AddTextAsync("Order the seedlings", minutesAgo: 2);
        await h.AddTextAsync("Repair the greenhouse door", minutesAgo: 1);
        await ExpectAsync(3, "Command-line access is off", "list");

        h.App.Settings.Update(s => s with { EnableCommandLine = true });
        await h.SettleAsync();
        await ExpectAsync(0, "Repair the greenhouse door", "list");
        await ExpectAsync(0, "\"Order the seedlings\"", "search", "seed", "--json");
        await ExpectAsync(1, "", "search", "tractor");
        await ExpectAsync(0, "Order the seedlings", "get", "-r", "2");
        await ExpectAsync(0, "", "put", "From a script: ünï 文");
        h.Check(h.TakeWritten() is "From a script: ünï 文", "bclip put wrote something else to the clipboard");
        await ExpectAsync(0, "From a script: ünï 文", "get");
        await ExpectAsync(0, "", "pin", "-r", "1");
        await ExpectAsync(0, "From a script", "list", "--filter", "pinned");
        await ExpectAsync(0, "", "delete", "1");
        h.Check(await h.App.History.GetEntryAsync(1) is null, "bclip delete left the item");
        await ExpectAsync(0, AppController.Version, "status");

        await ExpectAsync(2, "delete has no option -f", "delete", "-r", "1", "-f", "links");
        await ExpectAsync(2, "\"errorCode\": \"bad_request\"", "list", "--bogus", "--json");
        await ExpectAsync(0, "Item 1 of 2; the next ones: --offset 1", "list", "-n", "1");
        await h.App.History.CreateGroupAsync("To read", GroupIconCatalog.Default.Glyph);
        await ExpectAsync(0, "Put item 2 into", "group", "to read", "2");
        await ExpectAsync(0, "1 item       To read", "groups");
        await ExpectAsync(0, "\"Garden\"", "title", "2", "Garden");
        await ExpectAsync(0, "[Garden] Repair the greenhouse door", "list", "--group", "To read");
        await ExpectAsync(0, "2:title: Garden", "grep", "-i", "garden");

        // Eight are answered at once. The ninth has to wait longer than for an app that is not there; this one lacks the sign that it is.
        using var sign = new Mutex(false, $@"Local\{h.App.Paths.InstanceName}.Instance");
        var waiting = Enumerable.Range(0, 8).Select(_ => ExpectAsync(1, "Nothing new was copied", "wait", "-t", "2")).ToList();
        await h.SettleAsync(1000);
        await ExpectAsync(0, "Repair the greenhouse door", "list");
        await Task.WhenAll(waiting);
        h.Set(s => s with { IsCapturePaused = true });
        await ExpectAsync(3, "Recording is paused", "wait");

        async Task ExpectAsync(int code, string output, params string[] arguments)
        {
            var start = new ProcessStartInfo(Path.GetFullPath("../../../../../../BetterClipboard.Cli/bin/Debug/net10.0-windows/bclip.exe", AppContext.BaseDirectory), arguments)
            {
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using var bclip = Process.Start(start)!;
            var printed = Task.WhenAll(bclip.StandardOutput.ReadToEndAsync(), bclip.StandardError.ReadToEndAsync());
            string all = string.Concat(await printed.WaitAsync(TimeSpan.FromSeconds(30)));
            await bclip.WaitForExitAsync();
            h.Check(bclip.ExitCode == code && all.Contains(output, StringComparison.Ordinal), $"bclip {string.Join(' ', arguments)}: code {bclip.ExitCode}, {all}");
        }
    }

    private static async Task EmptyAsync(Harness h)
    {
        await h.OpenPanelAsync();
        await h.ShotAsync("empty");
    }

    /// <summary>Content that breaks layouts: one endless word, right-to-left text, emoji, blank lines, a huge text.</summary>
    private static async Task EdgesAsync(Harness h)
    {
        await h.AddTextAsync(new string('W', 400), minutesAgo: 9);
        await h.AddTextAsync("\u05e9\u05dc\u05d5\u05dd \u05e2\u05d5\u05dc\u05dd, this is \u05de\u05e2\u05d5\u05e8\u05d1 text", minutesAgo: 8);
        await h.AddTextAsync("\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466 emoji \U0001F680 family", minutesAgo: 7);
        await h.AddTextAsync("\n\n\n   \n\nblank lines first\n\n\nand between", minutesAgo: 6);
        await h.AddTextAsync(string.Join('\n', Enumerable.Range(1, 20000).Select(i => $"{i} line of a very large text that goes on")), "An application with a remarkably long name that never ends", minutesAgo: 5);
        await h.AddTextAsync("#FF8800", minutesAgo: 4);
        await h.AddTextAsync("x", minutesAgo: 3);
        await h.AddTextAsync("\u4f60\u597d\uff0c\u4e16\u754c\u3002\u526a\u8d34\u677f", minutesAgo: 60 * 30);
        var panel = await h.OpenPanelAsync();
        await h.ShotAsync("edges");
        h.Inspect("edges", panel.View);
        h.Key(End, HotkeyModifiers.Control);
        await h.ShotAsync("edges-end");
        panel.AppWindow.Resize(new(100, 100));
        await h.ShotAsync("edges-smallest");
    }

    /// <summary>How long texts take to open for reading and for editing.</summary>
    private static async Task LongAsync(Harness h)
    {
        foreach (int length in new[] { 60_000, 250_000, 900_000 })
        {
            await h.AddTextAsync(string.Concat(Enumerable.Range(1, length / 50).Select(i => $"{i,7} the quick brown fox jumps over the lazy dog\n")));
        }

        var panel = await h.OpenPanelAsync();
        var items = panel.View.List.Items.Reverse().ToList();
        panel.OpenViewer(items[0], edit: false);
        await h.SettleAsync(400);
        foreach (var item in items)
        {
            foreach (bool edit in new[] { false, true })
            {
                var time = System.Diagnostics.Stopwatch.StartNew();
                await panel.Viewer!.ShowAsync(item, edit);
                long shown = time.ElapsedMilliseconds;
                await h.SettleAsync(1);
                h.Log($"{item.Entry.SizeBytes / 2:N0} characters, {(edit ? "edit" : "view")}: open after {shown} ms, idle after {time.ElapsedMilliseconds} ms");
                await h.SettleAsync(200);
                if (edit)
                {
                    time.Restart();
                    Harness.Find<TextBox>(panel.Viewer.View, "Box").SelectedText = "a";
                    await h.SettleAsync(1);
                    h.Log($"    a letter typed into it: {time.ElapsedMilliseconds} ms");
                }
            }
        }
    }

    private static async Task ViewerAsync(Harness h, string look)
    {
        await h.SeedDemoAsync();
        await h.AddTextAsync("{\"name\":\"BetterClipboard\",\"tags\":[\"clipboard\",\"history\"],\"limits\":{\"items\":0,\"days\":0}}", "Code");
        await h.AddTextAsync(string.Join('\n', Enumerable.Range(1, 60).Select(i => $"Line {i}: a longer text, to see how much of it the viewer and the editor show at once.")));
        await h.AddTextAsync("A short note to fix.");
        var panel = await h.OpenPanelAsync();
        foreach (var (name, start) in new[] { ("short", "A short note"), ("long", "Line 1:"), ("code", "{\"name\"") })
        {
            var item = panel.View.List.Items.First(i => i.Entry.Preview.StartsWith(start, StringComparison.Ordinal));
            panel.OpenViewer(item, edit: false);
            await h.ShotAsync($"viewer-{name}{look}");
            h.Inspect($"viewer-{name}{look}", panel.Viewer!.View);
            panel.OpenViewer(item, edit: true);
            await h.ShotAsync($"editor-{name}{look}");
            h.Inspect($"editor-{name}{look}", panel.Viewer.View);
            panel.Viewer.CloseByUser();
            await h.SettleAsync();
        }

        h.Type("limits");
        h.Key(0x72);
        await h.SettleAsync(500);
        string found = Harness.Tree(panel.Viewer!.View).OfType<RichEditBox>().Single().Document.Selection.Text;
        h.Check(found == "limits", $"View does not show the match in colored text: '{found}'");
        panel.Viewer.CloseByUser();
        h.Key(Escape);
        await h.SettleAsync(200);

        panel.OpenViewer(panel.View.List.Items.First(i => i.Kind == ClipKind.Image), edit: false);
        await h.ShotAsync("viewer-picture" + look);
        h.Inspect("viewer-picture" + look, panel.Viewer!.View);
        var scroller = Harness.Find<ScrollViewer>(panel.Viewer.View, "PictureScroller");
        double shown = Harness.Find<Image>(panel.Viewer.View, "Picture").ActualWidth * scroller.ZoomFactor;
        h.Check(scroller.ActualWidth - shown < 1, $"a picture of {shown:0.#} leaves a strip in a window of {scroller.ActualWidth:0.#}");
    }

    private static async Task SettingsAsync(Harness h, string look)
    {
        await h.SeedDemoAsync();
        foreach (string page in new[] { "General", "History", "Privacy", "Shortcuts", "Apps", "About" })
        {
            var window = await h.OpenSettingsAsync(page);
            await h.ShotAsync($"settings-{page.ToLowerInvariant()}{look}");
            var scroller = Harness.Find<ScrollViewer>(window.View, "Scroller");
            await h.WholeAsync($"settings-{page.ToLowerInvariant()}-whole{look}", (Microsoft.UI.Xaml.Controls.Panel)scroller.Content);
            h.Inspect($"settings-{page.ToLowerInvariant()}{look}", window.View);
        }
    }
}
