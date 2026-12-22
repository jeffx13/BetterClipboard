using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BetterClipboard.Core.Content;
using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Tests;

/// <summary>Runs alone: the clipboard belongs to the process's window station, so the calls of other tests would land in the private one.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class IsolatedClipboardCollection
{
    public const string Name = "Isolated clipboard";
}

/// <summary>A window station of its own has a clipboard of its own: the user's stays untouched, and so does Windows' history.</summary>
internal sealed class IsolatedClipboard : IDisposable
{
    private const uint WINSTA_ALL_ACCESS = 0x37F;
    private const uint GENERIC_ALL = 0x10000000;

    // Windows names the anonymous station after the logon session, so the test processes of one user share it.
    private readonly Semaphore processLock = new(1, 1, @"Local\BetterClipboard.Tests.IsolatedClipboard");
    private readonly nint originalStation;
    private readonly nint station;

    public IsolatedClipboard()
    {
        if (!processLock.WaitOne(TimeSpan.FromMinutes(5)))
        {
            processLock.Dispose();
            throw new TimeoutException("Another test process kept the isolated clipboard for 5 minutes.");
        }

        try
        {
            originalStation = GetProcessWindowStation();
            station = CreateWindowStationW(null, 0, WINSTA_ALL_ACCESS, 0);
            if (station == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateWindowStation failed.");
            }

            if (!SetProcessWindowStation(station))
            {
                int error = Marshal.GetLastPInvokeError();
                CloseWindowStation(station);
                throw new Win32Exception(error, "SetProcessWindowStation failed.");
            }

            // CreateDesktop creates the desktop inside the process's current window station, hence the order.
            Desktop = CreateDesktopW("BetterClipboardTests", 0, 0, 0, GENERIC_ALL, 0);
            if (Desktop == 0)
            {
                int error = Marshal.GetLastPInvokeError();
                SetProcessWindowStation(originalStation);
                CloseWindowStation(station);
                throw new Win32Exception(error, "CreateDesktop failed.");
            }
        }
        catch
        {
            processLock.Release();
            processLock.Dispose();
            throw;
        }
    }

    public nint Desktop { get; }

    public MessageWindowThread CreateWindowThread(string name) => new(name, messageOnly: true, sta: false, desktop: Desktop);

    public void Dispose()
    {
        SetProcessWindowStation(originalStation);
        CloseDesktop(Desktop);
        CloseWindowStation(station);
        processLock.Release();
        processLock.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowStationW(string? name, uint flags, uint desiredAccess, nint securityAttributes);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetProcessWindowStation();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWindowStation(nint windowStation);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateDesktopW(string name, nint device, nint devMode, uint flags, uint desiredAccess, nint securityAttributes);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseWindowStation(nint windowStation);
}

internal sealed class ClipboardProducer : IDisposable
{
    private const uint CF_UNICODETEXT = 13;
    private const uint WM_RENDERFORMAT = 0x0305;

    private readonly MessageWindowThread thread;
    private string? promisedText;

    public ClipboardProducer(IsolatedClipboard isolation)
    {
        thread = isolation.CreateWindowThread("Producer");
        thread.MessageHandler = (msg, _, _) =>
        {
            // Delayed rendering: the consumer's GetClipboardData sends this to us, the owner.
            if (msg == WM_RENDERFORMAT && promisedText is not null)
            {
                SetClipboardData(CF_UNICODETEXT, Allocate(promisedText));
                return 0;
            }

            return null;
        };
    }

    public int RendersServed { get; private set; }

    /// <summary>Gaps are waited for busily: a sleep rounds up to the system timer's tick.</summary>
    public Task WriteBurstAsync(IReadOnlyList<string> texts, TimeSpan gap = default) => thread.InvokeAsync(() =>
    {
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < texts.Count; i++)
        {
            var text = texts[i];
            WriteSession(() => SetClipboardData(CF_UNICODETEXT, Allocate(text)));
            var next = gap * (i + 1);
            while (gap > TimeSpan.Zero && clock.Elapsed < next)
            {
                Thread.SpinWait(64);
            }
        }
    });

