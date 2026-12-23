using System.Numerics;

namespace BetterClipboard.Core.Input;

/// <param name="Id">The name it is saved under in the settings; never changes.</param>
/// <param name="ShiftVariant">Its keys work with Shift too, and mean plain text then.</param>
/// <param name="ImplicitChords">Keys that always do it and are not shown.</param>
/// <param name="Numbered">The place of a key in the list says which item it means, so one that is taken away leaves an empty text there.</param>
public sealed record PanelAction(
    string Id,
    string Label,
    IReadOnlyList<string> DefaultChords,
    bool ShiftVariant = false,
    IReadOnlyList<string>? ImplicitChords = null,
    bool Numbered = false);

public enum PanelKeyOutcome
{
    Act = 0,
    LeaveToText = 1,
    ClearSearch = 2,
    CopySearchText = 3,
}

/// <param name="CaretAtEnd">Nothing in the search box is right of its text cursor.</param>
/// <param name="Focusless">The panel takes single keys from the app that keeps the keyboard, so its search box has no text cursor.</param>
/// <param name="Steering">The last keys moved through the list or the tabs, not through the text.</param>
public readonly record struct PanelKeyContext(
    bool SearchEmpty, bool SearchAllSelected, bool SearchHasSelection, bool CaretAtEnd, bool Focusless, bool Steering = false);

/// <summary>Everything the panel does by key, and the keys for it: the normal ones or the user's.</summary>
public static class PanelShortcuts
{
    public const string Paste = "Paste";
    public const string QuickPaste = "QuickPaste";
    public const string CopyOnly = "CopyOnly";
    public const string Tidy = "Tidy";
    public const string CopyTidy = "CopyTidy";
    public const string View = "View";
    public const string Edit = "Edit";
    public const string Float = "Float";
    public const string Pin = "Pin";
    public const string Grouping = "Groups";
    public const string Title = "Title";
    public const string Menu = "Menu";
    public const string Delete = "Delete";
    public const string Undo = "Undo";
    public const string DeleteListed = "DeleteListed";
    public const string MoveDown = "MoveDown";
    public const string MoveUp = "MoveUp";
    public const string PageDown = "PageDown";
    public const string PageUp = "PageUp";
    public const string First = "FirstCard";
    public const string Last = "LastCard";
    public const string ExtendDown = "ExtendDown";
    public const string ExtendUp = "ExtendUp";
    public const string NextTab = "NextTab";
    public const string PreviousTab = "PreviousTab";
    public const string FocusSearch = "FocusSearch";
    public const string PasteIntoSearch = "PasteIntoSearch";
    public const string MatchCase = "MatchCase";
    public const string WholeWord = "WholeWord";
    public const string Regex = "Regex";
    public const string Fuzzy = "Fuzzy";
    public const string Pinyin = "Pinyin";
    public const string More = "More";
    public const string ClearHistory = "ClearHistory";
    public const string PauseRecording = "PauseRecording";
    public const string KeepOpen = "KeepOpen";
    public const string OpenSettings = "OpenSettings";
    public const string Close = "Close";

    public static IReadOnlyList<(string Title, IReadOnlyList<PanelAction> Actions)> Groups { get; } =
    [
        ("Selected item",
        [
            new(Paste, "Paste", ["Enter"], ShiftVariant: true, ImplicitChords: ["Ctrl+Enter", "Ctrl+Shift+Enter"]),
            new(CopyOnly, "Copy only", ["Ctrl+C"]),
            new(Tidy, "Tidy (a picture: Paste text)", ["Ctrl+T"]),
            new(CopyTidy, "Copy tidy (a picture: Copy text)", ["Ctrl+Shift+C"]),
            new(View, "View", ["F3"]),
            new(Edit, "Edit", ["F2"]),
            new(Float, "Float on screen", ["F4"]),
            new(Pin, "Pin", ["Ctrl+P"]),
            new(Grouping, "Groups", ["Ctrl+G"]),
            new(Title, "Title", ["Ctrl+Shift+T"]),
            new(Menu, "Menu", ["Apps", "Shift+F10"]),
            new(Delete, "Delete", ["Delete", "Ctrl+D"], ImplicitChords: ["Shift+Delete"]),
        ]),
        ("List",
        [
            new(QuickPaste, "Paste item 1 to 9", ["Ctrl+1", "Ctrl+2", "Ctrl+3", "Ctrl+4", "Ctrl+5", "Ctrl+6", "Ctrl+7", "Ctrl+8", "Ctrl+9"], ShiftVariant: true, Numbered: true),
            new(MoveDown, "Next item", ["Down"]),
            new(MoveUp, "Previous item", ["Up"]),
            new(ExtendDown, "Select more, down", ["Shift+Down"]),
            new(ExtendUp, "Select more, up", ["Shift+Up"]),
            new(PageDown, "Page down", ["PageDown"]),
            new(PageUp, "Page up", ["PageUp"]),
            new(First, "First item", ["Ctrl+Home"]),
            new(Last, "Last item", ["Ctrl+End"]),
            new(NextTab, "Next tab", ["Tab", "Ctrl+Tab", "Right"]),
            new(PreviousTab, "Previous tab", ["Shift+Tab", "Ctrl+Shift+Tab", "Left"]),
            new(Undo, "Undo deleting", ["Ctrl+Z"]),
            new(DeleteListed, "Delete all listed", ["Ctrl+Shift+D"]),
        ]),
        ("Search",
        [
            new(FocusSearch, "Search box", ["/", "Ctrl+F"]),
            new(PasteIntoSearch, "Paste into the search box", ["Ctrl+V"]),
            new(MatchCase, "Match case", ["Alt+C"]),
            new(WholeWord, "Match whole word", ["Alt+W"]),
            new(Regex, "Use regular expression", ["Alt+E"]),
            new(Fuzzy, "Fuzzy search", ["Alt+F"]),
            new(Pinyin, "Search Chinese by pinyin", ["Alt+P"]),
        ]),
        ("Panel",
        [
            new(More, "More", ["F10"]),
            new(ClearHistory, "Clear history", ["Ctrl+Shift+Delete"]),
            new(PauseRecording, "Pause recording", ["Ctrl+Shift+R"]),
            new(KeepOpen, "Keep the panel open", ["Ctrl+Shift+P"]),
            new(OpenSettings, "Settings", ["Ctrl+,"]),
            new(Close, "Clear the search, then close", ["Esc"]),
        ]),
    ];

