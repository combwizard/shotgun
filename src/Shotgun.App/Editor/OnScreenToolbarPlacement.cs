using Shotgun.Core.Geometry;

namespace Shotgun.App.Editor;

/// <summary>Where on its monitor the on-screen toolbar sits.</summary>
internal enum ToolbarSpot
{
    /// <summary>Centred at the top of the monitor's work area (the default, like ShareX).</summary>
    Top,

    /// <summary>Centred at the bottom of the work area: where it goes when the cursor or the region needs the top.</summary>
    Bottom,
}

/// <summary>The toolbar's monitor and spot, and its frame rectangle there (physical pixels).</summary>
internal readonly record struct ToolbarPlacement(string Monitor, ToolbarSpot Spot, PxRect Rect);

/// <summary>
/// Where the on-screen toolbar goes (V1.md 1.4.1). Pure and unit-tested; the on-screen editor calls it on every
/// pointer move and whenever the region or the toolbar's size changes.
///
/// Rules, in order:
/// 1. Monitor: the one under the cursor; while a button is held (a drag: a region or an annotation) it stays where it
///    is, so dragging across monitors does not make it jump.
/// 2. Spot: kept on the same monitor; a new monitor starts at the top.
/// 3. The region (or the region being dragged) covers the spot and the other spot is free: it moves there.
/// 4. While dragging, the cursor comes within <see cref="AvoidDip"/> of the toolbar and the other spot's zone is free of
///    the cursor: it moves there.
/// Hysteresis: it only ever moves because the cursor or region reached the spot it is on, never back on its own when
/// they leave; and it never moves to a spot that the same rule would move it away from, so it cannot flicker.
/// </summary>
internal static class OnScreenToolbarPlacement
{
    /// <summary>Distance from the work area's top or bottom edge (DIP).</summary>
    public const double MarginDip = 12;

    /// <summary>How close the dragging cursor may come before the toolbar gets out of the way (DIP, around its frame).</summary>
    public const double AvoidDip = 32;

    /// <summary>The toolbar's frame on a monitor at a spot. <paramref name="size"/> is its frame size on that monitor (px).</summary>
    public static PxRect RectFor(MonitorInfo monitor, ToolbarSpot spot, PxSize size)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        var area = monitor.WorkArea.IsEmpty ? monitor.Bounds : monitor.WorkArea;
        int margin = (int)Math.Round(MarginDip * monitor.Scale);
        int x = area.X + (area.Width - size.Width) / 2;
        x = Math.Clamp(x, area.X, Math.Max(area.X, area.Right - size.Width));
        int y = spot == ToolbarSpot.Top ? area.Y + margin : area.Bottom - margin - size.Height;
        y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - size.Height));
        return new PxRect(x, y, size.Width, size.Height);
    }

    /// <param name="current">Where it is now (null: not placed yet in this session).</param>
    /// <param name="cursor">Physical cursor position.</param>
    /// <param name="dragging">A mouse button is held (a region or an annotation is being dragged).</param>
    /// <param name="sizeOn">The toolbar's frame size (px) on a monitor (it depends on that monitor's DPI and layout).</param>
    /// <param name="region">The region shown or being dragged (virtual-screen px), if any.</param>
    public static ToolbarPlacement Decide(IReadOnlyList<MonitorInfo> monitors, ToolbarPlacement? current, PxPoint cursor, bool dragging,
        Func<MonitorInfo, PxSize> sizeOn, PxRect? region)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        ArgumentNullException.ThrowIfNull(sizeOn);
        if (monitors.Count == 0) throw new ArgumentException("no monitors", nameof(monitors));

        MonitorInfo? mon = null;
        if (dragging && current is { } c) mon = monitors.FirstOrDefault(m => m.DeviceName == c.Monitor);
        mon ??= MonitorLayout.FromPoint(monitors, cursor) ?? MonitorLayout.Nearest(monitors, cursor);
        var spot = current is { } cur && cur.Monitor == mon.DeviceName ? cur.Spot : ToolbarSpot.Top;
        var size = sizeOn(mon);
        var other = spot == ToolbarSpot.Top ? ToolbarSpot.Bottom : ToolbarSpot.Top;

        if (region is { IsEmpty: false } r && r.Intersects(mon.Bounds))
        {
            if (RectFor(mon, spot, size).Intersects(r) && !RectFor(mon, other, size).Intersects(r)) (spot, other) = (other, spot);
        }
        if (dragging)
        {
            int avoid = (int)Math.Round(AvoidDip * mon.Scale);
            bool near = RectFor(mon, spot, size).Inflate(avoid).Contains(cursor);
            bool otherNear = RectFor(mon, other, size).Inflate(avoid).Contains(cursor);
            bool otherCovered = region is { IsEmpty: false } rr && RectFor(mon, other, size).Intersects(rr) && !RectFor(mon, spot, size).Intersects(rr);
            if (near && !otherNear && !otherCovered) spot = other;
        }
        return new ToolbarPlacement(mon.DeviceName, spot, RectFor(mon, spot, size));
    }
}
