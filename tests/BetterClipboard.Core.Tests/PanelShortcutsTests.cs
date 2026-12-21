using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Settings;
using BetterClipboard.Windows.Input;

namespace BetterClipboard.Core.Tests;

public sealed class PanelShortcutsTests : IDisposable
{
    private const HotkeyModifiers None = HotkeyModifiers.None;
    private const HotkeyModifiers Ctrl = HotkeyModifiers.Control;
    private const HotkeyModifiers Shift = HotkeyModifiers.Shift;
    private const HotkeyModifiers Alt = HotkeyModifiers.Alt;

    private const uint Tab = 0x09;
    private const uint Enter = 0x0D;
    private const uint End = 0x23;
    private const uint Home = 0x24;
    private const uint Up = 0x26;
    private const uint Down = 0x28;
    private const uint Delete = 0x2E;
    private const uint Slash = 0xBF;

    private readonly TempDirectory temp = TestData.NewTempDirectory();

    public void Dispose() => temp.Dispose();

    private static string? Find(HotkeyModifiers held, uint key, IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides = null) =>
        PanelShortcuts.Build(overrides).Find(held, key);

    [Fact]
    public void Defaults_AreCanonical_AndNoChordIsShared()
    {
        var chords = PanelShortcuts.All.SelectMany(a => a.DefaultChords).ToList();
        Assert.Equal(chords.Count, chords.Distinct().Count());
        Assert.Equal(PanelShortcuts.All.Count, PanelShortcuts.All.Select(a => a.Id).Distinct().Count());

        var map = PanelShortcuts.Build(null);
        foreach (var action in PanelShortcuts.All)
        {
            foreach (var chord in action.DefaultChords)
            {
                Assert.Equal(chord, PanelShortcuts.Canonical(chord));
                HotkeyGesture.TryParseChord(chord, out var gesture);
                Assert.Equal(action.Id, map.Find(gesture.Modifiers, gesture.VirtualKey));
            }
        }
    }

    public static TheoryData<HotkeyModifiers, uint, string> DefaultKeys => new()
    {
        { None, Enter, PanelShortcuts.Paste },
        { None, 0x1B, PanelShortcuts.Close },
        { None, Delete, PanelShortcuts.Delete },
        { Ctrl, 'D', PanelShortcuts.Delete },
        { Ctrl, 'C', PanelShortcuts.CopyOnly },
        { Ctrl, 'P', PanelShortcuts.Pin },
        { Ctrl, '1', PanelShortcuts.QuickPaste },
        { Ctrl, 'V', PanelShortcuts.PasteIntoSearch },
        { None, Slash, PanelShortcuts.FocusSearch },
        { None, Tab, PanelShortcuts.NextTab },
        { Ctrl, Tab, PanelShortcuts.NextTab },
        { Ctrl, Home, PanelShortcuts.FirstCard },
        { Ctrl, End, PanelShortcuts.LastCard },
        { None, 0x71, PanelShortcuts.Edit },
        { None, 0x72, PanelShortcuts.View },
        { None, 0x73, PanelShortcuts.Float },
        { Shift, 0x79, PanelShortcuts.Menu },
        { Alt, 'C', PanelShortcuts.MatchCase },
        { Alt, 'W', PanelShortcuts.WholeWord },
        { Alt, 'E', PanelShortcuts.Regex },
        { Alt, 'F', PanelShortcuts.Fuzzy },
        { Alt, 'P', PanelShortcuts.Pinyin },
        { Shift, Delete, PanelShortcuts.Delete },
        { Shift, Tab, PanelShortcuts.PreviousTab },
        { Ctrl | Shift, Tab, PanelShortcuts.PreviousTab },
        { Shift, Enter, PanelShortcuts.Paste },
        { Ctrl | Shift, Enter, PanelShortcuts.Paste },
        { Ctrl | Shift, '9', PanelShortcuts.QuickPaste },
        { Shift, Up, PanelShortcuts.ExtendUp },
        { Shift, Down, PanelShortcuts.ExtendDown },
        { Ctrl, 'T', PanelShortcuts.Tidy },
        { Ctrl | Shift, 'T', PanelShortcuts.Title },
        { Ctrl | Shift, 'C', PanelShortcuts.CopyTidy },
        { Ctrl | Shift, 'D', PanelShortcuts.DeleteListed },
    };

    [Theory]
    [MemberData(nameof(DefaultKeys))]
    public void Lookup_FindsTheDefaultKeys(HotkeyModifiers held, uint key, string actionId) =>
        Assert.Equal(actionId, Find(held, key));

