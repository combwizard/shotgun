using Shotgun.Core.Geometry;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Shotgun.Platform.Windows;

public enum CornerPreference
{
    Default = 0,
    DoNotRound = 1,
    Round = 2,
    RoundSmall = 3,
}

/// <summary>
/// DWM attributes and placement for our own windows. Every mutating call checks that the window belongs to this
/// process and does nothing otherwise.
/// </summary>
public static unsafe class Dwm
{
    /// <summary>True if <paramref name="hwnd"/> is non-null and owned by this process.</summary>
    public static bool IsOwnWindow(nint hwnd)
    {
        if (hwnd == 0) return false;
        uint pid;
        _ = PInvoke.GetWindowThreadProcessId(new HWND(hwnd), &pid);
        return pid == (uint)Environment.ProcessId;
    }

    public static void SetImmersiveDarkMode(nint hwnd, bool dark)
    {
        if (!IsOwnWindow(hwnd)) return;
        BOOL v = dark;
        PInvoke.DwmSetWindowAttribute(new HWND(hwnd), DWMWINDOWATTRIBUTE.DWMWA_USE_IMMERSIVE_DARK_MODE, &v, (uint)sizeof(BOOL));
    }

    /// <summary>Kills the DWM show/hide animation so a window appears on the very next composition frame.</summary>
    public static void DisableTransitions(nint hwnd)
    {
        if (!IsOwnWindow(hwnd)) return;
        BOOL v = true;
        PInvoke.DwmSetWindowAttribute(new HWND(hwnd), DWMWINDOWATTRIBUTE.DWMWA_TRANSITIONS_FORCEDISABLED, &v, (uint)sizeof(BOOL));
    }

    /// <summary>DWMWA_CLOAK: the window stays "shown" (it renders) but DWM does not compose it.</summary>
    public static void Cloak(nint hwnd, bool cloak)
    {
        if (!IsOwnWindow(hwnd)) return;
        BOOL v = cloak;
        PInvoke.DwmSetWindowAttribute(new HWND(hwnd), DWMWINDOWATTRIBUTE.DWMWA_CLOAK, &v, (uint)sizeof(BOOL));
    }

    /// <summary>Blocks until DWM has composed its next frame (a few ms).</summary>
    public static void Flush() => PInvoke.DwmFlush();

    public static void SetCornerPreference(nint hwnd, CornerPreference preference)
    {
        if (!IsOwnWindow(hwnd)) return;
        var v = (DWM_WINDOW_CORNER_PREFERENCE)(int)preference;
        PInvoke.DwmSetWindowAttribute(new HWND(hwnd), DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE, &v, (uint)sizeof(DWM_WINDOW_CORNER_PREFERENCE));
    }

    /// <summary>
    /// DWMWA_BORDER_COLOR (Windows 11): the colour of the 1 px border DWM draws around one of our windows, as
    /// 0x00BBGGRR. Solid windows (toolbar, toast) get their <c>Line2</c> border this way, so it follows DWM's rounded
    /// corners exactly.
    /// </summary>
    public static bool SetBorderColor(nint hwnd, uint colorRef)
    {
        if (!IsOwnWindow(hwnd)) return false;
        uint v = colorRef;
        return PInvoke.DwmSetWindowAttribute(new HWND(hwnd), DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR, &v, sizeof(uint)).Succeeded;
    }

    /// <summary>The DWMWA_BORDER_COLOR of one of our windows (0x00BBGGRR), or null when DWM does not report it.</summary>
    public static uint? GetBorderColor(nint hwnd)
    {
        if (!IsOwnWindow(hwnd)) return null;
        uint v = 0;
        return PInvoke.DwmGetWindowAttribute(new HWND(hwnd), DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR, &v, sizeof(uint)).Succeeded ? v : null;
    }

    public static int GetCloaked(nint hwnd)
    {
        int v = 0;
        PInvoke.DwmGetWindowAttribute(new HWND(hwnd), DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &v, sizeof(int));
        return v;
    }

    /// <summary>The visible frame (DWMWA_EXTENDED_FRAME_BOUNDS), falling back to the window rect.</summary>
    public static PxRect GetFrameBounds(nint hwnd)
    {
        RECT r;
        if (PInvoke.DwmGetWindowAttribute(new HWND(hwnd), DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS, &r, (uint)sizeof(RECT)).Failed)
            PInvoke.GetWindowRect(new HWND(hwnd), out r);
        return PxRect.FromEdges(r.left, r.top, r.right, r.bottom);
    }

    public static PxRect GetWindowRect(nint hwnd)
    {
        PInvoke.GetWindowRect(new HWND(hwnd), out var r);
        return PxRect.FromEdges(r.left, r.top, r.right, r.bottom);
    }

