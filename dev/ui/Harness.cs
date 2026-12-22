using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using BetterClipboard.App.Panel;
using BetterClipboard.App.Settings;
using BetterClipboard.Core.Content;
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

namespace BetterClipboard.App.Dev;

/// <summary>Drives the app in a run nobody sees (dev/ui.ps1): invented clips, scratch folders, cloaked windows.</summary>
internal sealed class Harness
{
    private readonly AppController app;
    private readonly string output;
    private int failures;

    private Harness(AppController app)
    {
        this.app = app;
        output = Directory.CreateDirectory(Path.Combine(app.Paths.DataDirectory, "out")).FullName;
    }

    public AppController App => app;

    public PanelWindow Panel => Member<PanelWindow>(app, "panel");

    /// <summary>The app makes it a moment after the start.</summary>
    private PanelWindow? PanelIfAny => app.GetType().GetField("panel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(app) as PanelWindow;

    public SettingsWindow Settings => Member<SettingsWindow>(app, "settingsWindow");

    /// <summary>Before the app starts: hides its windows and points every source it reads at an empty scratch folder.</summary>
    public static void Attach()
    {
        Native.HideThisThreadsWindows();
        string data = Environment.GetEnvironmentVariable("BETTERCLIPBOARD_DATA_DIR")!;
        foreach (string source in new[] { "SHAREX", "SCREENSHOTS", "PSREADLINE", "CLAUDE", "CODEX", "NOTEPADPP" })
        {
            Environment.SetEnvironmentVariable($"BETTERCLIPBOARD_{source}_DIR", Path.Combine(data, "sources", source));
        }

        Environment.SetEnvironmentVariable("BETTERCLIPBOARD_EVERYTHING_INSTANCE", "BetterClipboard-headless");
        Environment.SetEnvironmentVariable("BETTERCLIPBOARD_RUNMRU_KEY", @"Software\BetterClipboard-headless\RunMRU");
        new SettingsStore(Path.Combine(data, "settings.json")).Update(s => s with
        {
            InterfaceLanguage = "en",
            OpenHotkey = "Ctrl+Alt+Shift+F24",
            ImportWindowsHistoryOnStartup = false,
            Placement = FlyoutPlacement.CenterScreen,
            Theme = AppTheme.Dark,
        });
    }

    public static async void Run(AppController app)
    {
        var harness = new Harness(app);
        try
        {
            foreach (string name in Headless.Scenarios!.Split(','))
            {
                await Scenarios.All[name](harness);
            }
        }
        catch (Exception ex)
        {
            harness.Fail(ex.ToString());
        }

        Environment.Exit(harness.failures);
    }

    public bool HasFailed => failures > 0;

    public void Log(string line) => File.AppendAllText(Path.Combine(output, "log.txt"), line + Environment.NewLine);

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
        app.ShowFlyout(ForegroundContext.ForWindow(Native.GetShellWindow()));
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
    public async Task SettleAsync(int milliseconds = 350)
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
        await SettleAsync(150);
        Picture? last = null;
        for (int i = 0; i < 25; i++)
        {
            var now = await ComposeAsync(name);
            if (now is null)
            {
                Fail($"{name}: nothing is shown");
                return;
            }

            if (last is not null && !IsFlat(now) && now.Bgra.AsSpan().SequenceEqual(last.Bgra))
            {
                break;
            }

            last = now;
            await Task.Delay(100);
        }

        Check(!IsFlat(last!), $"{name}: the window stayed empty");
        await Native.SavePngAsync(Path.Combine(output, name + ".png"), last!);
    }

    /// <summary>The open dialog's or menu's button or choice of this name.</summary>
    public static FrameworkElement InPopup(XamlRoot root, string name) =>
        VisualTreeHelper.GetOpenPopupsForXamlRoot(root).SelectMany(popup => Tree(popup.Child))
            .Where(element => element is ButtonBase or MenuFlyoutItemBase)
            .First(element => element.Name == name || FrameworkElementAutomationPeer.CreatePeerForElement(element)?.GetName() == name);

    /// <summary>The names in the open menus, each with the keys shown beside it.</summary>
    public string MenuText() => string.Join(" | ", VisualTreeHelper.GetOpenPopupsForXamlRoot(Panel.View.XamlRoot).SelectMany(popup => Tree(popup.Child)).OfType<MenuFlyoutItem>()
        .Select(item => $"{item.Text} {item.KeyboardAcceleratorTextOverride}".TrimEnd()));

    /// <summary>The message at the bottom of the panel; null when there is none.</summary>
    public string? Note() => Tree(Panel.View).OfType<TextBlock>().FirstOrDefault(block => block.Name == "NoteText")?.Text;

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
        byte paper = page.ActualTheme == ElementTheme.Dark ? (byte)0x20 : (byte)0xF3;
        var whole = new Picture(0, 0, (int)Math.Ceiling(page.ActualWidth * scale), (int)Math.Ceiling(page.ActualHeight * scale), new byte[(int)Math.Ceiling(page.ActualWidth * scale) * (int)Math.Ceiling(page.ActualHeight * scale) * 4]);
        whole.Bgra.AsSpan().Fill(paper);
        foreach (var child in page.Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible && c.ActualHeight > 0))
        {
            var target = new RenderTargetBitmap();
            await target.RenderAsync(child);
            var at = child.TransformToVisual(page).TransformPoint(default);
            var part = new Picture((int)Math.Round(at.X * scale), (int)Math.Round(at.Y * scale), target.PixelWidth, target.PixelHeight, (await target.GetPixelsAsync()).ToArray());
            Draw(whole, part, new Native.Rect { Left = part.Left, Top = part.Top, Right = Math.Min(whole.Width, part.Left + part.Width), Bottom = Math.Min(whole.Height, part.Top + part.Height) });
        }

        await Native.SavePngAsync(Path.Combine(output, name + ".png"), whole);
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

    public Task SeedPictureAsync() => Demo.AddPictureAsync(app);

    public Task<ClipEntry?> AddTextAsync(string text, string from = "Notepad", double minutesAgo = 0) => app.History.AddAsync(new ClipCapture
    {
        Formats = [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(text))],
        CapturedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
        Source = new SourceAppInfo(from, null, from),
    });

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