    public static IReadOnlyList<PanelAction> All { get; } = [.. Groups.SelectMany(group => group.Actions)];

    /// <summary>
    /// Finds out which of an action's keys were pressed. What is held on top of them asks for more: plain text with Shift, running
    /// a command with Ctrl. Keys that have Shift or Ctrl themselves mean the plain action.
    /// </summary>
    /// <returns>The place of the keys among the action's own, or -1.</returns>
    public static (int Index, HotkeyModifiers OnTop) Pressed(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides, string actionId, HotkeyModifiers held, uint virtualKey)
    {
        (int Index, HotkeyModifiers OnTop) closest = (-1, held);
        var chords = ChordsOf(overrides, Find(actionId)!);
        for (int i = 0; i < chords.Count; i++)
        {
            if (HotkeyGesture.TryParseChord(chords[i], out var chord) && chord.VirtualKey == virtualKey && (chord.Modifiers & ~held) == 0
                && (closest.Index < 0 || BitOperations.PopCount((uint)(held & ~chord.Modifiers)) < BitOperations.PopCount((uint)closest.OnTop)))
            {
                closest = (i, held & ~chord.Modifiers);
            }
        }

        return closest;
    }

    /// <summary>The key that, pressed now, pastes the item at each place, from the first one on; null where there is none. It takes a held one.</summary>
    public static IReadOnlyList<string?> ItemKeys(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides, HotkeyModifiers held)
    {
        var map = Build(overrides);
        return [.. ChordsOf(overrides, Find(QuickPaste)!).Select((text, place) =>
            HotkeyGesture.TryParseChord(text, out var chord) && chord.Modifiers != HotkeyModifiers.None
            && map.Find(held, chord.VirtualKey) == QuickPaste && Pressed(overrides, QuickPaste, held, chord.VirtualKey).Index == place
                ? new HotkeyGesture(HotkeyModifiers.None, chord.VirtualKey).ToString()
                : null)];
    }

    public static PanelAction? Find(string? id) => All.FirstOrDefault(action => action.Id == id);

    /// <summary>The one way a chord is written; null when it is none.</summary>
    public static string? Canonical(string? text) => HotkeyGesture.TryParseChord(text, out var chord) ? chord.ToString() : null;

    /// <summary>Keeps only the actions whose keys are readable and not the normal ones. An empty list stays: that action has no keys.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Normalize(IReadOnlyDictionary<string, IReadOnlyList<string>>? stored)
    {
        var kept = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var action in All)
        {
            if (stored is null || !stored.TryGetValue(action.Id, out var texts) || texts is null)
            {
                continue;
            }

            var seen = new HashSet<string>();
            var chords = texts.Select(text => Canonical(text) is { } chord && seen.Add(chord) ? chord : string.Empty).ToList();
            int end = chords.FindLastIndex(chord => chord.Length > 0) + 1;
            chords = [.. chords.Take(end).Where(chord => action.Numbered || chord.Length > 0)];
            if ((chords.Count > 0 || texts.All(string.IsNullOrEmpty)) && !chords.SequenceEqual(action.DefaultChords.Select(Canonical)))
            {
                kept[action.Id] = chords;
            }
        }

