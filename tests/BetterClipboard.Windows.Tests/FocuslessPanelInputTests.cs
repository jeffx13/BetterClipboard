using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BetterClipboard.Core.Input;
using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Tests;

/// <summary>Runs alone: its tests take the session's keys for a moment and type some, which the hook of another test would see.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PanelKeyboardHookCollection
{
    public const string Name = "Panel keyboard hook (takes the session's keys for a moment)";
}

[Collection(PanelKeyboardHookCollection.Name)]
public sealed class FocuslessPanelInputTests
{
    private const string HookTestsVariable = "BETTERCLIPBOARD_HOOK_TESTS";

    private const uint F24 = 0x87;

    private const uint KeyA = 0x41;

    /// <summary>The panel's hook always lets it pass: once it arrives, what became of the key before it is decided.</summary>
    private const uint Sentinel = KeyboardInput.MaskKey;

    public static TheoryData<uint, HotkeyModifiers, bool> Takes => new()
    {
        // Also F5, which would refresh File Explorer and end a rename.
        { 0x41, HotkeyModifiers.None, true },
        { 0x41, HotkeyModifiers.Shift, true },
        { 0x41, HotkeyModifiers.Control, true },
        { 0x41, HotkeyModifiers.Control | HotkeyModifiers.Alt, true },
        { 0x37, HotkeyModifiers.None, true },
        { 0x0D, HotkeyModifiers.None, true },
        { 0x09, HotkeyModifiers.None, true },
        { 0x09, HotkeyModifiers.Shift, true },
        { 0x2E, HotkeyModifiers.None, true },
        { 0x08, HotkeyModifiers.Control, true },
        { 0x74, HotkeyModifiers.None, true },
        { 0x87, HotkeyModifiers.None, true },
        { FocuslessKeyRules.PacketKey, HotkeyModifiers.None, true },
        { 0x43, HotkeyModifiers.Alt, true },
        { 0x1B, HotkeyModifiers.None, true },
        { 0x1B, HotkeyModifiers.Shift, true },

        // Windows' switches: Alt+Tab (also Ctrl+Alt+Tab), Alt+Esc, Ctrl+Esc, Ctrl+Shift+Esc.
        { 0x09, HotkeyModifiers.Alt, false },
        { 0x09, HotkeyModifiers.Alt | HotkeyModifiers.Control, false },
        { 0x1B, HotkeyModifiers.Alt, false },
        { 0x1B, HotkeyModifiers.Control, false },
        { 0x1B, HotkeyModifiers.Control | HotkeyModifiers.Shift, false },

        // Anything with a Windows key held: Win+V is the panel's own shortcut, handled by its shortcut service.
        { 0x56, HotkeyModifiers.Win, false },
        { 0x44, HotkeyModifiers.Win | HotkeyModifiers.Shift, false },

        // The modifiers themselves, either side.
        { 0x10, HotkeyModifiers.None, false },
        { 0xA0, HotkeyModifiers.None, false },
        { 0xA3, HotkeyModifiers.Control, false },
        { 0xA5, HotkeyModifiers.Alt, false },
        { 0x5B, HotkeyModifiers.None, false },

        // Caps Lock, Num Lock, Scroll Lock, Print Screen, Sleep, browser, volume, media and launch keys.
        { 0x14, HotkeyModifiers.None, false },
        { 0x90, HotkeyModifiers.None, false },
        { 0x91, HotkeyModifiers.None, false },
        { 0x2C, HotkeyModifiers.None, false },
        { 0x5F, HotkeyModifiers.None, false },
        { 0xA6, HotkeyModifiers.None, false },
        { 0xAF, HotkeyModifiers.None, false },
        { 0xB3, HotkeyModifiers.None, false },
        { 0xB7, HotkeyModifiers.None, false },

        // Input-method keys (Kana/Hangul, Hanja/Kanji, Convert, a key an input method took, Hankaku/Zenkaku) and the mask key.
        { 0x15, HotkeyModifiers.None, false },
        { 0x19, HotkeyModifiers.None, false },
        { 0x1C, HotkeyModifiers.None, false },
        { 0xE5, HotkeyModifiers.None, false },
        { 0xF3, HotkeyModifiers.None, false },
        { KeyboardInput.MaskKey, HotkeyModifiers.None, false },
    };

