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

    public static int GetSystemBackdrop(nint hwnd)
    {
        int v = -1;
        PInvoke.DwmGetWindowAttribute(new HWND(hwnd), DWMWINDOWATTRIBUTE.DWMWA_SYSTEMBACKDROP_TYPE, &v, sizeof(int));
        return v;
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

/// <summary>Brings one of our windows to the foreground (interactive captures only; never in automated runs).</summary>
    public static void ForceForeground(nint hwnd)
    {
        if (!IsOwnWindow(hwnd)) return;
        PInvoke.SetForegroundWindow(new HWND(hwnd));
    }

    public static nint Foreground() => (nint)PInvoke.GetForegroundWindow().Value;

    /// <summary>Top-level window under a screen point (diagnostics).</summary>
    public static nint TopLevelAt(PxPoint p)
    {
        var h = PInvoke.WindowFromPoint(new System.Drawing.Point(p.X, p.Y));
        return (nint)PInvoke.GetAncestor(h, GET_ANCESTOR_FLAGS.GA_ROOT).Value;
    }
}