    /// <summary>Client area in screen coordinates (physical px).</summary>
    public static PxRect GetClientScreenRect(nint hwnd)
    {
        PInvoke.GetClientRect(new HWND(hwnd), out var r);
        var p = new System.Drawing.Point(0, 0);
        PInvoke.ClientToScreen(new HWND(hwnd), ref p);
        return new PxRect(p.X, p.Y, r.right - r.left, r.bottom - r.top);
    }

    /// <summary>Places one of our windows so that its window rect is exactly <paramref name="r"/> (physical px), without activating it.</summary>
    public static void SetBounds(nint hwnd, PxRect r, bool topmost)
    {
        if (!IsOwnWindow(hwnd)) return;
        PInvoke.SetWindowPos(new HWND(hwnd), topmost ? new HWND(-1) /* HWND_TOPMOST */ : HWND.Null, r.X, r.Y, r.Width, r.Height,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | (topmost ? 0 : SET_WINDOW_POS_FLAGS.SWP_NOZORDER));
    }

    /// <summary>Puts one of our windows into (or takes it out of) the topmost band, without moving or activating it.</summary>
    public static void SetTopmost(nint hwnd, bool topmost)
    {
        if (!IsOwnWindow(hwnd)) return;
        PInvoke.SetWindowPos(new HWND(hwnd), new HWND(topmost ? -1 : -2) /* HWND_TOPMOST / HWND_NOTOPMOST */, 0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE);
    }