    /// <summary>As Windows' own clipboard history does at times, so that whoever is told of the copy finds the clipboard taken.</summary>
    public Task WriteThenHoldAsync(string text, TimeSpan hold) => thread.InvokeAsync(() =>
    {
        WriteSession(() => SetClipboardData(CF_UNICODETEXT, Allocate(text)));

        // Tried again at once: a sleep would last until the timer's tick and give the consumer 15 ms to read first.
        return WhileOpen(() =>
        {
            Thread.Sleep(hold);
            return true;
        }, tryAtOnce: true);
    });

    /// <summary>As File Explorer's rename box does at every paste: one more sequence number, the same owner.</summary>
    public Task<bool> ChangeWithoutEmptyingAsync(string text) => thread.InvokeAsync(() => WhileOpen(() =>
    {
        // No EmptyClipboard: that would make this producer's window the owner, a copy of its own.
        nint memory = Allocate(text);
        if (SetClipboardData(CF_UNICODETEXT, memory) != 0)
        {
            return true;
        }

        // Windows did not take the block, so it is still ours to free.
        GlobalFree(memory);
        return false;
    }));

    public Task PromiseAsync(string text) => thread.InvokeAsync(() =>
    {
        promisedText = text;
        WriteSession(() => SetClipboardData(CF_UNICODETEXT, 0));
    });

    public async Task<string?> ReadTextAsync() =>
        await ReadAsync(() => CF_UNICODETEXT) is { } bytes ? UnicodeTextCodec.Decode(bytes) : null;

    public Task WriteFormatsAsync(params (string Name, byte[] Data)[] formats) => thread.InvokeAsync(() => WriteSession(() =>
    {
        foreach (var (name, data) in formats)
        {
            nint memory = GlobalAlloc(GMEM_MOVEABLE, (nuint)data.Length);
            nint pointer = GlobalLock(memory);
            Marshal.Copy(data, 0, pointer, data.Length);
            GlobalUnlock(memory);
            SetClipboardData(Clipboard.ClipboardFormatRegistry.GetOrRegisterId(name), memory);
        }
    }));

    public Task<byte[]?> ReadFormatAsync(string name) => ReadAsync(() => Clipboard.ClipboardFormatRegistry.GetOrRegisterId(name));

    public void Dispose() => thread.Dispose();

    private Task<byte[]?> ReadAsync(Func<uint> format) => thread.InvokeAsync(() => WhileOpen(() =>
    {
        nint handle = GetClipboardData(format());
        if (handle == 0)
        {
            return null;
        }

        var bytes = new byte[(int)GlobalSize(handle)];
        nint pointer = GlobalLock(handle);
        Marshal.Copy(pointer, bytes, 0, bytes.Length);
        GlobalUnlock(handle);
        return bytes;
    }));

    private void WriteSession(Action fill) => WhileOpen(() =>
    {
        EmptyClipboard();
        fill();
        return true;
    });

    private T WhileOpen<T>(Func<T> work, bool tryAtOnce = false)
    {
        long deadline = Environment.TickCount64 + 2000;
        while (!OpenClipboard(thread.Handle))
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new IOException("The isolated clipboard stayed locked.");
            }

            if (!tryAtOnce)
            {
                Thread.Sleep(1);
            }
        }

        try
        {
            return work();
        }
        finally
        {
            CloseClipboard();
        }
    }

    private nint Allocate(string text)
    {
        if (ReferenceEquals(text, promisedText))
        {
            RendersServed++;
        }

        var bytes = UnicodeTextCodec.Encode(text);
        nint memory = GlobalAlloc(GMEM_MOVEABLE, (nuint)bytes.Length);
        nint pointer = GlobalLock(memory);
        Marshal.Copy(bytes, 0, pointer, bytes.Length);
        GlobalUnlock(memory);
        return memory;
    }
}
