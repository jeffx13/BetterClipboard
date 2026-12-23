using System.Runtime.InteropServices;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Localization;
using BetterClipboard.Windows.Diagnostics;
using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Shell;

public sealed record TrayMenuItem(string Text, Action? Invoke, bool IsChecked = false)
{
    public static TrayMenuItem Separator { get; } = new(string.Empty, null);
}

/// <summary>The icon in the notification area with its menu and notifications.</summary>
public sealed class TrayIcon : IDisposable
{
    internal const uint CallbackMessage = WM_APP + 0x40;
    internal const uint NIN_SELECT = WM_USER;
    internal const uint NIN_BALLOONUSERCLICK = WM_USER + 5;
    private const uint NIN_KEYSELECT = WM_USER + 1;

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    private const uint NIIF_INFO = 0x1, NIIF_NOSOUND = 0x10;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const uint MF_STRING = 0x0, MF_CHECKED = 0x8, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100, TPM_NONOTIFY = 0x80, TPM_LAYOUTRTL = 0x8000;
    private const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10;
    private const int SM_CXSMICON = 49, SM_CYSMICON = 50;

    private const uint IconId = 1;
    private const string WindowTitle = "BetterClipboard Tray";
    private const nuint RetryTimer = 0xB0C1;
    private const int MostTries = 30;

    private readonly MessageWindowThread window = new("Tray", messageOnly: false);
    private readonly uint taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly Func<uint, NOTIFYICONDATAW, bool> notify;
    private readonly TimeSpan retryInterval;
    private string iconPath;
    private nint icon;
    private string tooltip;
    private bool added;
    private int tries;
    private Notification? shown;
    private Notification? waiting;

    public TrayIcon(string iconPath, string tooltip)
        : this(iconPath, tooltip, (command, data) => Headless.IsOn || Shell_NotifyIcon(command, data), TimeSpan.FromSeconds(2))
    {
    }

    internal TrayIcon(string iconPath, string tooltip, Func<uint, NOTIFYICONDATAW, bool> notify, TimeSpan retryInterval)
    {
        this.iconPath = iconPath;
        this.tooltip = tooltip;
        this.notify = notify;
        this.retryInterval = retryInterval;
        window.MessageHandler = OnMessage;
        window.InvokeAsync(() =>
        {
            LoadIcon();
            Add();
        }).GetAwaiter().GetResult();
    }

    public event EventHandler? Invoked;

    /// <summary>Another program or Windows wants the app to end.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Asked each time the menu opens.</summary>
    public Func<IReadOnlyList<TrayMenuItem>>? MenuProvider { get; set; }

    public void Show(string picturePath, string text) => window.Post(() =>
    {
        tooltip = text;
        if (picturePath != iconPath)
        {
            iconPath = picturePath;
            LoadIcon();
        }

        if (added)
        {
            Change();
        }
    });

    public void ShowNotification(string title, string text, Action? clicked = null) => window.Post(() =>
    {
        waiting = new Notification(title, text, clicked);
        ShowWaiting();
    });

    public void Dispose()
    {
        try
        {
            window.InvokeAsync(Remove).Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException ex)
        {
            AppLog.Warn($"Removing the tray icon failed: {ex.InnerException?.Message}");
        }

        window.Dispose();
    }

    /// <summary>The window behind a process's icon, or 0. Look for it while the process runs.</summary>
    internal static nint FindWindowOf(int processId)
    {
        nint found = 0;
        while ((found = FindWindowEx(0, found, null, WindowTitle)) != 0)
        {
            GetWindowThreadProcessId(found, out uint owner);
            if (owner == (uint)processId)
            {
                break;
            }
        }

        return found;
    }

    /// <summary>Removes the icon and the notification of a process that crashed; Windows keeps them otherwise.</summary>
    internal static unsafe void RemoveLeftover(nint iconWindow)
    {
        if (iconWindow != 0)
        {
            var data = new NOTIFYICONDATAW { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = iconWindow, uID = IconId, uFlags = NIF_INFO };
            Shell_NotifyIcon(NIM_MODIFY, data);
            Shell_NotifyIcon(NIM_DELETE, data);
        }
    }

    private void Add()
    {
        // When Explorer answers too late, adding fails and the icon is there all the same.
        added = notify(NIM_ADD, Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP)) || Change();
        if (!added && ++tries <= MostTries)
        {
            SetTimer(window.Handle, RetryTimer, (uint)retryInterval.TotalMilliseconds, 0);
            return;
        }

        KillTimer(window.Handle, RetryTimer);
        tries = 0;
        if (!added)
        {
            AppLog.Warn("Explorer took no tray icon; it is added when Explorer starts again.");
            return;
        }

