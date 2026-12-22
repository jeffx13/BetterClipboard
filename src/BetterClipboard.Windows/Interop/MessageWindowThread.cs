using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using BetterClipboard.Core.Diagnostics;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Interop;

/// <summary>A hidden window on a thread of its own: a hook or a clipboard listener must not wait for the UI thread.</summary>
public sealed class MessageWindowThread : IDisposable
{
    private const uint WM_INVOKE = WM_APP + 0x100;

    private const uint WS_POPUP = 0x80000000;

    private const uint WS_EX_TOOLWINDOW = 0x00000080;

    private readonly ConcurrentQueue<(Action Run, Action? Abandon)> pending = new();
    private readonly Thread thread;
    private readonly string name;
    private readonly bool messageOnly;

    private readonly nint desktop;

    private readonly string? requestedClassName;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WndProc? wndProc;
    private string? className;
    private nint classNamePointer;
    private nint instance;
    private volatile bool disposed;

    public MessageWindowThread(string name, bool messageOnly = true, bool sta = false, ThreadPriority priority = ThreadPriority.Normal, nint desktop = 0, string? className = null)
    {
        if (sta && desktop != 0)
        {
            throw new ArgumentException("A desktop override requires an MTA thread (STA threads already own a COM window).", nameof(desktop));
        }

        this.name = name;
        this.messageOnly = messageOnly;
        this.desktop = desktop;
        requestedClassName = className;
        thread = new Thread(Run) { IsBackground = true, Name = $"BetterClipboard.{name}", Priority = priority };
        if (sta)
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();

        // A window that cannot be created is told here, not later by an object that is only half alive.
        ready.Task.GetAwaiter().GetResult();
    }

    public nint Handle { get; private set; }

    public Func<uint, nint, nint, nint?>? MessageHandler { get; set; }

    private bool IsCurrentThread => Environment.CurrentManagedThreadId == thread.ManagedThreadId;

    public bool Post(Action action) => Enqueue(action, null);

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        if (IsCurrentThread)
        {
            try
            {
                return Task.FromResult(func());
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool queued = Enqueue(
            () =>
            {
                try
                {
                    completion.TrySetResult(func());
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            },
            () => completion.TrySetException(new ObjectDisposedException(nameof(MessageWindowThread))));

        return queued ? completion.Task : Task.FromException<T>(new ObjectDisposedException(nameof(MessageWindowThread)));
    }

    public Task InvokeAsync(Action action)
    {
        return InvokeAsync(() =>
        {
            action();
            return true;
        });
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        // Queue the destroy before flipping the flag so it is accepted; everything queued after it is abandoned.
        pending.Enqueue((() => DestroyWindow(Handle), null));
        PostMessage(Handle, WM_INVOKE, 0, 0);
        disposed = true;
        if (!IsCurrentThread)
        {
            thread.Join(TimeSpan.FromSeconds(3));
        }
    }

    private void Run()
    {
        try
        {
            // Before every other user32 call: the first one binds the thread to a desktop, and a thread with windows cannot
            // switch.
            if (desktop != 0 && !SetThreadDesktop(desktop))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"SetThreadDesktop failed for {name}.");
            }

            instance = GetModuleHandle(null);
            wndProc = WindowProcedure;
            // A unique name by default: two windows of the same purpose (tests run many) never collide.
            className = requestedClassName ?? $"BetterClipboard.{name}.{Guid.NewGuid():N}";
            classNamePointer = Marshal.StringToHGlobalUni(className);
            var windowClass = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
                hInstance = instance,
                lpszClassName = classNamePointer,
            };
            if (RegisterClassEx(windowClass) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"RegisterClassEx failed for {name}.");
            }

            Handle = messageOnly
                ? CreateWindowEx(0, className, $"BetterClipboard {name}", 0, 0, 0, 0, 0, HWND_MESSAGE, 0, instance, 0)
                : CreateWindowEx(WS_EX_TOOLWINDOW, className, $"BetterClipboard {name}", WS_POPUP, 0, 0, 0, 0, 0, 0, instance, 0);
            if (Handle == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"CreateWindowEx failed for {name}.");
            }

            ready.TrySetResult();
        }
        catch (Exception ex)
        {
            ready.TrySetException(ex);
            Cleanup();
            return;
        }

        while (GetMessage(out var message, 0, 0, 0) > 0)
        {
            TranslateMessage(message);
            DispatchMessage(message);
        }

        Cleanup();
    }

    private nint WindowProcedure(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (msg == WM_INVOKE)
            {
                while (pending.TryDequeue(out var work))
                {
                    try
                    {
                        work.Run();
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error($"Action on {name} thread failed.", ex);
                    }
                }

                return 0;
            }

            if (msg == WM_DESTROY)
            {
                MessageHandler?.Invoke(msg, wParam, lParam);
                PostQuitMessage(0);
                return 0;
            }

            var handled = MessageHandler?.Invoke(msg, wParam, lParam);
            if (handled.HasValue)
            {
                return handled.Value;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"Message 0x{msg:X4} handler on {name} thread failed.", ex);
        }

        // Only Dispose ends this window. DefWindowProc would destroy it when a program that closes this app sends WM_CLOSE to each
        // of its windows.
        return msg == WM_CLOSE ? 0 : DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void Cleanup()
    {
        if (className is not null)
        {
            UnregisterClass(className, instance);
        }

        if (classNamePointer != 0)
        {
            Marshal.FreeHGlobal(classNamePointer);
            classNamePointer = 0;
        }

        // Anything still queued can never run now: fault InvokeAsync awaiters rather than leaving them hanging.
        while (pending.TryDequeue(out var work))
        {
            try
            {
                work.Abandon?.Invoke();
            }
            catch (Exception ex)
            {
                AppLog.Error($"Abandoning queued work on {name} thread failed.", ex);
            }
        }
    }

    private bool Enqueue(Action run, Action? abandon)
    {
        if (disposed)
        {
            return false;
        }

        pending.Enqueue((run, abandon));
        if (PostMessage(Handle, WM_INVOKE, 0, 0))
        {
            return true;
        }

        // The window died between the check and now; Cleanup abandons the item.
        return !disposed;
    }
}
