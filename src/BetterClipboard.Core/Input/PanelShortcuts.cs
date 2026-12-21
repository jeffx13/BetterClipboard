using BetterClipboard.Windows.Input;

namespace BetterClipboard.Core.Input;

public sealed record PanelAction(
    string Id,
    string Label,
    IReadOnlyList<string> DefaultChords,
    bool ShiftVariant = false,
    IReadOnlyList<string>? ImplicitChords = null);

public enum PanelKeyOutcome
{
    Act = 0,
    LeaveToText = 1,
    ClearSearch = 2,
    CopySearchText = 3,
}

public readonly record struct PanelKeyContext(bool SearchEmpty, bool SearchAllSelected, bool SearchHasSelection, bool Focusless);

public static class PanelShortcuts
{
    public const string Paste = "Paste";
    public const string Close = "Close";
    public const string Delete = "Delete";
    public const string CopyOnly = "CopyOnly";
    public const string PasteIntoSearch = "PasteIntoSearch";
    public const string FocusSearch = "FocusSearch";
    public const string NextTab = "NextTab";
    public const string PreviousTab = "PreviousTab";
    public const string FirstCard = "FirstCard";
    public const string LastCard = "LastCard";
    public const string MoveDown = "MoveDown";
    public const string MoveUp = "MoveUp";
    public const string ExtendDown = "ExtendDown";
    public const string ExtendUp = "ExtendUp";
    public const string PageDown = "PageDown";
    public const string PageUp = "PageUp";
    public const string ArrowRight = "ArrowRight";
    public const string ArrowLeft = "ArrowLeft";
    public const string QuickPaste = "QuickPaste";
    public const string Pin = "Pin";
    public const string Groups = "Groups";
    public const string View = "View";
    public const string Float = "Float";
    public const string Edit = "Edit";
    public const string Title = "Title";
    public const string Tidy = "Tidy";
    public const string CopyTidy = "CopyTidy";
    public const string DeleteListed = "DeleteListed";
    public const string MatchCase = "MatchCase";
    public const string WholeWord = "WholeWord";
    public const string Regex = "Regex";
    public const string Pinyin = "Pinyin";
    public const string Fuzzy = "Fuzzy";
    public const string Menu = "Menu";

    public static IReadOnlyList<PanelAction> All { get; } =
    [
        new(Paste, "Paste", ["Enter", "Ctrl+Enter"], ShiftVariant: true),
        new(CopyOnly, "Copy only", ["Ctrl+C"]),
        new(PasteIntoSearch, "Paste into the search box", ["Ctrl+V"]),
        new(Delete, "Delete", ["Delete", "Ctrl+D"], ImplicitChords: ["Shift+Delete"]),
        new(Close, "Clear the search, then close", ["Esc"]),
        new(MoveDown, "Next card", ["Down"]),
        new(MoveUp, "Previous card", ["Up"]),
        new(ExtendDown, "Select more cards, down", ["Shift+Down"]),
        new(ExtendUp, "Select more cards, up", ["Shift+Up"]),
        new(PageDown, "Page down", ["PageDown"]),
        new(PageUp, "Page up", ["PageUp"]),
        new(FirstCard, "First card", ["Ctrl+Home"]),
        new(LastCard, "Last card", ["Ctrl+End"]),
        new(NextTab, "Next tab", ["Tab", "Ctrl+Tab"]),
        new(PreviousTab, "Previous tab", ["Shift+Tab", "Ctrl+Shift+Tab"]),
        new(ArrowRight, "Next tab (arrow)", ["Right"]),
        new(ArrowLeft, "Previous tab (arrow)", ["Left"]),
        new(FocusSearch, "Search box", ["/", "Ctrl+F"]),
        new(QuickPaste, "Paste card 1 to 9", ["Ctrl+1", "Ctrl+2", "Ctrl+3", "Ctrl+4", "Ctrl+5", "Ctrl+6", "Ctrl+7", "Ctrl+8", "Ctrl+9"], ShiftVariant: true),
        new(Pin, "Pin", ["Ctrl+P"]),
        new(Groups, "Groups", ["Ctrl+G"]),
        new(View, "View", ["F3"]),
        new(Float, "Float on screen", ["F4"]),
        new(Edit, "Edit", ["F2"]),
        new(Title, "Title", ["Ctrl+Shift+T"]),
        new(Tidy, "Tidy (a picture: Text)", ["Ctrl+T"]),
        new(CopyTidy, "Copy tidy (a picture: Copy text)", ["Ctrl+Shift+C"]),
        new(DeleteListed, "Delete all listed", ["Ctrl+Shift+D"]),
        new(MatchCase, "Match case", ["Alt+C"]),
        new(WholeWord, "Match whole word", ["Alt+W"]),
        new(Regex, "Use regular expression", ["Alt+E"]),
        new(Pinyin, "Search Chinese by pinyin", ["Alt+P"]),
        new(Fuzzy, "Fuzzy search", ["Alt+F"]),
        new(Menu, "Card menu", ["Apps", "Shift+F10"]),
    ];