    public static TheoryData<uint, HotkeyModifiers, bool, bool> TakesBySearch => new()
    {
        { 0x41, HotkeyModifiers.Control, false, true },
        { 0x41, HotkeyModifiers.Control, true, false },

        // Only Ctrl+A itself: AltGr+A (Ctrl+Alt) types a letter on some layouts.
        { 0x41, HotkeyModifiers.Control | HotkeyModifiers.Shift, true, true },
        { 0x41, HotkeyModifiers.Control | HotkeyModifiers.Alt, true, true },
        { 0x41, HotkeyModifiers.None, true, true },
        { 0x42, HotkeyModifiers.Control, true, true },

        // Win and the mask key pass whatever the search holds.
        { 0x41, HotkeyModifiers.Control | HotkeyModifiers.Win, false, false },
        { 0x41, HotkeyModifiers.Control | HotkeyModifiers.Win, true, false },
        { KeyboardInput.MaskKey, HotkeyModifiers.None, true, false },
    };

    public static TheoryData<uint, HotkeyModifiers, bool> SelectAlls => new()
    {
        { 0x41, HotkeyModifiers.Control, true },
        { 0x41, HotkeyModifiers.Control | HotkeyModifiers.Shift, false },
        { 0x41, HotkeyModifiers.Control | HotkeyModifiers.Alt, false },
        { 0x41, HotkeyModifiers.Control | HotkeyModifiers.Win, false },
        { 0x41, HotkeyModifiers.None, false },
        { 0x42, HotkeyModifiers.Control, false },
    };

    public static TheoryData<uint, HotkeyModifiers, bool> Typing => new()
    {
        { 0x41, HotkeyModifiers.None, true },
        { 0x41, HotkeyModifiers.Shift, true },
        { 0x45, HotkeyModifiers.Control | HotkeyModifiers.Alt, true },
        { 0x45, HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, true },
        { 0x41, HotkeyModifiers.Control, false },
        { 0x41, HotkeyModifiers.Alt, false },
        { 0x41, HotkeyModifiers.Win, false },
        { 0x41, HotkeyModifiers.Control | HotkeyModifiers.Shift, false },

        // Enter may be asked: the layout answers a carriage return, which is not printable, so nothing is typed.
        { 0x0D, HotkeyModifiers.None, true },
        { 0x10, HotkeyModifiers.Shift, false },
        { 0x14, HotkeyModifiers.None, false },
        { KeyboardInput.MaskKey, HotkeyModifiers.None, false },
    };

    public static TheoryData<string, string?> Printables => new()
    {
        { "a", "a" },
        { "", null },
        { "\r", null },
        { "\u001B", null },
        { "\u0000", null },
        { "a\tb", "ab" },
        { "€", "€" },
        { "\U0001F600", "\U0001F600" },
        { "´x", "´x" },
    };

    [Fact]
    public void IsModifier_KnowsTheModifierKeys()
    {
        foreach (uint key in new uint[] { 0x10, 0x11, 0x12, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C })
        {
            Assert.True(FocuslessKeyRules.IsModifier(key), $"0x{key:X2} is a modifier.");
        }

        foreach (uint key in new uint[] { 0x41, 0x0D, 0x14, 0x5D, 0x9F, 0xA6, KeyboardInput.MaskKey })
        {
            Assert.False(FocuslessKeyRules.IsModifier(key), $"0x{key:X2} is not a modifier.");
        }
    }

    [Theory]
    [MemberData(nameof(Takes))]
    public void Takes_NearlyEverything_ButWindowsKeys(uint virtualKey, HotkeyModifiers held, bool expected) =>
        Assert.Equal(expected, FocuslessKeyRules.Takes(virtualKey, held));

    [Theory]
    [MemberData(nameof(TakesBySearch))]
    public void Takes_CtrlA_OnlyWithSearchText(uint virtualKey, HotkeyModifiers held, bool searchIsEmpty, bool expected) =>
        Assert.Equal(expected, FocuslessKeyRules.Takes(virtualKey, held, searchIsEmpty));

    [Theory]
    [MemberData(nameof(SelectAlls))]
    public void IsSelectAll_IsCtrlAExactly(uint virtualKey, HotkeyModifiers held, bool expected) =>
        Assert.Equal(expected, FocuslessKeyRules.IsSelectAll(virtualKey, held));