    [Fact]
    public void Lookup_IsExact()
    {
        Assert.Null(Find(Ctrl | Shift, 'P'));
        Assert.Null(Find(Ctrl | Shift, 'V'));
        Assert.Null(Find(Ctrl | Alt, Delete));
        Assert.Null(Find(HotkeyModifiers.Win, Tab));
        Assert.Null(Find(Alt, Tab));
    }

    [Fact]
    public void Override_ReplacesTheActionsChords()
    {
        var overrides = PanelShortcuts.With(null, PanelShortcuts.Delete, ["Ctrl+Delete"]);
        Assert.Equal(PanelShortcuts.Delete, Find(Ctrl, Delete, overrides));
        Assert.Null(Find(None, Delete, overrides));
        Assert.Null(Find(Ctrl, 'D', overrides));
        Assert.Equal(PanelShortcuts.CopyOnly, Find(Ctrl, 'C', overrides));
    }

    [Fact]
    public void Override_EmptyListMeansNoKey_AndTheDefaultsAreDropped()
    {
        var none = PanelShortcuts.With(null, PanelShortcuts.Pin, []);
        Assert.Null(Find(Ctrl, 'P', none));
        Assert.Empty(none[PanelShortcuts.Pin]);

        Assert.Empty(PanelShortcuts.With(none, PanelShortcuts.Pin, ["ctrl + p"]));
        Assert.Empty(PanelShortcuts.Without(none, PanelShortcuts.Pin));
    }

    [Fact]
    public void Override_SharedChordGoesToTheFirstListedAction()
    {
        var overrides = PanelShortcuts.With(null, PanelShortcuts.Pin, ["Ctrl+P", "Ctrl+D"]);
        Assert.Equal(PanelShortcuts.Delete, Find(Ctrl, 'D', overrides));
    }

    [Fact]
    public void Normalize_DropsUnknownActions_BadChords_AndOverridesEqualToTheDefaults()
    {
        var stored = new Dictionary<string, IReadOnlyList<string>>
        {
            ["Nope"] = ["Ctrl+X"],
            [PanelShortcuts.Delete] = ["del", "ctrl + d", "banana", "Ctrl+Shift+", "DEL"],
            [PanelShortcuts.Pin] = ["banana"],
            [PanelShortcuts.Edit] = null!,
            [PanelShortcuts.Title] = ["shift+ctrl+u"],
        };

        var normalized = PanelShortcuts.Normalize(stored);

        Assert.Equal([PanelShortcuts.Title], normalized.Keys.ToArray());
        Assert.Equal(["Ctrl+Shift+U"], normalized[PanelShortcuts.Title]);
    }

    [Fact]
    public void ClashWith_NamesTheOtherAction()
    {
        Assert.Equal(PanelShortcuts.Delete, PanelShortcuts.ClashWith(null, PanelShortcuts.Pin, "ctrl+d")?.Id);
        Assert.Equal(PanelShortcuts.DeleteListed, PanelShortcuts.ClashWith(null, PanelShortcuts.Pin, "Ctrl+Shift+D")?.Id);
        Assert.Null(PanelShortcuts.ClashWith(null, PanelShortcuts.Delete, "Ctrl+D"));
        Assert.Null(PanelShortcuts.ClashWith(null, PanelShortcuts.Pin, "Ctrl+Shift+P"));
        Assert.Null(PanelShortcuts.ClashWith(null, PanelShortcuts.Pin, "nonsense"));

        var moved = PanelShortcuts.With(null, PanelShortcuts.Delete, ["Delete"]);
        Assert.Null(PanelShortcuts.ClashWith(moved, PanelShortcuts.Pin, "Ctrl+D"));
    }

    [Theory]
    [InlineData("del", "Delete")]
    [InlineData("Shift + Tab", "Shift+Tab")]
    [InlineData("tab+ctrl", null)]
    [InlineData("/", "/")]
    [InlineData("Ctrl", null)]
    [InlineData(null, null)]
    public void Canonical_SpellsChordsLikeTheOpenShortcut(string? text, string? expected) =>
        Assert.Equal(expected, PanelShortcuts.Canonical(text));

    [Fact]
    public void ChordParser_AcceptsWhatTheGlobalParserRefuses()
    {
        Assert.False(HotkeyGesture.TryParse("Del", out _));
        Assert.True(HotkeyGesture.TryParseChord("Del", out var del));
        Assert.Equal(Delete, del.VirtualKey);
        Assert.True(HotkeyGesture.TryParseChord("Win+V", out _));
    }