    public static PanelAction? Find(string? id) => All.FirstOrDefault(action => action.Id == id);

    public static string? Canonical(string? text) => HotkeyGesture.TryParseChord(text, out var chord) ? chord.ToString() : null;

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Normalize(IReadOnlyDictionary<string, IReadOnlyList<string>>? stored)
    {
        var kept = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var action in All)
        {
            if (stored is null || !stored.TryGetValue(action.Id, out var texts) || texts is null)
            {
                continue;
            }

            var chords = texts.Select(Canonical).OfType<string>().Distinct().ToList();
            if ((chords.Count > 0 || texts.Count == 0) && !chords.SequenceEqual(action.DefaultChords))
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

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Without(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides, string actionId)
    {
        var changed = Copy(overrides);
        changed.Remove(actionId);
        return Normalize(changed);
    }

    public static PanelAction? ClashWith(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides, string actionId, string chord) =>
        HotkeyGesture.TryParseChord(chord, out var gesture) && Build(overrides).Find(gesture.Modifiers, gesture.VirtualKey) is { } owner && owner != actionId
            ? Find(owner)
            : null;

    public static PanelShortcutMap Build(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides) => new(overrides);

    private static Dictionary<string, IReadOnlyList<string>> Copy(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides) =>
        overrides is null ? [] : new(overrides);
}

public sealed class PanelShortcutMap
{
    private const HotkeyModifiers Known = HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift;

    private readonly Dictionary<(HotkeyModifiers, uint), string> byChord = [];

    public PanelShortcutMap(IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides)
    {
        foreach (var action in PanelShortcuts.All)
        {
            foreach (var text in PanelShortcuts.ChordsOf(overrides, action))
            {
                Add(text, action.Id);
            }
        }

        foreach (var action in PanelShortcuts.All)
        {
            foreach (var text in action.ImplicitChords ?? [])
            {
                Add(text, action.Id);
            }

            if (action.ShiftVariant)
            {
                foreach (var text in PanelShortcuts.ChordsOf(overrides, action))
                {
                    Add(text, action.Id, HotkeyModifiers.Shift);
                }
            }
        }
    }

    public string? Find(HotkeyModifiers held, uint virtualKey) =>
        (held & ~Known) == 0 && byChord.TryGetValue((held, virtualKey), out var id) ? id : null;

    private void Add(string text, string id, HotkeyModifiers extra = HotkeyModifiers.None)
    {
        if (HotkeyGesture.TryParseChord(text, out var chord))
        {
            byChord.TryAdd((chord.Modifiers | extra, chord.VirtualKey), id);
        }
    }
}

public static class PanelKeyRules
{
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

        if (virtualKey == 0x2E)
        {
            return (held & HotkeyModifiers.Shift) != 0 || context.SearchEmpty ? PanelKeyOutcome.Act
                : context.Focusless && context.SearchAllSelected ? PanelKeyOutcome.ClearSearch
                : PanelKeyOutcome.LeaveToText;
        }

        return HotkeyGesture.KindOf(virtualKey) == HotkeyKeyKind.Typing && !context.SearchEmpty ? PanelKeyOutcome.LeaveToText : PanelKeyOutcome.Act;
    }
}