    [Theory]
    [MemberData(nameof(Typing))]
    public void MayType_PlainShiftOrAltGr(uint virtualKey, HotkeyModifiers held, bool expected) =>
        Assert.Equal(expected, FocuslessKeyRules.MayType(virtualKey, held));

    [Theory]
    [MemberData(nameof(Printables))]
    public void Printable_LeavesControlCharactersOut(string typed, string? expected) =>
        Assert.Equal(expected, FocuslessKeyRules.Printable(typed));

    [Fact]
    public async Task Engaged_TakesTheKeyWithItsKeyUp_AndStoppedLetsKeysPass()
    {
        SkipUnlessHooksAllowed();

        // Installed first, so Windows calls it after the panel's hook: it sees only what the panel's hook let pass.
        using var observer = await KeyObserver.StartAsync();
        Assert.SkipUnless(observer is not null, "No low-level keyboard hook here (no interactive window station).");
        var keys = new ConcurrentQueue<PanelKey>();
        using var input = new FocuslessPanelInput(keys.Enqueue, (_, _) => { }, _ => { });
        Assert.SkipUnless(await input.EngageAsync(0, 0), "No low-level keyboard hook here (no interactive window station).");
        Assert.True(input.IsEngaged);
        Assert.True(input.IsTaking);

        Type(F24, up: false);
        Type(F24, up: true);
        Type(Sentinel, up: false);
        Type(Sentinel, up: true);
        Assert.True(observer.WaitFor(Sentinel, up: true, count: 1), "The sentinel key never reached the observer.");
        Assert.Equal(0, observer.Count(F24, up: false));
        Assert.Equal(0, observer.Count(F24, up: true));
        var key = Assert.Single(keys);
        Assert.Equal(F24, key.VirtualKey);
        Assert.False(key.IsRepeat);
        Assert.Null(key.Text);
        Assert.Equal(1, key.Sequence);
        input.Acknowledge(key.Sequence);

        // Stopped: the same key reaches the app, both halves, and nothing more is handed to the panel.
        input.StopTaking();
        Assert.False(input.IsTaking);
        Type(F24, up: false);
        Type(F24, up: true);
        Type(Sentinel, up: false);
        Type(Sentinel, up: true);
        Assert.True(observer.WaitFor(Sentinel, up: true, count: 2), "The second sentinel never reached the observer.");
        Assert.Equal(1, observer.Count(F24, up: false));
        Assert.Equal(1, observer.Count(F24, up: true));
        Assert.Single(keys);
    }

    [Fact]
    public async Task Disengage_WaitsForTheKeyUpOfATakenKey_AndTakesIt()
    {
        SkipUnlessHooksAllowed();
        using var observer = await KeyObserver.StartAsync();
        Assert.SkipUnless(observer is not null, "No low-level keyboard hook here (no interactive window station).");
        var keys = new ConcurrentQueue<PanelKey>();
        using var input = new FocuslessPanelInput(keys.Enqueue, (_, _) => { }, _ => { });
        Assert.SkipUnless(await input.EngageAsync(0, 0), "No low-level keyboard hook here (no interactive window station).");

        Type(F24, up: false);
        Assert.True(SpinWait.SpinUntil(() => !keys.IsEmpty, TimeSpan.FromSeconds(30)), "The panel was never handed F24.");

        // The panel goes away while F24 is still down: taking stops at once, the hooks stay for its key-up.
        var disengaging = input.DisengageAsync();
        Assert.False(input.IsTaking);
        Type(F24, up: true);
        await disengaging;
        Assert.False(input.IsEngaged);

        Type(Sentinel, up: false);
        Type(Sentinel, up: true);
        Assert.True(observer.WaitFor(Sentinel, up: true, count: 1), "The sentinel key never reached the observer.");
        Assert.Equal(0, observer.Count(F24, up: false));
        Assert.Equal(0, observer.Count(F24, up: true));
    }

