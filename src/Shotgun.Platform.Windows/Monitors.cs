using Shotgun.Core.Geometry;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;

namespace Shotgun.Platform.Windows;

/// <summary>Monitor enumeration in physical pixels (the process is PerMonitorV2-aware via its manifest).</summary>
public static unsafe class Monitors
{
    /// <summary>All monitors, primary first, then left to right, top to bottom (stable order).</summary>
    public static IReadOnlyList<MonitorInfo> Enumerate()
    {
        var list = new List<MonitorInfo>();
        PInvoke.EnumDisplayMonitors(HDC.Null, (RECT?)null, (hmon, _, _, _) =>
        {
            var mi = new MONITORINFOEXW();
            mi.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
            if (PInvoke.GetMonitorInfo(hmon, (MONITORINFO*)&mi))
            {
                uint dpi = 96;
                // GetDpiForMonitor is Windows 8.1+; the analyzer wants the marketing version (FRICTION: spike R5).
                if (OperatingSystem.IsWindowsVersionAtLeast(10) && PInvoke.GetDpiForMonitor(hmon, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dx, out _).Succeeded) dpi = dx;
                var r = mi.monitorInfo.rcMonitor;
                var w = mi.monitorInfo.rcWork;
                list.Add(new MonitorInfo(
                    mi.szDevice.ToString(),
                    PxRect.FromEdges(r.left, r.top, r.right, r.bottom),
                    PxRect.FromEdges(w.left, w.top, w.right, w.bottom),
                    (int)dpi,
                    (mi.monitorInfo.dwFlags & 1) != 0)); // MONITORINFOF_PRIMARY
            }
            return true;
        }, 0);
        return list.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.Bounds.X).ThenBy(m => m.Bounds.Y).ToList();
    }
}
