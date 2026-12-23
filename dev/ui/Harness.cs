using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using BetterClipboard.App.Panel;
using BetterClipboard.App.Settings;
using BetterClipboard.Core;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Settings;
using BetterClipboard.Windows.Diagnostics;
using BetterClipboard.Windows.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.System.Power;

namespace BetterClipboard.App.Dev;

/// <summary>
/// Drives the app in a run nobody sees (dev/ui.ps1): invented clips, scratch folders, a desktop that is never shown. Every scenario gets
/// an app of its own; the program goes on, because starting it takes longer than most scenarios.
/// </summary>
internal sealed class Harness
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly Stopwatch time = Stopwatch.StartNew();
    private readonly AppController app;
    private readonly string folder;
    private int failures;

    private Harness(AppController app, string folder)
    {
        this.app = app;
        this.folder = folder;
    }

    public AppController App => app;

    /// <summary>The scenario closes the program, as another one would: that is how it ends well.</summary>
    public bool EndsProgram { get; set; }

    public PanelWindow Panel => Member<PanelWindow>(app, "panel");

    /// <summary>The app makes it a moment after the start.</summary>
    private PanelWindow? PanelIfAny => app.GetType().GetField("panel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(app) as PanelWindow;

    public SettingsWindow Settings => SettingsIfAny ?? throw new InvalidOperationException("Settings is not open.");

    private SettingsWindow? SettingsIfAny => app.GetType().GetField("settingsWindow", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(app) as SettingsWindow;

    /// <summary>Several of these programs have the same list of scenarios: whoever writes a scenario's log first runs it.</summary>
    public static async void Run(DispatcherQueue ui, StartupOptions options)
    {
        string scratch = Path.GetDirectoryName(AppPaths.ResolveDefault().DataDirectory)!;
        Harness? current = null;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (current is { EndsProgram: true })
            {
                current.Finish();
            }
        };
        Native.HideThisThreadsWindows();
        foreach (string name in Headless.Scenarios!.Split(','))
        {
            string folder = Directory.CreateDirectory(Path.Combine(scratch, name)).FullName;
            try
            {
                File.Open(Path.Combine(folder, "log.txt"), FileMode.CreateNew).Dispose();
            }
            catch (IOException)
            {
                continue;
            }

            var app = new AppController(ui, options, PrepareData(Path.Combine(folder, "data")));
            current = new Harness(app, folder);
            using var limit = new Timer(harness => ((Harness)harness!).GiveUp(), current, Limit, Timeout.InfiniteTimeSpan);
            try
            {
                app.Start();
                await Scenarios.All[name](current);
            }
            catch (Exception ex)
            {
                current.Fail(ex.ToString());
            }

            await app.StopAsync();
            current.Finish();
        }

        Environment.Exit(0);
    }

    /// <summary>Gives the next app a data folder of its own and points every source it reads at an empty one.</summary>
    private static AppPaths PrepareData(string data)
    {
        (Headless.Foreground, Headless.Written, Headless.ClipboardIsHeld, Headless.KeysSent) = (0, null, false, 0);
        Environment.SetEnvironmentVariable("BETTERCLIPBOARD_DATA_DIR", data);
        foreach (string source in new[] { "SHAREX", "SCREENSHOTS", "PSREADLINE", "CLAUDE", "CODEX", "NOTEPADPP" })
        {
            Environment.SetEnvironmentVariable($"BETTERCLIPBOARD_{source}_DIR", Path.Combine(data, "sources", source));
        }

        Environment.SetEnvironmentVariable("BETTERCLIPBOARD_EVERYTHING_INSTANCE", "BetterClipboard-headless");
        Environment.SetEnvironmentVariable("BETTERCLIPBOARD_RUNMRU_KEY", @"Software\BetterClipboard-headless\RunMRU");
        var paths = AppPaths.ResolveDefault();
        new SettingsStore(paths.SettingsPath).Update(s => s with
        {
            InterfaceLanguage = "en",
            OpenHotkey = "Ctrl+Alt+Shift+F24",
            ImportWindowsHistoryOnStartup = false,
            Placement = FlyoutPlacement.CenterScreen,
            Theme = AppTheme.Dark,
        });
        return paths;
    }

    private void Finish() => File.WriteAllText(Path.Combine(folder, "done.txt"), time.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture));

    private void GiveUp()
    {
        Fail($"still running after {Limit.TotalSeconds:0} s");
        Process.GetCurrentProcess().Kill();
    }

    public bool HasFailed => failures > 0;

    public void Log(string line) => File.AppendAllText(Path.Combine(folder, "log.txt"), line + Environment.NewLine);

    public void Fail(string what)
    {
        failures++;
        Log("FAIL " + what);
    }

    public void Check(bool holds, string what)
    {
        if (!holds)
        {
            Fail(what);
        }
    }

    public void Set(Func<AppSettings, AppSettings> change) => app.Settings.Update(change);

    public async Task<PanelWindow> OpenPanelAsync()
    {
        app.ShowFlyout(ForegroundContext.ForWindow(Native.OtherWindow));
        await SettleAsync();
        return Panel;
    }

    public async Task<SettingsWindow> OpenSettingsAsync(string? page = null)
    {
        app.ShowSettings(page);
        await SettleAsync();
        return Settings;
    }

    /// <summary>
    /// Gives timers and animations their time, then waits until what they started is stored, loaded and drawn, however busy the PC is.
    /// </summary>
    public async Task SettleAsync(int milliseconds = 150)
    {
        await Task.Delay(milliseconds);
        await IdleAsync();
        await app.History.SetStateValueAsync("ui.settled", string.Empty);
        await IdleAsync();
        await (PanelIfAny?.View.List.SettleAsync() ?? Task.CompletedTask);
        await IdleAsync();
        int frames = 0;
        var drawn = new TaskCompletionSource();
        EventHandler<object> count = (_, _) =>
        {
            if (++frames == 2)
            {
                drawn.TrySetResult();
            }
        };
        CompositionTarget.Rendering += count;
        await Task.WhenAny(drawn.Task, Task.Delay(1000));
        CompositionTarget.Rendering -= count;

        static Task IdleAsync()
        {
            var idle = new TaskCompletionSource();
            DispatcherQueue.GetForCurrentThread().TryEnqueue(DispatcherQueuePriority.Low, idle.SetResult);
            return idle.Task;
        }
    }

    /// <summary>Waits for something that has to happen; the check that follows says what is missing.</summary>
    public static async Task UntilAsync(Func<bool> happened)
    {
        for (long end = Environment.TickCount64 + 10_000; !happened() && Environment.TickCount64 < end;)
        {
            await Task.Delay(30);
        }
    }

    /// <summary>Saves what is on screen, popups included, over a plain backdrop, once two pictures in a row are the same.</summary>
    public async Task ShotAsync(string name)
    {
        await SettleAsync(50);
        Picture? last = null;
        for (int i = 0; i < 25; i++)
        {
            var now = await ComposeAsync(name);
            if (now is null)
            {
                Fail($"{name}: nothing is shown");
                return;
            }

            if (last is not null && !IsFlat(now) && !LooksDifferent(now.Bgra, last.Bgra))
            {
                break;
            }

            last = now;
            await Task.Delay(60);
        }

        Check(!IsFlat(last!), $"{name}: the window stayed empty");
        await SaveAsync(name, last!);
    }

    /// <summary>Saves a picture, and notes its name when it looks different from the last run's.</summary>
    private async Task SaveAsync(string name, Picture picture)
    {
        await Native.SavePngAsync(Path.Combine(folder, name + ".png"), picture);
        string before = Path.Combine(Environment.GetEnvironmentVariable("BETTERCLIPBOARD_HEADLESS_LAST")!, name + ".png");
        if (!File.Exists(before) || LooksDifferent(await Native.LoadPngAsync(before), picture.Bgra))
        {
            File.AppendAllText(Path.Combine(folder, "changed.txt"), name + Environment.NewLine);
        }

    }

    private static bool LooksDifferent(byte[] before, byte[] now)
    {
        int different = 0;
        for (int i = 0; i < now.Length && before.Length == now.Length; i++)
        {
            // Every fourth byte is no color.
            different += i % 4 != 3 && Math.Abs(now[i] - before[i]) > 16 ? 1 : 0;
        }

        // A blinking text cursor is no difference.
        return before.Length != now.Length || different > 300;
    }

    /// <summary>The open dialog's or menu's button or choice of this name.</summary>
    public static FrameworkElement InPopup(XamlRoot root, string name) =>
        VisualTreeHelper.GetOpenPopupsForXamlRoot(root).SelectMany(popup => Tree(popup.Child))
            .Where(element => element is ButtonBase or MenuFlyoutItemBase)
            .First(element => element.Name == name || FrameworkElementAutomationPeer.CreatePeerForElement(element)?.GetName() == name);

    /// <summary>The names in the open menus, each with the keys shown beside it.</summary>
    public string MenuText() => string.Join(" | ", VisualTreeHelper.GetOpenPopupsForXamlRoot(Panel.View.XamlRoot).SelectMany(popup => Tree(popup.Child)).OfType<MenuFlyoutItem>()
        .Select(item => $"{item.Text} {item.KeyboardAcceleratorTextOverride}".TrimEnd()));

    /// <summary>The notes at the bottom of the panel, from top to bottom; empty without one.</summary>
    public string Notes() => string.Join(" | ", Tree(Panel.View).OfType<Grid>().Where(grid => grid.Name is "Message" or "UndoNote" or "PausedNote" or "SeveralNote")
        .Select(note => Tree(note).OfType<TextBlock>().First().Text));

    /// <summary>What would be on the clipboard, as text; forgets it.</summary>
    public string? TakeWritten()
    {
        string? text = Headless.Written?.FirstOrDefault(format => format.Name == ClipFormatNames.UnicodeText) is { } written ? UnicodeTextCodec.Decode(written.Data) : null;
        (Headless.Written, Headless.KeysSent) = (null, 0);
        return text;
    }

    /// <summary>How far below the top of the list an item stands.</summary>
    public double TopOf(PanelItem item)
    {
        var list = Find<ListView>(Panel.View, "ItemsList");
        return list.ContainerFromItem(item) is FrameworkElement row ? row.TransformToVisual(list).TransformPoint(default).Y : double.NaN;
    }

    /// <summary>Opens a menu, saves what is on screen and closes the menu again.</summary>
    public async Task ShotMenuAsync(string name, Action open)
    {
        open();
        await ShotAsync(name);
        Inspect(name, Panel.View);
        Panel.View.ClosePopups();
        await SettleAsync();
    }

    /// <summary>Saves a whole page, however far it scrolls: child by child, as one picture of a tall page would be scaled down.</summary>
    public async Task WholeAsync(string name, Microsoft.UI.Xaml.Controls.Panel page)
    {
        double scale = page.XamlRoot.RasterizationScale;
        var whole = Paper(page, 0, 0, (int)Math.Ceiling(page.ActualWidth * scale), (int)Math.Ceiling(page.ActualHeight * scale));
        foreach (var child in page.Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible && c.ActualHeight > 0))
        {
            var at = CornerOf(child, page);
            var part = await RenderAsync(child, (int)Math.Round(at.X * scale), (int)Math.Round(at.Y * scale));
            Draw(whole, part, new Native.Rect { Left = part.Left, Top = part.Top, Right = Math.Min(whole.Width, part.Left + part.Width), Bottom = Math.Min(whole.Height, part.Top + part.Height) });
        }

        await SaveAsync(name, whole);
    }

    /// <summary>Logs what a look at the picture may miss: nameless controls, cut text, tiny targets, parts out of the window.</summary>
    public void Inspect(string name, FrameworkElement root)
    {
        var roots = new List<DependencyObject> { root };
        roots.AddRange(VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Select(p => p.Child).Where(c => c is not null));
        var found = new SortedSet<string>();
        foreach (var element in roots.SelectMany(Tree).Where(e => e.ActualWidth > 0 && e.ActualHeight > 0))
        {
            if (element is TextBlock { IsTextTrimmed: true } cut)
            {
                found.Add($"cut text '{Short(cut.Text)}'");
            }

            if (element is TextBlock { TextTrimming: TextTrimming.None } line && LayoutInformation.GetLayoutSlot(line).Width < line.ActualWidth + line.Margin.Left + line.Margin.Right - 1)
            {
                Fail($"{name}: no room for the text '{Short(line.Text)}'");
            }

            if (element is Control control and (ButtonBase or ToggleSwitch or ComboBox or TextBox or Slider or NumberBox) && control.IsTabStop)
            {
                string? label = FrameworkElementAutomationPeer.CreatePeerForElement(control)?.GetName();
                if (string.IsNullOrWhiteSpace(label))
                {
                    found.Add($"no accessible name: {control.GetType().Name} {control.Name}");
                }

                if (control.ActualWidth < 24 || control.ActualHeight < 24)
                {
                    found.Add($"small target {control.ActualWidth:0}x{control.ActualHeight:0}: {control.GetType().Name} '{Short(label)}'");
                }
            }
        }

        foreach (string line in found)
        {
            Log($"look {name}: {line}");
        }
    }

    public void Key(uint virtualKey, HotkeyModifiers modifiers = HotkeyModifiers.None, string? text = null)
    {
        if (!Panel.View.OnKey(virtualKey, modifiers, repeat: false, text))
        {
            Panel.View.TypeKey(virtualKey, modifiers, text);
        }
    }

    /// <summary>What the key hook tells while Ctrl, Shift, Alt or Win is down; nothing lets go again.</summary>
    public void Hold(HotkeyModifiers held) => Panel.View.NoteHeld(held);

    public void Type(string text)
    {
        foreach (char c in text)
        {
            Key(char.IsAsciiLetterOrDigit(c) ? char.ToUpperInvariant(c) : c == ' ' ? 0x20u : 0xFF, text: c.ToString());
        }
    }

    public static T Find<T>(DependencyObject root, string name) where T : FrameworkElement =>
        Tree(root).OfType<T>().FirstOrDefault(e => e.Name == name || FrameworkElementAutomationPeer.CreatePeerForElement(e)?.GetName() == name)
        ?? throw new InvalidOperationException($"No {typeof(T).Name} '{name}' is shown.");

    public static void Click(FrameworkElement element)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(element);
        if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider button)
        {
            button.Invoke();
        }
        else if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle)
        {
            toggle.Toggle();
        }
        else if (peer.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expander)
        {
            expander.Expand();
        }
        else
        {
            throw new InvalidOperationException($"{element.GetType().Name} '{element.Name}' cannot be clicked.");
        }
    }

    private async Task<Picture?> ComposeAsync(string name)
    {
        nint closed = PanelIfAny is { IsOpen: false } panel ? panel.Handle : 0;
        var windows = Native.ShownWindows().Where(w => w != closed).Reverse().ToList();
        Check(windows.All(Native.IsCloaked), $"{name}: a window was visible to the user");
        if (windows.Count == 0)
        {
            return null;
        }

        const int margin = 24;
        var frames = windows.ConvertAll(Native.Frame);
        int left = frames.Min(f => f.Left) - margin, top = frames.Min(f => f.Top) - margin;
        int width = frames.Max(f => f.Right) + margin - left, height = frames.Max(f => f.Bottom) + margin - top;
        var canvas = new Picture(left, top, width, height, new byte[width * height * 4]);
        for (int i = 0; i < canvas.Bgra.Length; i += 4)
        {
            (canvas.Bgra[i], canvas.Bgra[i + 1], canvas.Bgra[i + 2], canvas.Bgra[i + 3]) = (0x6E, 0x62, 0x58, 0xFF);
        }

        if (PowerManager.DisplayStatus == DisplayStatus.Off)
        {
            // Then Windows draws no window.
            await DrawContentAsync(canvas);
            return canvas;
        }

        var pictures = await Task.Run(() => windows.ConvertAll(Native.Capture));
        for (int i = 0; i < windows.Count; i++)
        {
            if (pictures[i] is { } picture)
            {
                if (Native.ClassOf(windows[i]) != "WinUIDesktopWin32WindowClass")
                {
                    ClearBlack(picture);
                }

                Draw(canvas, picture, frames[i]);
            }
        }

        return canvas;
    }

    /// <summary>What the app draws in its windows: all but title bars, shadows and popups.</summary>
    private async Task DrawContentAsync(Picture canvas)
    {
        var shown = new List<FrameworkElement?> { PanelIfAny is { IsOpen: true } panel ? panel.View : null, PanelIfAny?.Viewer?.View, SettingsIfAny?.View };
        shown.AddRange(Member<List<Viewer.FloatWindow>>(app, "floats").Select(window => window.Content as FrameworkElement));
        var drawn = new List<(Picture Ground, List<Task<Picture>> Parts)>();
        foreach (var root in shown.Where(view => view?.XamlRoot is { IsHostVisible: true }).Select(view => view!.XamlRoot))
        {
            var content = (FrameworkElement)root.Content;
            var corner = PlaceOf(content);
            var ground = Paper(content, corner.X, corner.Y, (int)Math.Ceiling(content.ActualWidth * root.RasterizationScale), (int)Math.Ceiling(content.ActualHeight * root.RasterizationScale));
            drawn.Add((ground, [.. PartsOf(content).Select(part => RenderAsync(part, PlaceOf(part).X, PlaceOf(part).Y))]));

            global::Windows.Graphics.PointInt32 PlaceOf(FrameworkElement part) =>
                root.CoordinateConverter.ConvertLocalToScreen(CornerOf(part, content));
        }

        // All at once, as each waits for a frame.
        await Task.WhenAll(drawn.SelectMany(window => window.Parts));
        foreach (var (ground, parts) in drawn)
        {
            DrawOn(ground);
            parts.ForEach(part => DrawOn(part.Result));
        }

        void DrawOn(Picture picture) => Draw(canvas, picture, new Native.Rect
        {
            Left = Math.Max(picture.Left, canvas.Left),
            Top = Math.Max(picture.Top, canvas.Top),
            Right = Math.Min(picture.Left + picture.Width, canvas.Left + canvas.Width),
            Bottom = Math.Min(picture.Top + picture.Height, canvas.Top + canvas.Height),
        });
    }

    /// <summary>The left upper corner of a part. A mirrored layout counts from the right. A text is drawn as wide as its line, not as its words.</summary>
    private static global::Windows.Foundation.Point CornerOf(FrameworkElement part, FrameworkElement whole)
    {
        var place = part.TransformToVisual(whole).TransformBounds(new(0, 0, part.RenderSize.Width, part.RenderSize.Height));
        return new(whole.FlowDirection == FlowDirection.RightToLeft ? whole.ActualWidth - place.Right : place.Left, place.Top);
    }

    /// <summary>The element itself, or its children where one lies far outside, such as a tab without room: a picture of all would hold that too.</summary>
    private static IEnumerable<FrameworkElement> PartsOf(FrameworkElement element)
    {
        return HasOutside(element) ? ChildrenOf(element).SelectMany(PartsOf) : [element];

        // What is scrolled away is cut off.
        bool HasOutside(FrameworkElement parent) => parent is not ScrollContentPresenter && ChildrenOf(parent).Any(child =>
        {
            var place = child.TransformToVisual(element).TransformBounds(new(0, 0, child.ActualWidth, child.ActualHeight));
            return place.Left < -20 || place.Top < -20 || place.Right > element.ActualWidth + 20 || place.Bottom > element.ActualHeight + 20 || HasOutside(child);
        });

        static IEnumerable<FrameworkElement> ChildrenOf(FrameworkElement parent) =>
            Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent)).Select(i => VisualTreeHelper.GetChild(parent, i)).OfType<FrameworkElement>()
                .Where(child => child.Visibility == Visibility.Visible && child.ActualWidth > 0 && child.ActualHeight > 0);
    }

    private static async Task<Picture> RenderAsync(UIElement element, int left, int top)
    {
        var target = new RenderTargetBitmap();
        await target.RenderAsync(element);
        return new Picture(left, top, target.PixelWidth, target.PixelHeight, (await target.GetPixelsAsync()).ToArray());
    }

    /// <summary>The plain ground of the element's theme.</summary>
    private static Picture Paper(FrameworkElement element, int left, int top, int width, int height)
    {
        var paper = new Picture(left, top, width, height, new byte[width * height * 4]);
        MemoryMarshal.Cast<byte, uint>(paper.Bgra.AsSpan()).Fill(element.ActualTheme == ElementTheme.Dark ? 0xFF202020 : 0xFFF3F3F3);
        return paper;
    }

    /// <summary>PrintWindow draws the see-through parts of a popup's window in solid black.</summary>
    private static void ClearBlack(Picture picture)
    {
        for (int i = 0; i < picture.Bgra.Length; i += 4)
        {
            if ((BitConverter.ToInt32(picture.Bgra, i) & 0xFFFFFF) == 0)
            {
                picture.Bgra[i + 3] = 0;
            }
        }
    }

    private static bool IsFlat(Picture picture)
    {
        var colors = new HashSet<int>();
        for (int i = 0; i < picture.Bgra.Length && colors.Count < 12; i += 4 * 7)
        {
            colors.Add(BitConverter.ToInt32(picture.Bgra, i));
        }

        return colors.Count < 12;
    }

    public static string Short(string? text) => text is null ? "" : text.ReplaceLineEndings(" ") is { Length: > 50 } s ? s[..50] + "..." : text;

    /// <summary>Every element under <paramref name="root"/> that is laid out, parents first.</summary>
    public static IEnumerable<FrameworkElement> Tree(DependencyObject root)
    {
        if (root is FrameworkElement { Visibility: Visibility.Collapsed })
        {
            yield break;
        }

        if (root is FrameworkElement element)
        {
            yield return element;
        }

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            foreach (var child in Tree(VisualTreeHelper.GetChild(root, i)))
            {
                yield return child;
            }
        }
    }

    public static T Member<T>(object owner, string name) =>
        (T)(owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(owner)
            ?? throw new InvalidOperationException($"{owner.GetType().Name}.{name} is not set."));

    public static object? Call(object owner, string name, params object?[] arguments) =>
        owner.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(m => m.Name == name && m.GetParameters().Length == arguments.Length).Invoke(owner, arguments);

    public Task SeedDemoAsync() => Demo.SeedAsync(app);

    public Task SeedPictureAsync(int width = 640, int height = 360) => Demo.AddPictureAsync(app, width, height);

    public Task<ClipEntry?> AddTextAsync(string text, string from = "Notepad", double minutesAgo = 0) => app.History.AddAsync(CopyOf(text, from, minutesAgo));

    /// <summary>Changes an item as another window or bclip would.</summary>
    public Task ChangeTextAsync(long id, string text) => app.History.SaveEditAsync(new ClipEditRequest(CopyOf(text, "Notepad", 0), id, AsCopy: false));

    private static ClipCapture CopyOf(string text, string from, double minutesAgo) => new()
    {
        Formats = [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(text))],
        CapturedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
        Source = new SourceAppInfo(from, null, from),
    };

    private static void Draw(Picture canvas, Picture window, Native.Rect frame)
    {
        for (int y = Math.Max(frame.Top, window.Top); y < Math.Min(frame.Bottom, window.Top + window.Height); y++)
        {
            int from = ((y - window.Top) * window.Width + (frame.Left - window.Left)) * 4;
            int to = ((y - canvas.Top) * canvas.Width + (frame.Left - canvas.Left)) * 4;
            for (int x = frame.Left; x < frame.Right; x++, from += 4, to += 4)
            {
                int alpha = window.Bgra[from + 3];
                for (int c = 0; c < 3; c++)
                {
                    canvas.Bgra[to + c] = (byte)Math.Min(255, window.Bgra[from + c] + (canvas.Bgra[to + c] * (255 - alpha) / 255));
                }
            }
        }
    }
}