        return kept;
    }

    public static IReadOnlyList<string> ChordsOf(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides, PanelAction action) =>
        overrides is not null && overrides.TryGetValue(action.Id, out var own) ? own : action.DefaultChords;

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> With(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides, string actionId, IReadOnlyList<string> chords)
    {
        var changed = Copy(overrides);
        changed[actionId] = chords;
        return Normalize(changed);
    }

    /// <summary>Gives an action one more key; a numbered one gets it for the first item that has none.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> WithKey(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides, PanelAction action, string chord)
    {
        List<string> chords = [.. ChordsOf(overrides, action)];
        int gap = chords.IndexOf(string.Empty);
        if (gap < 0)
        {
            chords.Add(chord);
        }
        else
        {
            chords[gap] = chord;
        }

        return With(overrides, action.Id, chords);
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> WithoutKey(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides, PanelAction action, string chord) =>
        With(overrides, action.Id, [.. ChordsOf(overrides, action).Select(other => other == chord ? string.Empty : other)]);

    /// <summary>Gives an action its normal keys back.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Without(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides, string actionId)
    {
        var changed = Copy(overrides);
        changed.Remove(actionId);
        return Normalize(changed);
    }

    /// <summary>The other action a chord already does.</summary>
    public static PanelAction? ClashWith(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides, string actionId, string chord) =>
        HotkeyGesture.TryParseChord(chord, out var gesture) && Build(overrides).Find(gesture.Modifiers, gesture.VirtualKey) is { } owner && owner != actionId
            ? Find(owner)
            : null;

    public static PanelShortcutMap Build(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides) => new(overrides);

    private static Dictionary<string, IReadOnlyList<string>> Copy(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides) =>
        overrides is null ? [] : new(overrides);
}

/// <summary>Finds the action of a pressed key.</summary>
public sealed class PanelShortcutMap
{
    private const HotkeyModifiers Known = HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift;

    private readonly Dictionary<(HotkeyModifiers, uint), string> byChord = [];

    public PanelShortcutMap(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides)
    {
        foreach (var action in PanelShortcuts.All)
        {
            foreach (string text in PanelShortcuts.ChordsOf(overrides, action))
            {
                Add(text, action.Id);
            }
        }

        // After the keys someone chose, so that these never take one away.
        foreach (var action in PanelShortcuts.All)
        {
            foreach (string text in action.ImplicitChords ?? [])
            {
                Add(text, action.Id);
            }

            if (action.ShiftVariant)
            {
                foreach (string text in PanelShortcuts.ChordsOf(overrides, action))
                {
                    Add(text, action.Id, HotkeyModifiers.Shift);
                }
            }
        }
    }

    public string? Find(HotkeyModifiers held, uint virtualKey) =>
        (held & ~Known) == 0 && byChord.TryGetValue((held, virtualKey), out string? id) ? id : null;

    private void Add(string text, string id, HotkeyModifiers extra = HotkeyModifiers.None)
    {
        if (HotkeyGesture.TryParseChord(text, out var chord))
        {
            byChord.TryAdd((chord.Modifiers | extra, chord.VirtualKey), id);
        }
    }
}

/// <summary>Settles whether a key acts on the list or belongs to the text in the search box.</summary>
public static class PanelKeyRules
{
    private const uint LeftArrow = 0x25;
    private const uint RightArrow = 0x27;
    private const uint DeleteKey = 0x2E;

    public static PanelKeyOutcome Decide(string actionId, HotkeyModifiers held, uint virtualKey, PanelKeyContext context)
    {
        if (actionId == PanelShortcuts.CopyOnly)
        {
            return !context.SearchHasSelection && !context.SearchAllSelected ? PanelKeyOutcome.Act
                : context.Focusless ? PanelKeyOutcome.CopySearchText
                : PanelKeyOutcome.LeaveToText;
        }

        if ((held & (HotkeyModifiers.Control | HotkeyModifiers.Alt)) != 0)
        {
            return PanelKeyOutcome.Act;
        }

        if (virtualKey == DeleteKey)
        {
            return (held & HotkeyModifiers.Shift) != 0 || context.SearchEmpty || (context.CaretAtEnd && !context.SearchHasSelection) ? PanelKeyOutcome.Act
                : context.Focusless ? PanelKeyOutcome.ClearSearch
                : PanelKeyOutcome.LeaveToText;
        }

        bool movesTheCursor = virtualKey is LeftArrow or RightArrow && !context.Focusless && !context.Steering;
        bool isForText = movesTheCursor || HotkeyGesture.KindOf(virtualKey) == HotkeyKeyKind.Typing;
        return isForText && !context.SearchEmpty ? PanelKeyOutcome.LeaveToText : PanelKeyOutcome.Act;
    }
}
