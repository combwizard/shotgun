using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Shotgun.Core.Diagnostics;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Shotgun.Platform.Windows;

/// <summary>
/// A dedicated thread that owns the clipboard: an STA thread with a message-only window and its own message loop.
/// SetClipboardData copies each block into system memory on the calling thread (~58 MB, 15-50 ms, for a 4K image
/// whose PNG does not compress), so doing it on the UI thread would freeze the UI for that long. The Win32 clipboard
/// (not OLE) needs only a thread with a window that keeps pumping messages (other applications send the owner
/// WM_DESTROYCLIPBOARD), which this thread does. Work is queued and runs in order, one item at a time.
/// </summary>
public sealed class ClipboardThread : IDisposable
{
    private const string ClassName = "Shotgun.ClipboardOwner";
    private const uint WmRunQueue = 0x8000 + 1; // WM_APP + 1
    private static readonly WNDPROC s_wndProc = WndProc;
    private static readonly ConcurrentDictionary<nint, ClipboardThread> s_byHwnd = new();
    private readonly ConcurrentQueue<Action<nint>> _queue = new();
    private readonly TaskCompletionSource<nint> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;
    private nint _hwnd;

    public ClipboardThread()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "clipboard" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>The owner window (on the clipboard thread), once created.</summary>
    public Task<nint> Ready => _ready.Task;

    /// <summary>Runs <paramref name="work"/> on the clipboard thread with the owner window; completes with its result.</summary>
    public async Task<T> InvokeAsync<T>(Func<nint, T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var hwnd = await _ready.Task.ConfigureAwait(false);
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue(owner =>
        {
            try
            {
                tcs.TrySetResult(work(owner));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        if (!Post(hwnd, WmRunQueue))
        {
            throw new InvalidOperationException($"PostMessage to the clipboard thread failed: {Marshal.GetLastPInvokeError()}");
        }
        return await tcs.Task.ConfigureAwait(false);
    }

    private unsafe void Run()
    {
        try
        {
            var hInstance = PInvoke.GetModuleHandle((char*)null);
            fixed (char* cls = ClassName)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = s_wndProc,
                    hInstance = (HINSTANCE)hInstance.Value,
                    lpszClassName = cls,
                };
                PInvoke.RegisterClassEx(in wc); // fails harmlessly if already registered
                var hwnd = PInvoke.CreateWindowEx(0, cls, cls, 0, 0, 0, 0, 0, new HWND(-3) /* HWND_MESSAGE */, HMENU.Null, (HINSTANCE)hInstance.Value, null);
                if (hwnd.IsNull) throw new InvalidOperationException($"CreateWindowEx(HWND_MESSAGE) failed: {Marshal.GetLastPInvokeError()}");
                _hwnd = (nint)hwnd.Value;
            }
            s_byHwnd[_hwnd] = this;
            _ready.TrySetResult(_hwnd);
            while (PInvoke.GetMessage(out var msg, HWND.Null, 0, 0) > 0) PInvoke.DispatchMessage(in msg);
        }
        catch (Exception ex)
        {
            Log.Error("clipboard thread failed", ex);
            _ready.TrySetException(ex);
        }
        finally
        {
            if (_hwnd != 0)
            {
                s_byHwnd.TryRemove(_hwnd, out _);
                PInvoke.DestroyWindow(new HWND((void*)_hwnd));
            }
        }
    }

    private static unsafe bool Post(nint hwnd, uint msg) => PInvoke.PostMessage(new HWND((void*)hwnd), msg, default, default);

    private void Drain()
    {
        while (_queue.TryDequeue(out var work)) work(_hwnd);
    }

    private static unsafe LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == WmRunQueue && s_byHwnd.TryGetValue((nint)hwnd.Value, out var self))
        {
            self.Drain();
            return new LRESULT(0);
        }
        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static unsafe void PostQuit(nint hwnd) => PInvoke.PostMessage(new HWND((void*)hwnd), 0x0012 /* WM_QUIT */, default, default);

    public void Dispose()
    {
        if (_hwnd != 0) PostQuit(_hwnd);
    }
}
