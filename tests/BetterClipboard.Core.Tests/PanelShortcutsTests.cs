using BetterClipboard.Core.Input;
using BetterClipboard.Core.Settings;

namespace BetterClipboard.Core.Tests;

public sealed class PanelShortcutsTests
{
    private const HotkeyModifiers None = HotkeyModifiers.None;
    private const HotkeyModifiers Ctrl = HotkeyModifiers.Control;
    private const HotkeyModifiers Shift = HotkeyModifiers.Shift;
    private const HotkeyModifiers Alt = HotkeyModifiers.Alt;
    private const uint Tab = 0x09;
    private const uint Enter = 0x0D;
    private const uint Left = 0x25;
    private const uint Down = 0x28;
    private const uint Delete = 0x2E;
    private const uint F5 = 0x74;
    private const uint Slash = 0xBF;

    private static readonly PanelKeyContext Empty = new(SearchEmpty: true, SearchAllSelected: false, SearchHasSelection: false, CaretAtEnd: true, Focusless: false);
    private static readonly PanelKeyContext Typing = Empty with { SearchEmpty = false, CaretAtEnd = false };
    private static readonly PanelKeyContext Typed = Typing with { CaretAtEnd = true };
    private static readonly PanelKeyContext Selected = Typing with { SearchHasSelection = true };
    private static readonly PanelKeyContext TypedFocusless = Typing with { Focusless = true };
    private static readonly PanelKeyContext AllSelectedFocusless = TypedFocusless with { SearchAllSelected = true };

    public static TheoryData<string, HotkeyModifiers, uint, PanelKeyContext, PanelKeyOutcome> Decisions => new()
    {
        { PanelShortcuts.Delete, None, Delete, Empty, PanelKeyOutcome.Act },
        { PanelShortcuts.Delete, None, Delete, Typing, PanelKeyOutcome.LeaveToText },
        { PanelShortcuts.Delete, None, Delete, Typed, PanelKeyOutcome.Act },
        { PanelShortcuts.Delete, None, Delete, Selected, PanelKeyOutcome.LeaveToText },
        { PanelShortcuts.Delete, None, Delete, AllSelectedFocusless, PanelKeyOutcome.ClearSearch },
        { PanelShortcuts.Delete, Shift, Delete, Typing, PanelKeyOutcome.Act },
        { PanelShortcuts.Delete, Ctrl, 'D', Typing, PanelKeyOutcome.Act },
        { PanelShortcuts.FocusSearch, None, Slash, Empty, PanelKeyOutcome.Act },
        { PanelShortcuts.FocusSearch, None, Slash, TypedFocusless, PanelKeyOutcome.LeaveToText },
        { PanelShortcuts.CopyOnly, Ctrl, 'C', Typing, PanelKeyOutcome.Act },
        { PanelShortcuts.CopyOnly, Ctrl, 'C', Selected, PanelKeyOutcome.LeaveToText },
        { PanelShortcuts.CopyOnly, Ctrl, 'C', AllSelectedFocusless, PanelKeyOutcome.CopySearchText },
        { PanelShortcuts.NextTab, None, Tab, Selected, PanelKeyOutcome.Act },
        { PanelShortcuts.PreviousTab, None, Left, Empty, PanelKeyOutcome.Act },
        { PanelShortcuts.PreviousTab, None, Left, Typing, PanelKeyOutcome.LeaveToText },
        { PanelShortcuts.PreviousTab, None, Left, Typing with { Steering = true }, PanelKeyOutcome.Act },
        { PanelShortcuts.PreviousTab, None, Left, TypedFocusless, PanelKeyOutcome.Act },
        { PanelShortcuts.MoveDown, None, Down, Selected, PanelKeyOutcome.Act },
        { PanelShortcuts.Paste, None, Enter, Selected, PanelKeyOutcome.Act },
        { PanelShortcuts.Pin, None, 'X', Typing, PanelKeyOutcome.LeaveToText },
    };

    [Fact]
    public void NormalKeys_AreReadable_AndEachDoesOneThing()
    {
        var map = PanelShortcuts.Build(null);
        foreach (var action in PanelShortcuts.All)
        {
            foreach (string chord in action.DefaultChords)
            {
                Assert.Equal(chord, PanelShortcuts.Canonical(chord));
                HotkeyGesture.TryParseChord(chord, out var gesture);
                Assert.Equal(action.Id, map.Find(gesture.Modifiers, gesture.VirtualKey));
            }
        }

        Assert.Equal(PanelShortcuts.All.Count, PanelShortcuts.All.Select(action => action.Id).Distinct().Count());
    }