    private static readonly PanelKeyContext Empty = new(true, false, false, false);
    private static readonly PanelKeyContext Text = new(false, false, false, false);
    private static readonly PanelKeyContext SelectedInTheBox = new(false, false, true, false);
    private static readonly PanelKeyContext AllSelected = new(false, true, true, true);
    private static readonly PanelKeyContext AllSelectedInTheBox = new(false, true, true, false);
    private static readonly PanelKeyContext EmptyFocusless = new(true, false, false, true);
    private static readonly PanelKeyContext TextFocusless = new(false, false, false, true);

    public static TheoryData<string, HotkeyModifiers, uint, PanelKeyContext, PanelKeyOutcome> Decisions => new()
    {
        { PanelShortcuts.Delete, None, Delete, Empty, PanelKeyOutcome.Act },
        { PanelShortcuts.Delete, None, Delete, Text, PanelKeyOutcome.LeaveToText },
        { PanelShortcuts.Delete, Shift, Delete, Text, PanelKeyOutcome.Act },
        { PanelShortcuts.Delete, Ctrl, 'D', Text, PanelKeyOutcome.Act },
        { PanelShortcuts.Delete, None, Delete, AllSelected, PanelKeyOutcome.ClearSearch },
        { PanelShortcuts.Delete, None, Delete, AllSelectedInTheBox, PanelKeyOutcome.LeaveToText },
        { PanelShortcuts.Delete, Shift, Delete, AllSelected, PanelKeyOutcome.Act },
        { PanelShortcuts.FocusSearch, None, Slash, EmptyFocusless, PanelKeyOutcome.Act },
        { PanelShortcuts.FocusSearch, None, Slash, TextFocusless, PanelKeyOutcome.LeaveToText },
        { PanelShortcuts.FocusSearch, Ctrl, 'F', TextFocusless, PanelKeyOutcome.Act },
        { PanelShortcuts.CopyOnly, Ctrl, 'C', Text, PanelKeyOutcome.Act },
        { PanelShortcuts.CopyOnly, Ctrl, 'C', SelectedInTheBox, PanelKeyOutcome.LeaveToText },
        { PanelShortcuts.CopyOnly, Ctrl, 'C', AllSelected, PanelKeyOutcome.CopySearchText },
        { PanelShortcuts.NextTab, None, Tab, AllSelected, PanelKeyOutcome.Act },
        { PanelShortcuts.PreviousTab, Shift, Tab, AllSelected, PanelKeyOutcome.Act },
        { PanelShortcuts.MoveDown, None, Down, AllSelected, PanelKeyOutcome.Act },
        { PanelShortcuts.Paste, None, Enter, AllSelected, PanelKeyOutcome.Act },
        { PanelShortcuts.FirstCard, Ctrl, Home, AllSelected, PanelKeyOutcome.Act },
        { PanelShortcuts.Pin, None, 'X', Empty, PanelKeyOutcome.Act },
        { PanelShortcuts.Pin, None, 'X', Text, PanelKeyOutcome.LeaveToText },
    };

    [Theory]
    [MemberData(nameof(Decisions))]
    public void Decide_LeavesTypingToTheSearchBox(string actionId, HotkeyModifiers held, uint key, PanelKeyContext context, PanelKeyOutcome expected) =>
        Assert.Equal(expected, PanelKeyRules.Decide(actionId, held, key, context));

    [Fact]
    public void Settings_RoundTrip()
    {
        var path = Path.Combine(temp.Path, "settings.json");
        var store = new SettingsStore(path);
        store.Load();
        store.Update(s => s with { PanelShortcuts = PanelShortcuts.With(s.PanelShortcuts, PanelShortcuts.Delete, ["Ctrl+Delete"]) });

        Assert.Equal(["Ctrl+Delete"], new SettingsStore(path).Load().PanelShortcuts[PanelShortcuts.Delete]);
        Assert.Empty(new AppSettings().Normalize().PanelShortcuts);
    }

    [Fact]
    public void Settings_ReadLeniently()
    {
        var path = Path.Combine(temp.Path, "settings.json");
        File.WriteAllText(path, """{ "PanelShortcuts": { "Delete": ["Ctrl+Delete", "???"], "Nope": ["Ctrl+X"], "Pin": null } }""");

        var read = new SettingsStore(path).Load();

        Assert.Equal(["Ctrl+Delete"], read.PanelShortcuts[PanelShortcuts.Delete]);
        Assert.Single(read.PanelShortcuts);
    }

    [Fact]
    public void Labels_AreTranslated()
    {
        foreach (var action in PanelShortcuts.All)
        {
            Assert.True(UiText.English.Strings.ContainsKey(action.Label), action.Label);
        }
    }
}