    [Fact]
    public async Task APanelThatDoesNotAnswer_GetsNoMoreKeys()
    {
        SkipUnlessHooksAllowed();
        using var observer = await KeyObserver.StartAsync();
        Assert.SkipUnless(observer is not null, "No low-level keyboard hook here (no interactive window station).");
        var keys = new ConcurrentQueue<PanelKey>();
        var leaves = new ConcurrentQueue<FocuslessLeave>();
        using var input = new FocuslessPanelInput(keys.Enqueue, (leave, _) => leaves.Enqueue(leave), _ => { });
        Assert.SkipUnless(await input.EngageAsync(0, 0), "No low-level keyboard hook here (no interactive window station).");

        // F24 now and then, never acknowledged, until the hook gives up on the panel (or a generous deadline passes).
        var deadline = DateTime.UtcNow + FocuslessPanelInput.UnresponsiveAfter + TimeSpan.FromSeconds(13);
        while (!leaves.Contains(FocuslessLeave.Unresponsive) && DateTime.UtcNow < deadline)
        {
            Type(F24, up: false);
            Type(F24, up: true);
            await Task.Delay(100);
        }

        Assert.Contains(FocuslessLeave.Unresponsive, leaves);
        Assert.False(input.IsTaking);
        Assert.NotEmpty(keys);

        // The key that found the panel unresponsive went on to the app.
        Type(Sentinel, up: false);
        Type(Sentinel, up: true);
        Assert.True(observer.WaitFor(Sentinel, up: true, count: 1), "The sentinel key never reached the observer.");
        Assert.True(observer.Count(F24, up: false) >= 1, "No F24 reached the app after the panel stopped answering.");
    }

    /// <summary>The observer takes Ctrl and A after the panel's hook, so the Ctrl+A that passes never reaches the window in front.</summary>
    [Fact]
    public async Task CtrlA_IsThePanelsOnlyWhileTheSearchHoldsText()
    {
        SkipUnlessHooksAllowed();
        using var observer = await KeyObserver.StartAsync(NativeMethods.VK_LCONTROL, KeyA);
        Assert.SkipUnless(observer is not null, "No low-level keyboard hook here (no interactive window station).");
        var keys = new ConcurrentQueue<PanelKey>();
        var held = new ConcurrentQueue<HotkeyModifiers>();
        using var input = new FocuslessPanelInput(keys.Enqueue, (_, _) => { }, held.Enqueue);
        Assert.SkipUnless(await input.EngageAsync(0, 0), "No low-level keyboard hook here (no interactive window station).");
        try
        {
            // Text in the search: the panel takes Ctrl+A, both halves, and is handed it as Ctrl+A that types nothing.
            input.SearchIsEmpty = false;
            TypeCtrlA();
            Assert.True(observer.WaitFor(Sentinel, up: true, count: 1), "The first sentinel never reached the observer.");
            Assert.Equal(0, observer.Count(KeyA, up: false));
            Assert.Equal(0, observer.Count(KeyA, up: true));
            var key = Assert.Single(keys);
            Assert.Equal(KeyA, key.VirtualKey);
            Assert.Equal(HotkeyModifiers.Control, key.Modifiers);
            Assert.Null(key.Text);
            Assert.Equal([HotkeyModifiers.Control, HotkeyModifiers.None], held);
            input.Acknowledge(key.Sequence);

            // An empty search, every key acknowledged: Ctrl+A goes on to the app (here, the observer), both halves.
            input.SearchIsEmpty = true;
            TypeCtrlA();
            Assert.True(observer.WaitFor(Sentinel, up: true, count: 2), "The second sentinel never reached the observer.");
            Assert.Equal(1, observer.Count(KeyA, up: false));
            Assert.Equal(1, observer.Count(KeyA, up: true));
            Assert.Single(keys);

            // An empty search, but a key the panel was handed is still unanswered: Ctrl+A is the panel's again.
            Type(F24, up: false);
            Type(F24, up: true);
            TypeCtrlA();
            Assert.True(observer.WaitFor(Sentinel, up: true, count: 3), "The third sentinel never reached the observer.");
            Assert.Equal(1, observer.Count(KeyA, up: false));
            Assert.Equal(3, keys.Count);
        }
        finally
        {
            // Ctrl never stays down for the panel's hook, whatever failed above.
            Type(NativeMethods.VK_LCONTROL, up: true);
        }
    }