    [Theory]
    [InlineData(Shift, Enter, PanelShortcuts.Paste)]
    [InlineData(Ctrl, Enter, PanelShortcuts.Paste)]
    [InlineData(Ctrl | Shift, Enter, PanelShortcuts.Paste)]
    [InlineData(Ctrl | Shift, '9', PanelShortcuts.QuickPaste)]
    [InlineData(Shift, Delete, PanelShortcuts.Delete)]
    [InlineData(Shift, Tab, PanelShortcuts.PreviousTab)]
    [InlineData(Ctrl | Shift, 'V', null)]
    [InlineData(Ctrl | Alt, Delete, null)]
    [InlineData(HotkeyModifiers.Win, Tab, null)]
    [InlineData(Alt, Tab, null)]
    public void Find_TakesShiftAsPlainText_AndNothingElse(HotkeyModifiers held, uint key, string? expected) => Assert.Equal(expected, Find(held, key));

    [Fact]
    public void OwnKeys_ReplaceTheNormalOnes()
    {
        var own = PanelShortcuts.With(null, PanelShortcuts.Delete, ["Ctrl+Delete"]);
        Assert.Equal(PanelShortcuts.Delete, Find(Ctrl, Delete, own));
        Assert.Null(Find(None, Delete, own));
        Assert.Null(Find(Ctrl, 'D', own));
        Assert.Equal(PanelShortcuts.CopyOnly, Find(Ctrl, 'C', own));

        var none = PanelShortcuts.With(null, PanelShortcuts.Pin, []);
        Assert.Null(Find(Ctrl, 'P', none));
        Assert.Empty(PanelShortcuts.With(none, PanelShortcuts.Pin, ["ctrl + p"]));
        Assert.Empty(PanelShortcuts.Without(none, PanelShortcuts.Pin));
    }

    /// <summary>Shift asks for plain text and Ctrl runs a command only on top of the keys themselves.</summary>
    [Fact]
    public void Pressed_TellsTheKeysFromWhatIsHeldOnTop()
    {
        Assert.Equal((0, Shift), Pressed(PanelShortcuts.Paste, Shift, Enter));
        Assert.Equal((0, Ctrl | Shift), Pressed(PanelShortcuts.Paste, Ctrl | Shift, Enter));
        Assert.Equal((2, None), Pressed(PanelShortcuts.QuickPaste, Ctrl, '3'));
        Assert.Equal((2, Shift), Pressed(PanelShortcuts.QuickPaste, Ctrl | Shift, '3'));

        Assert.Equal((0, None), Pressed(PanelShortcuts.Paste, Ctrl | Shift, 'V', "Ctrl+Shift+V"));
        Assert.Equal((-1, Ctrl), Pressed(PanelShortcuts.Paste, Ctrl, Enter, "Ctrl+Shift+V"));
        Assert.Equal((0, None), Pressed(PanelShortcuts.QuickPaste, None, F5, "F5", "Shift+F5"));
        Assert.Equal((1, None), Pressed(PanelShortcuts.QuickPaste, Shift, F5, "F5", "Shift+F5"));

        static (int, HotkeyModifiers) Pressed(string action, HotkeyModifiers held, uint key, params string[] own) =>
            PanelShortcuts.Pressed(own.Length == 0 ? null : PanelShortcuts.With(null, action, own), action, held, key);
    }

