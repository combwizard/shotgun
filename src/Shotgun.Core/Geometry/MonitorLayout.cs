namespace Shotgun.Core.Geometry;

/// <summary>Pure queries over a monitor layout (physical pixels).</summary>
public static class MonitorLayout
{
    /// <summary>Bounding rectangle of all monitors (the virtual screen).</summary>
    public static PxRect VirtualBounds(IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        var r = PxRect.Empty;
        foreach (var m in monitors) r = r.Union(m.Bounds);
        return r;
    }

    public static MonitorInfo? FromPoint(IReadOnlyList<MonitorInfo> monitors, PxPoint p)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        foreach (var m in monitors)
        {
            if (m.Bounds.Contains(p)) return m;
        }
        return null;
    }

    /// <summary>The monitor containing <paramref name="p"/>, else the one closest to it.</summary>
    public static MonitorInfo Nearest(IReadOnlyList<MonitorInfo> monitors, PxPoint p)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (monitors.Count == 0) throw new ArgumentException("no monitors", nameof(monitors));
        var best = monitors[0];
        long bestD = long.MaxValue;
        foreach (var m in monitors)
        {
            long d = m.Bounds.DistanceSquared(p);
            if (d < bestD)
            {
                bestD = d;
                best = m;
            }
        }
        return best;
    }

    /// <summary>The monitor with the largest overlap with <paramref name="r"/>, or null if it overlaps none.</summary>
    public static MonitorInfo? Dominant(IReadOnlyList<MonitorInfo> monitors, PxRect r)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        MonitorInfo? best = null;
        long bestArea = 0;
        foreach (var m in monitors)
        {
            long a = m.Bounds.Intersect(r).Area;
            if (a > bestArea)
            {
                bestArea = a;
                best = m;
            }
        }
        return best;
    }

    public static MonitorInfo Primary(IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (monitors.Count == 0) throw new ArgumentException("no monitors", nameof(monitors));
        foreach (var m in monitors)
        {
            if (m.IsPrimary) return m;
        }
        return monitors[0];
    }

    /// <summary>
    /// The parts of <paramref name="bounds"/> covered by no monitor (the gaps of a non-rectangular layout), as
    /// disjoint rectangles. Captured frames are black there.
    /// </summary>
    public static IReadOnlyList<PxRect> UncoveredRects(PxRect bounds, IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        var result = new List<PxRect>();
        if (bounds.IsEmpty) return result;

        var rects = monitors.Select(m => m.Bounds.Intersect(bounds)).Where(r => !r.IsEmpty).ToList();
        var ys = new SortedSet<int> { bounds.Y, bounds.Bottom };
        foreach (var r in rects)
        {
            ys.Add(r.Y);
            ys.Add(r.Bottom);
        }

        var edges = ys.ToArray();
        for (int i = 0; i + 1 < edges.Length; i++)
        {
            int y0 = edges[i], y1 = edges[i + 1];
            // Monitors spanning this horizontal band, as x intervals sorted by start.
            var spans = rects.Where(r => r.Y <= y0 && r.Bottom >= y1).Select(r => (r.X, r.Right)).OrderBy(s => s.X).ToList();
            int x = bounds.X;
            foreach (var (s, e) in spans)
            {
                if (s > x) result.Add(PxRect.FromEdges(x, y0, s, y1));
                x = Math.Max(x, e);
            }
            if (x < bounds.Right) result.Add(PxRect.FromEdges(x, y0, bounds.Right, y1));
        }
        return result;
    }
}