    /// <summary>Right after an await, queued continuations of the input's own steps may still refer to it for a moment.</summary>
    [Fact]
    public async Task AnEngagedInputNothingRefersTo_KeepsItsHooksThroughACollection()
    {
        SkipUnlessHooksAllowed();
        using var observer = await KeyObserver.StartAsync();
        Assert.SkipUnless(observer is not null, "No low-level keyboard hook here (no interactive window station).");
        var keys = new ConcurrentQueue<PanelKey>();
        var weak = await EngageUnreferencedAsync(keys);
        Assert.SkipUnless(weak is not null, "No low-level keyboard hook here (no interactive window station).");

        // Only the input's own handle may keep it now, through several full collections.
        await SettleAsync();
        for (int round = 0; round < 3; round++)
        {
            CollectEverything();
            Assert.True(IsAlive(weak), "The engaged input was collected while its hooks were installed.");
            await SettleAsync();
        }

        // Its keyboard hook still answers after the collection: the key is taken and handed over, its key-up taken too.
        Type(F24, up: false);
        Type(F24, up: true);
        Type(Sentinel, up: false);
        Type(Sentinel, up: true);
        Assert.True(observer.WaitFor(Sentinel, up: true, count: 1), "The sentinel key never reached the observer.");
        Assert.Equal(0, observer.Count(F24, up: false));
        Assert.Equal(0, observer.Count(F24, up: true));
        Assert.Contains(keys, key => key.VirtualKey == F24);

        // Disposed, nothing keeps it any more. Also the control for the check above: its handle kept it alive, not the test's own
        // references.
        Assert.True(DisposeIfAlive(weak));
        Assert.True(await IsCollectedSoonAsync(weak), "The input stayed alive after its hooks were removed.");
    }

    [Fact]
    public async Task ASecondSummonDuringTheInputsCreation_LeavesOneEngagedInput_TheOneThePanelHolds()
    {
        SkipUnlessHooksAllowed();
        var made = new List<FocuslessPanelInput>();
        FocuslessPanelInput? field = null;
        bool secondPressed = false;
        Task<bool>? secondSummon = null;

        // What the panel's summon does with its input: get the panel's one input, then engage it over the app in front.
        Task<bool> Summon() => FocuslessPanelInput.Shared(ref field, Create).EngageAsync(0, 0);

        // The input's creation, as the panel's helper runs it; the first one lets the second Win+V's summon run inside it.
        FocuslessPanelInput Create()
        {
            var input = new FocuslessPanelInput(_ => { }, (_, _) => { }, _ => { });
            made.Add(input);
            if (!secondPressed)
            {
                secondPressed = true;
                secondSummon = Summon();
            }

            return input;
        }

        try
        {
            bool firstEngaged = await Summon();
            Assert.NotNull(secondSummon);
            bool secondEngaged = await secondSummon;
            Assert.SkipUnless(firstEngaged && secondEngaged, "No low-level keyboard hook here (no interactive window station).");

            // Nothing of the session's typing is taken while the test looks: the hooks stay in, the keys pass.
            foreach (var input in made)
            {
                input.StopTaking();
            }

            // Two summons made two inputs: the second one really ran while the first one's input was being created.
            Assert.Equal(2, made.Count);
            Assert.NotNull(field);
            Assert.Contains(field, made);
            Assert.True(field.IsEngaged, "The input the panel holds is not engaged.");
            var lost = made.Where(input => !ReferenceEquals(input, field) && input.IsEngaged).ToList();
            Assert.True(
                lost.Count == 0,
                "An input the panel no longer holds is engaged: its hooks outlive every reference to it, and after the next full "
                + "garbage collection the next key or click ends the app (the crash of 2026-12-12; the Store's 1.2.15.0 report).");
        }
        finally
        {
            // No hook of any input outlives the run.
            foreach (var input in made)
            {
                input.Dispose();
            }
        }
    }

    private static async Task SettleAsync()
    {
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await Task.Yield();
    }

    private static async Task<bool> IsCollectedSoonAsync(WeakReference<FocuslessPanelInput> weak)
    {
        long deadline = Environment.TickCount64 + 3000;
        while (true)
        {
            await SettleAsync();
            CollectEverything();
            if (!IsAlive(weak))
            {
                return true;
            }

            if (Environment.TickCount64 > deadline)
            {
                return false;
            }
        }
    }