    /// <summary>Without Ctrl+3, Ctrl+4 still pastes the fourth item.</summary>
    [Fact]
    public void ItemKeys_AreThoseThatWouldPasteNow()
    {
        Assert.Equal(["1", "2", "3", "4", "5", "6", "7", "8", "9"], Shown(Ctrl));
        Assert.Equal(["1", "2", "3", "4", "5", "6", "7", "8", "9"], Shown(Ctrl | Shift));
        Assert.All([.. Shown(None), .. Shown(Shift), .. Shown(Ctrl | HotkeyModifiers.Alt), .. Shown(Ctrl | HotkeyModifiers.Win)], Assert.Null);

        // Own keys: a gap, one without anything to hold, and one that means another item once Shift is held, too.
        Assert.Equal(["1", null, null, "Q", null], Shown(Ctrl, "Ctrl+1", "", "F5", "Ctrl+Q", "Ctrl+Shift+Q"));
        Assert.Equal(["1", null, null, null, "Q"], Shown(Ctrl | Shift, "Ctrl+1", "", "F5", "Ctrl+Q", "Ctrl+Shift+Q"));

        static IReadOnlyList<string?> Shown(HotkeyModifiers held, params string[] own) =>
            PanelShortcuts.ItemKeys(own.Length == 0 ? null : PanelShortcuts.With(null, PanelShortcuts.QuickPaste, own), held);
    }

    [Fact]
    public void NumberedKeys_KeepTheirNumber()
    {
        var quickPaste = PanelShortcuts.Find(PanelShortcuts.QuickPaste)!;
        var own = PanelShortcuts.WithoutKey(null, quickPaste, "Ctrl+3");
        Assert.Equal((-1, 3), (At('3'), At('4')));

        own = PanelShortcuts.WithKey(own, quickPaste, "Ctrl+Q");
        Assert.Equal((2, 3), (At('Q'), At('4')));

        own = PanelShortcuts.WithoutKey(PanelShortcuts.WithoutKey(own, quickPaste, "Ctrl+Q"), quickPaste, "Ctrl+9");
        Assert.Equal(["Ctrl+1", "Ctrl+2", "", "Ctrl+4", "Ctrl+5", "Ctrl+6", "Ctrl+7", "Ctrl+8"], own[PanelShortcuts.QuickPaste]);
        Assert.Empty(PanelShortcuts.WithKey(PanelShortcuts.WithKey(own, quickPaste, "Ctrl+3"), quickPaste, "Ctrl+9"));

        foreach (string chord in quickPaste.DefaultChords)
        {
            own = PanelShortcuts.WithoutKey(own, quickPaste, chord);
        }

        Assert.Empty(own[PanelShortcuts.QuickPaste]);
        Assert.Equal(["Delete"], PanelShortcuts.WithoutKey(null, PanelShortcuts.Find(PanelShortcuts.Delete)!, "Ctrl+D")[PanelShortcuts.Delete]);

        int At(char key) => PanelShortcuts.Pressed(own, PanelShortcuts.QuickPaste, Ctrl, key).Index;
    }

    [Fact]
    public void Clash_NamesTheOtherAction()
    {
        Assert.Equal(PanelShortcuts.Delete, PanelShortcuts.ClashWith(null, PanelShortcuts.Pin, "ctrl+d")?.Id);
        Assert.Null(PanelShortcuts.ClashWith(null, PanelShortcuts.Delete, "Ctrl+D"));
        Assert.Null(PanelShortcuts.ClashWith(PanelShortcuts.With(null, PanelShortcuts.Delete, ["Delete"]), PanelShortcuts.Pin, "Ctrl+D"));
        Assert.Null(PanelShortcuts.ClashWith(null, PanelShortcuts.Pin, "nonsense"));
    }

    [Theory]
    [MemberData(nameof(Decisions))]
    public void Keys_BelongToTheTextWhileItIsEdited(string action, HotkeyModifiers held, uint key, PanelKeyContext context, PanelKeyOutcome expected) =>
        Assert.Equal(expected, PanelKeyRules.Decide(action, held, key, context));

    [Fact]
    public void SettingsFile_KeepsReadableKeys()
    {
        using var temp = TestData.NewTempDirectory();
        string path = Path.Combine(temp.Path, "settings.json");
        File.WriteAllText(path, """{ "PanelShortcuts": { "Delete": ["ctrl + delete", "???"], "Nope": ["Ctrl+X"], "Pin": null, "Edit": ["f2"], "View": ["?"] } }""");

        var kept = Assert.Single(new SettingsStore(path).Load().PanelShortcuts);

        Assert.Equal(PanelShortcuts.Delete, kept.Key);
        Assert.Equal(["Ctrl+Delete"], kept.Value);
    }

    private static string? Find(HotkeyModifiers held, uint key, IReadOnlyDictionary<string, IReadOnlyList<string>>? own = null) => PanelShortcuts.Build(own).Find(held, key);
}
