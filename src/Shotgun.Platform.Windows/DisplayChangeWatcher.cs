using System.Runtime.InteropServices;
using Shotgun.Core.Diagnostics;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Shotgun.Platform.Windows;

/// <summary>
/// Raises <see cref="DisplayChanged"/> on WM_DISPLAYCHANGE (resolution, layout, rotation, HDR on or off). A hidden,
/// never-shown top-level window of our own: message-only windows (like <see cref="HotkeyWindow"/>) receive no
/// broadcasts. Create and dispose on the UI thread, whose message loop dispatches to it.
/// </summary>
public sealed unsafe class DisplayChangeWatcher : IDisposable
{
    private const string ClassName = "Shotgun.DisplayChangeWatcher";
    private static readonly WNDPROC s_wndProc = WndProc; // rooted for the process lifetime
    private static DisplayChangeWatcher? s_instance;
    private static bool s_classRegistered;
    private HWND _hwnd;

    public DisplayChangeWatcher()
    {
        if (s_instance != null) throw new InvalidOperationException("only one DisplayChangeWatcher per process");
        var hInstance = PInvoke.GetModuleHandle((char*)null);
        fixed (char* cls = ClassName)
        {
            if (!s_classRegistered)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = s_wndProc,
                    hInstance = (HINSTANCE)hInstance.Value,
                    lpszClassName = cls,
                };
                if (PInvoke.RegisterClassEx(in wc) == 0) throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastPInvokeError()}");
                s_classRegistered = true;
            }
            // WS_POPUP, never shown; WS_EX_TOOLWINDOW keeps it out of Alt+Tab even if something showed it.
            _hwnd = PInvoke.CreateWindowEx(WINDOW_EX_STYLE.WS_EX_TOOLWINDOW, cls, cls, WINDOW_STYLE.WS_POPUP, 0, 0, 0, 0, HWND.Null, HMENU.Null, (HINSTANCE)hInstance.Value, null);
        }
        if (_hwnd.IsNull) throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastPInvokeError()}");
        s_instance = this;
    }

    /// <summary>Raised on the UI thread after a display change.</summary>
    public event Action? DisplayChanged;

    /// <summary>
    /// Raised on the UI thread for WM_SETTINGCHANGE (the work area moves with the taskbar; a scale change is broadcast
    /// as one) and WM_DPICHANGED, with what happened. Many setting changes have nothing to do with displays: the
    /// handler re-reads the monitor list (debounced) and compares.
    /// </summary>
    public event Action<string>? EnvironmentChanged;

    /// <summary>The watcher's own window (harness: it posts setting changes only to this window of ours).</summary>
    public nint Handle => (nint)_hwnd.Value;

    private const uint WmSettingChange = 0x001A, WmDpiChanged = 0x02E0, SpiSetWorkArea = 0x002F;

    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg is WmSettingChange or WmDpiChanged)
        {
            string why = msg == WmDpiChanged ? "WM_DPICHANGED"
                : wParam.Value == SpiSetWorkArea ? "WM_SETTINGCHANGE (work area)"
                : wParam.Value == SystemAnimations.SettingChangedAction ? "WM_SETTINGCHANGE (animations)"
                : "WM_SETTINGCHANGE";
            try
            {
                s_instance?.EnvironmentChanged?.Invoke(why);
            }
            catch (Exception ex)
            {
                Log.Error("setting change handler threw", ex);
            }
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }
        if (msg == PInvoke.WM_DISPLAYCHANGE)
        {
            Log.Info($"WM_DISPLAYCHANGE: {(uint)lParam.Value & 0xFFFF}x{((uint)lParam.Value >> 16) & 0xFFFF}, {wParam.Value} bpp");
            try
            {
                s_instance?.DisplayChanged?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error("display change handler threw", ex);
            }
            return new LRESULT(0);
        }
        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (!_hwnd.IsNull)
        {
            PInvoke.DestroyWindow(_hwnd);
            _hwnd = HWND.Null;
        }
        if (s_instance == this) s_instance = null;
    }
}
