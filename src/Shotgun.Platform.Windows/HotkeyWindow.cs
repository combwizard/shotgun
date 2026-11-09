using System.Runtime.InteropServices;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Settings;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Shotgun.Platform.Windows;

/// <summary>Outcome of a RegisterHotKey call. Never assume success (V1.md 1.2).</summary>
/// <param name="Win32Error">0 on success; 1409 = ERROR_HOTKEY_ALREADY_REGISTERED (another app owns the chord).</param>
public sealed record HotkeyRegistration(HotkeyChord Chord, bool Success, int Win32Error)
{
    public const int ErrorHotkeyAlreadyRegistered = 1409;

    public bool IsConflict => Win32Error == ErrorHotkeyAlreadyRegistered;

    public string Describe() => Success ? $"{Chord} registered"
        : IsConflict ? $"{Chord} is already used by another application (for example ShareX)"
        : $"{Chord} could not be registered (Win32 error {Win32Error})";
}

/// <summary>
/// A message-only window on the UI thread. Avalonia's Win32 message loop dispatches WM_HOTKEY to it like to any
/// other window of the thread. Also the owner window for clipboard calls. Create and use on the UI thread.
/// </summary>
public sealed unsafe class HotkeyWindow : IDisposable
{
    private const string ClassName = "Shotgun.HotkeyWindow";
    private static readonly WNDPROC s_wndProc = WndProc; // rooted for the process lifetime (CsWin32 marshals it as a delegate)
    private static HotkeyWindow? s_instance;
    private static bool s_classRegistered;
    private readonly Dictionary<int, HotkeyChord> _registered = [];
    private HWND _hwnd;

    public HotkeyWindow()
    {
        if (s_instance != null) throw new InvalidOperationException("only one HotkeyWindow per process");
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
            _hwnd = PInvoke.CreateWindowEx(0, cls, cls, 0, 0, 0, 0, 0, new HWND(-3) /* HWND_MESSAGE */, HMENU.Null, (HINSTANCE)hInstance.Value, null);
        }
        if (_hwnd.IsNull) throw new InvalidOperationException($"CreateWindowEx(HWND_MESSAGE) failed: {Marshal.GetLastPInvokeError()}");
        s_instance = this;
    }

    /// <summary>Raised on the UI thread with the hotkey id.</summary>
    public event Action<int>? HotkeyPressed;

    public nint Handle => (nint)_hwnd.Value;

    /// <summary>RegisterHotKey with MOD_NOREPEAT; the result is always checked and returned.</summary>
    public HotkeyRegistration Register(int id, HotkeyChord chord)
    {
        Unregister(id);
        var mods = (HOT_KEY_MODIFIERS)(uint)chord.Modifiers | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        if (PInvoke.RegisterHotKey(_hwnd, id, mods, (uint)chord.VirtualKey))
        {
            _registered[id] = chord;
            return new HotkeyRegistration(chord, true, 0);
        }
        int err = Marshal.GetLastPInvokeError();
        return new HotkeyRegistration(chord, false, err == 0 ? -1 : err);
    }

    public void Unregister(int id)
    {
        if (_registered.Remove(id)) PInvoke.UnregisterHotKey(_hwnd, id);
    }

    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == PInvoke.WM_HOTKEY)
        {
            try
            {
                s_instance?.HotkeyPressed?.Invoke((int)wParam.Value);
            }
            catch (Exception ex)
            {
                Log.Error("hotkey handler threw", ex);
            }
            return new LRESULT(0);
        }
        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        foreach (var id in _registered.Keys.ToArray()) Unregister(id);
        if (!_hwnd.IsNull)
        {
            PInvoke.DestroyWindow(_hwnd);
            _hwnd = HWND.Null;
        }
        if (s_instance == this) s_instance = null;
    }
}
