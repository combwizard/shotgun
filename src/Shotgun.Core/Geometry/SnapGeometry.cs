namespace Shotgun.Core.Geometry;

public enum SnapKind
{
    /// <summary>A top-level application window.</summary>
    Window,

    /// <summary>The desktop (Progman / WorkerW): snaps to the monitor under the cursor, not to the whole desktop.</summary>
    Desktop,
}

/// <summary>A window the overlay can snap to, in z-order position, with its visible frame in physical pixels.</summary>
/// <param name="Handle">Native window handle (opaque to Core; used for diagnostics and tests).</param>
/// <param name="Rect">Visible frame (DWM extended frame bounds), already clamped for maximized windows.</param>
public sealed record SnapCandidate(nint Handle, PxRect Rect, SnapKind Kind, bool Maximized);

/// <summary>Pure snap rules: what the overlay highlights for a cursor position (V1.md 1.3).</summary>
public static class SnapGeometry
{
    /// <summary>
    /// Normalizes a window's frame for snapping: a maximized window's frame hangs off its monitor, so it is
    /// clamped to that monitor's work area. Returns <see cref="PxRect.Empty"/> for frames that are empty or on no
    /// monitor (callers skip those).
    /// </summary>
    public static PxRect NormalizeFrame(PxRect frame, bool maximized, IReadOnlyList<MonitorInfo> monitors)
    {
        if (frame.IsEmpty) return PxRect.Empty;
        var mon = MonitorLayout.Dominant(monitors, frame);
        if (mon == null) return PxRect.Empty; // entirely off-screen
        return maximized ? frame.Intersect(mon.WorkArea) : frame;
    }

    /// <summary>
    /// The snap rectangle for a cursor position: the topmost candidate containing the point; the desktop and
    /// "nothing" both resolve to the bounds of the monitor under the cursor. Null if the point is on no monitor.
    /// </summary>
    public static (PxRect Rect, SnapCandidate? Window)? Resolve(IReadOnlyList<SnapCandidate> candidatesInZOrder, PxPoint p, IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(candidatesInZOrder);
        foreach (var c in candidatesInZOrder)
        {
            if (!c.Rect.Contains(p)) continue;
            if (c.Kind == SnapKind.Window) return (c.Rect, c);
            break; // desktop: fall through to the monitor rect
        }
        var mon = MonitorLayout.FromPoint(monitors, p);
        return mon == null ? null : (mon.Bounds, null);
    }
}
