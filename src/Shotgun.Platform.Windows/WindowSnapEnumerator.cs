using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Shotgun.Platform.Windows;

/// <summary>
/// Top-level windows for hover-snap (V1.md 1.3), in z-order (topmost first), in physical pixels:
/// EnumWindows + DWMWA_EXTENDED_FRAME_BOUNDS, skipping invisible, minimized, DWM-cloaked, zero-size,
/// click-through (WS_EX_TRANSPARENT) and our own windows; maximized windows are clamped to their work area.
/// Window titles are never read unless title logging is on (<c>--debug-log-titles</c>).
/// </summary>
public static unsafe class WindowSnapEnumerator
{
    /// <param name="includeOwnProcess">Test-only (<c>--selftest-dpi</c> case 7): include our own windows (e.g. Settings).</param>
    public static IReadOnlyList<SnapCandidate> Enumerate(IReadOnlyList<MonitorInfo> monitors, bool includeOwnProcess = false)
    {
        var result = new List<SnapCandidate>(64);
        uint ownPid = (uint)Environment.ProcessId;
        PInvoke.EnumWindows((hwnd, lParam) =>
        {
            if (!PInvoke.IsWindowVisible(hwnd) || PInvoke.IsIconic(hwnd)) return true;
            uint pid;
            _ = PInvoke.GetWindowThreadProcessId(hwnd, &pid);
            if (pid == ownPid && !includeOwnProcess) return true; // overlays, editor, settings, toasts

            var exStyle = (WINDOW_EX_STYLE)(uint)PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            if ((exStyle & WINDOW_EX_STYLE.WS_EX_TRANSPARENT) != 0) return true; // click-through overlays
            if ((exStyle & WINDOW_EX_STYLE.WS_EX_LAYERED) != 0)
            {
                // Some apps keep an invisible layered window (alpha 0) over a whole monitor: it is "visible", not
                // click-through, and would swallow every snap. Per-pixel-alpha windows (UpdateLayeredWindow) have no
                // attributes to read and are kept.
                COLORREF key;
                byte alpha;
                LAYERED_WINDOW_ATTRIBUTES_FLAGS flags;
                bool got = PInvoke.GetLayeredWindowAttributes(hwnd, &key, &alpha, &flags);
                if (IsFullyTransparent(got, (uint)flags, alpha)) return true;
            }

            int cloaked = 0;
            if (PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int)).Succeeded && cloaked != 0) return true;

            RECT r;
            if (PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS, &r, (uint)sizeof(RECT)).Failed
                && !PInvoke.GetWindowRect(hwnd, out r)) return true;

            bool maximized = PInvoke.IsZoomed(hwnd);
            var rect = SnapGeometry.NormalizeFrame(PxRect.FromEdges(r.left, r.top, r.right, r.bottom), maximized, monitors);
            if (rect.IsEmpty) return true;

            var cls = GetClass(hwnd);
            var kind = cls is "Progman" or "WorkerW" ? SnapKind.Desktop : SnapKind.Window;
            result.Add(new SnapCandidate((nint)hwnd.Value, rect, kind, maximized));
            if (Log.AllowWindowTitles) Log.Debug($"snap candidate {cls} {Log.WindowTitle(GetText(hwnd))} {rect}");
            return true;
        }, 0);
        return result;
    }

    /// <summary>A layered window whose constant alpha is 0: nothing of it is ever drawn, so it is no snap target.</summary>
    internal static bool IsFullyTransparent(bool gotAttributes, uint flags, byte alpha) =>
        gotAttributes && (flags & (uint)LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA) != 0 && alpha == 0;

    private static string GetText(HWND hwnd)
    {
        char* buf = stackalloc char[256];
        int n = PInvoke.GetWindowText(hwnd, buf, 256);
        return n > 0 ? new string(buf, 0, n) : "";
    }

    private static string GetClass(HWND hwnd)
    {
        char* buf = stackalloc char[256];
        int n = PInvoke.GetClassName(hwnd, buf, 256);
        return n > 0 ? new string(buf, 0, n) : "";
    }
}