    /// <summary>
    /// Makes one of our windows a tool palette that never takes activation (WS_EX_NOACTIVATE): clicking it leaves
    /// keyboard focus, IME and the caret in the editor.
    /// </summary>
    public static void SetNoActivate(nint hwnd)
    {
        if (!IsOwnWindow(hwnd)) return;
        var h = new HWND(hwnd);
        var ex = (WINDOW_EX_STYLE)(uint)PInvoke.GetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        if (ex.HasFlag(WINDOW_EX_STYLE.WS_EX_NOACTIVATE)) return;
        _ = PInvoke.SetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)(uint)(ex | WINDOW_EX_STYLE.WS_EX_NOACTIVATE));
    }

    /// <summary>
    /// Keeps one of our helper windows (overlay, editor toolbar, toast) out of Alt+Tab and Task View
    /// (WS_EX_TOOLWINDOW, without WS_EX_APPWINDOW). They stay "shown" while parked (cloaked, off-screen), and
    /// Avalonia's ShowInTaskbar=false only removes the taskbar button: Alt+Tab still listed them. Avalonia rebuilds
    /// the extended style from scratch on every Show, so a window also needs <see cref="PinToolWindowStyle"/> in a
    /// WndProc hook; this sets the style now.
    /// </summary>
    public static void SetToolWindow(nint hwnd)
    {
        if (!IsOwnWindow(hwnd)) return;
        var h = new HWND(hwnd);
        var ex = (WINDOW_EX_STYLE)(uint)PInvoke.GetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        var want = (ex | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) & ~WINDOW_EX_STYLE.WS_EX_APPWINDOW;
        if (want == ex) return;
        _ = PInvoke.SetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)(uint)want);
    }

    /// <summary>
    /// For a WndProc hook: on WM_STYLECHANGING for GWL_EXSTYLE, rewrites the incoming style so it keeps
    /// WS_EX_TOOLWINDOW and never gains WS_EX_APPWINDOW, whoever changes it (Avalonia's Show rebuilds it). Never
    /// handles the message; the change goes ahead with the corrected style.
    /// </summary>
    public static void PinToolWindowStyle(uint msg, nint wParam, nint lParam)
    {
        const uint WM_STYLECHANGING = 0x007C;
        if (msg != WM_STYLECHANGING || (int)wParam != (int)WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE || lParam == 0) return;
        var s = (STYLESTRUCT*)lParam;
        s->styleNew = (s->styleNew | (uint)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) & ~(uint)WINDOW_EX_STYLE.WS_EX_APPWINDOW;
    }

    /// <summary>True if the window is kept out of Alt+Tab: WS_EX_TOOLWINDOW and no WS_EX_APPWINDOW (read-only; harness checks of our own windows).</summary>
    public static bool IsToolWindow(nint hwnd)
    {
        if (hwnd == 0) return false;
        var ex = (WINDOW_EX_STYLE)(uint)PInvoke.GetWindowLong(new HWND(hwnd), WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        return ex.HasFlag(WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) && !ex.HasFlag(WINDOW_EX_STYLE.WS_EX_APPWINDOW);
    }

    /// <summary>WS_CAPTION, WS_THICKFRAME, WS_MINIMIZEBOX, WS_MAXIMIZEBOX (harness checks of the main window's frame).</summary>
    public const uint StyleCaption = 0x00C00000, StyleThickFrame = 0x00040000, StyleMinimizeBox = 0x00020000, StyleMaximizeBox = 0x00010000;

    /// <summary>The window's GWL_STYLE (read-only; harness checks of our own windows).</summary>
    public static uint GetStyle(nint hwnd) => hwnd == 0 ? 0 : (uint)PInvoke.GetWindowLong(new HWND(hwnd), WINDOW_LONG_PTR_INDEX.GWL_STYLE);

    /// <summary>True if the window has WS_EX_NOACTIVATE (read-only; harness checks of our own windows).</summary>
    public static bool HasNoActivate(nint hwnd)
    {
        if (hwnd == 0) return false;
        var ex = (WINDOW_EX_STYLE)(uint)PInvoke.GetWindowLong(new HWND(hwnd), WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        return ex.HasFlag(WINDOW_EX_STYLE.WS_EX_NOACTIVATE);
    }

    /// <summary>
    /// Makes <paramref name="owner"/> the Win32 owner of <paramref name="hwnd"/> (both ours): the owned window stays
    /// above its owner and out of the taskbar, and, unlike an Avalonia-owned window, is not hidden with its owner.
    /// </summary>
    public static void SetOwner(nint hwnd, nint owner)
    {
        if (!IsOwnWindow(hwnd) || !IsOwnWindow(owner)) return;
        // SetWindowLongPtrW exists only in 64-bit user32 (CsWin32 cannot generate it for AnyCPU; FRICTION P2-18).
        if (Environment.Is64BitProcess) _ = NativeOwner.SetWindowLongPtrW(hwnd, (int)WINDOW_LONG_PTR_INDEX.GWLP_HWNDPARENT, owner);
        else _ = PInvoke.SetWindowLong(new HWND(hwnd), WINDOW_LONG_PTR_INDEX.GWLP_HWNDPARENT, (int)owner);
    }

    /// <summary>Brings one of our windows to the foreground (interactive captures only; never in automated runs).</summary>
    public static void ForceForeground(nint hwnd)
    {
        if (!IsOwnWindow(hwnd)) return;
        PInvoke.SetForegroundWindow(new HWND(hwnd));
    }

    public static nint Foreground() => (nint)PInvoke.GetForegroundWindow().Value;

    /// <summary>
    /// Asks Windows to make one of our windows the foreground window (a person asked for it: the tray, a second launch,
    /// a toast). Windows may refuse (the foreground lock); then the taskbar button flashes until the window comes to the
    /// foreground, instead of forcing it (no AttachThreadInput, no synthetic input). Never in automated runs. Returns
    /// whether the window is the foreground window now.
    /// </summary>
    public static bool BringToFrontOrFlash(nint hwnd)
    {
        if (!IsOwnWindow(hwnd)) return false;
        var h = new HWND(hwnd);
        if (PInvoke.SetForegroundWindow(h) && PInvoke.GetForegroundWindow() == h) return true;
        var info = new FLASHWINFO
        {
            cbSize = (uint)sizeof(FLASHWINFO),
            hwnd = h,
            dwFlags = FLASHWINFO_FLAGS.FLASHW_ALL | FLASHWINFO_FLAGS.FLASHW_TIMERNOFG,
            uCount = 0,
            dwTimeout = 0,
        };
        PInvoke.FlashWindowEx(in info);
        return false;
    }

    /// <summary>Minimises one of our windows without activating any window (SW_SHOWMINNOACTIVE; harness checks of the
    /// restore path, on a cloaked window).</summary>
    public static void MinimizeWithoutActivating(nint hwnd)
    {
        if (!IsOwnWindow(hwnd)) return;
        PInvoke.ShowWindow(new HWND(hwnd), SHOW_WINDOW_CMD.SW_SHOWMINNOACTIVE);
    }

    /// <summary>Restores one of our minimised windows to its most recent size and position without activating any
    /// window (SW_SHOWNOACTIVATE; harness checks of the restore path, on a cloaked window).</summary>
    public static void RestoreWithoutActivating(nint hwnd)
    {
        if (!IsOwnWindow(hwnd)) return;
        PInvoke.ShowWindow(new HWND(hwnd), SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
    }

    /// <summary>True when the window is minimised (read-only).</summary>
    public static bool IsMinimized(nint hwnd) => hwnd != 0 && PInvoke.IsIconic(new HWND(hwnd));

    /// <summary>Top-level window under a screen point (diagnostics).</summary>
    public static nint TopLevelAt(PxPoint p)
    {
        var h = PInvoke.WindowFromPoint(new System.Drawing.Point(p.X, p.Y));
        return (nint)PInvoke.GetAncestor(h, GET_ANCESTOR_FLAGS.GA_ROOT).Value;
    }
}

internal static partial class NativeOwner
{
    [System.Runtime.InteropServices.LibraryImport("user32.dll", SetLastError = true)]
    internal static partial nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);
}