    /// <summary>Keeps only the weak reference, as for an input its panel lost.</summary>
    /// <returns>Null when no hook can be installed here.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference<FocuslessPanelInput>?> EngageUnreferencedAsync(ConcurrentQueue<PanelKey> keys)
    {
        var input = new FocuslessPanelInput(keys.Enqueue, (_, _) => { }, _ => { });
        if (!await input.EngageAsync(0, 0))
        {
            input.Dispose();
            return null;
        }

        return new WeakReference<FocuslessPanelInput>(input);
    }

    /// <summary>In a frame of its own, so that no local keeps it alive.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsAlive(WeakReference<FocuslessPanelInput> weak) => weak.TryGetTarget(out _);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool DisposeIfAlive(WeakReference<FocuslessPanelInput> weak)
    {
        if (!weak.TryGetTarget(out var input))
        {
            return false;
        }

        input.Dispose();
        return true;
    }

    private static void CollectEverything()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    private static void TypeCtrlA()
    {
        Type(NativeMethods.VK_LCONTROL, up: false);
        Type(KeyA, up: false);
        Type(KeyA, up: true);
        Type(NativeMethods.VK_LCONTROL, up: true);
        Type(Sentinel, up: false);
        Type(Sentinel, up: true);
    }

    /// <summary>On a developer's PC the panel's hook would take the keys typed meanwhile.</summary>
    private static void SkipUnlessHooksAllowed() =>
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" || Environment.GetEnvironmentVariable(HookTestsVariable) == "1",
            $"Set {HookTestsVariable}=1 to install a real keyboard hook here (CI runs it).");

    /// <summary>Not marked as BetterClipboard's own, which the hook lets pass.</summary>
    private static void Type(uint virtualKey, bool up) =>
        Assert.Equal(1, KeyboardInput.TypeAgain([new HeldKey(virtualKey, 0, up ? NativeMethods.LLKHF_UP : 0)]));

    /// <summary>Installed before the panel's hook: Windows calls the newest first, so this one sees only what the panel lets pass.</summary>
    private sealed class KeyObserver : IDisposable
    {
        private readonly MessageWindowThread thread = new("KeyObserver", messageOnly: true, priority: ThreadPriority.Highest);

        private readonly NativeMethods.HookProc procedure;

        private readonly ConcurrentQueue<(uint Key, bool Up)> seen = new();

        private readonly HashSet<uint> swallowed;

        private nint hook;

        private KeyObserver(HashSet<uint> swallowed)
        {
            this.swallowed = swallowed;
            procedure = Callback;
        }

        /// <returns>Null when no hook can be installed here.</returns>
        public static async Task<KeyObserver?> StartAsync(params uint[] swallow)
        {
            var observer = new KeyObserver([.. swallow]);
            bool installed = await observer.thread.InvokeAsync(() =>
            {
                observer.hook = NativeMethods.SetWindowsHookEx(
                    NativeMethods.WH_KEYBOARD_LL, Marshal.GetFunctionPointerForDelegate(observer.procedure), NativeMethods.GetModuleHandle(null), 0);
                return observer.hook != 0;
            });
            if (!installed)
            {
                observer.Dispose();
                return null;
            }

            return observer;
        }

        public int Count(uint virtualKey, bool up) => seen.Count(e => e.Key == virtualKey && e.Up == up);

        public bool WaitFor(uint virtualKey, bool up, int count) =>
            SpinWait.SpinUntil(() => Count(virtualKey, up) >= count, TimeSpan.FromSeconds(30));

        public void Dispose()
        {
            thread.InvokeAsync(() =>
            {
                if (hook != 0)
                {
                    NativeMethods.UnhookWindowsHookEx(hook);
                    hook = 0;
                }
            }).Wait(TimeSpan.FromSeconds(30));
            thread.Dispose();
        }

        private nint Callback(int nCode, nint wParam, nint lParam)
        {
            if (nCode >= 0)
            {
                var data = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                seen.Enqueue((data.vkCode, (data.flags & NativeMethods.LLKHF_UP) != 0));
                if (swallowed.Contains(data.vkCode))
                {
                    return 1;
                }
            }

            return NativeMethods.CallNextHookEx(0, nCode, wParam, lParam);
        }
    }
}