        var version = Data(0);
        version.uTimeoutOrVersion = NOTIFYICON_VERSION_4;
        notify(NIM_SETVERSION, version);
        ShowWaiting();
    }

    private bool Change() => notify(NIM_MODIFY, Data(NIF_ICON | NIF_TIP | NIF_SHOWTIP));

    private void Remove()
    {
        KillTimer(window.Handle, RetryTimer);
        if (added)
        {
            if (shown is not null)
            {
                // Without a text, this takes the notification back. It would outlive its icon.
                notify(NIM_MODIFY, Data(NIF_INFO));
            }

            notify(NIM_DELETE, Data(0));
            added = false;
        }

        if (icon != 0)
        {
            DestroyIcon(icon);
            icon = 0;
        }
    }

    private void ShowWaiting()
    {
        if (!added || waiting is not { } next)
        {
            return;
        }

        (shown, waiting) = (next, null);
        var data = Data(NIF_INFO);
        data.dwInfoFlags = NIIF_INFO | NIIF_NOSOUND;
        unsafe
        {
            Copy(next.Title, data.szInfoTitle, 64);
            Copy(next.Text, data.szInfo, 256);
        }

        if (!notify(NIM_MODIFY, data))
        {
            AppLog.Warn("Windows did not take a notification.");
        }
    }

    private nint? OnMessage(uint message, nint wParam, nint lParam)
    {
        if (message == taskbarCreated)
        {
            // Explorer has started again, or the main screen has another scaling.
            LoadIcon();
            Add();
            return 0;
        }

        switch (message)
        {
            case WM_TIMER when (nuint)wParam == RetryTimer:
                Add();
                return 0;

            // Without wParam, another program called the end of the session off.
            case WM_CLOSE:
            case WM_ENDSESSION when wParam != 0:
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return 0;

            case CallbackMessage:
                OnIconEvent((uint)(lParam & 0xFFFF), x: (short)(wParam & 0xFFFF), y: (short)((wParam >> 16) & 0xFFFF));
                return 0;

            default:
                return null;
        }
    }

    private void OnIconEvent(uint what, int x, int y)
    {
        switch (what)
        {
            case NIN_SELECT or NIN_KEYSELECT:
                Invoked?.Invoke(this, EventArgs.Empty);
                break;
            case WM_CONTEXTMENU:
                ShowMenu(x, y);
                break;
            case NIN_BALLOONUSERCLICK when shown is { Clicked: { } clicked }:
                shown = shown with { Clicked = null };
                clicked();
                break;
        }
    }

    private void ShowMenu(int x, int y)
    {
        var items = MenuProvider?.Invoke() ?? [];
        nint menu = CreatePopupMenu();
        for (int i = 0; i < items.Count; i++)
        {
            bool isSeparator = items[i] == TrayMenuItem.Separator;
            AppendMenu(menu, isSeparator ? MF_SEPARATOR : MF_STRING | (items[i].IsChecked ? MF_CHECKED : 0), (nuint)(i + 1), isSeparator ? null : items[i].Text);
        }

        // Without both calls around it, the menu stays open when the user clicks elsewhere.
        SetForegroundWindow(window.Handle);
        uint direction = UiText.Current.IsRightToLeft ? TPM_LAYOUTRTL : 0;
        int chosen = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY | direction, x, y, window.Handle, 0);
        PostMessage(window.Handle, WM_NULL, 0, 0);
        DestroyMenu(menu);
        if (chosen > 0)
        {
            items[chosen - 1].Invoke?.Invoke();
        }
    }

    private unsafe NOTIFYICONDATAW Data(uint flags)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = window.Handle,
            uID = IconId,
            uFlags = flags,
            uCallbackMessage = CallbackMessage,
            hIcon = icon,
        };
        Copy(tooltip, data.szTip, 128);
        return data;
    }

    private static unsafe void Copy(string text, char* target, int capacity) => text.AsSpan(0, Math.Min(text.Length, capacity - 1)).CopyTo(new Span<char>(target, capacity));

    private void LoadIcon()
    {
        // Not GetDpiForSystem: that stays what it was when the app started.
        uint dpi = (uint)Math.Round(MonitorLookup.FromPoint(default).Scale * 96);
        nint loaded = LoadImage(0, iconPath, IMAGE_ICON, GetSystemMetricsForDpi(SM_CXSMICON, dpi), GetSystemMetricsForDpi(SM_CYSMICON, dpi), LR_LOADFROMFILE);
        if (loaded == 0)
        {
            AppLog.Warn($"The tray icon {iconPath} could not be loaded (error {Marshal.GetLastPInvokeError()}).");
            return;
        }

        if (icon != 0)
        {
            DestroyIcon(icon);
        }

        icon = loaded;
    }

    private sealed record Notification(string Title, string Text, Action? Clicked);
}
