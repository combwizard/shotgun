using Shotgun.Core.Geometry;

namespace Shotgun.Core.Tests;

public sealed class PxRectTests
{
    [Fact]
    public void Edges_are_exclusive()
    {
        var r = new PxRect(10, 20, 30, 40);
        Assert.Equal(40, r.Right);
        Assert.Equal(60, r.Bottom);
        Assert.True(r.Contains(new PxPoint(39, 59)));
        Assert.False(r.Contains(new PxPoint(40, 59)));
        Assert.False(r.Contains(new PxPoint(39, 60)));
    }

    [Fact]
    public void FromCorners_includes_both_end_pixels_in_any_direction()
    {
        var expected = new PxRect(2000, -200, 800, 500);
        Assert.Equal(expected, PxRect.FromCorners(new PxPoint(2000, -200), new PxPoint(2799, 299)));
        Assert.Equal(expected, PxRect.FromCorners(new PxPoint(2799, 299), new PxPoint(2000, -200)));
        Assert.Equal(new PxRect(5, 5, 1, 1), PxRect.FromCorners(new PxPoint(5, 5), new PxPoint(5, 5)));
    }

    [Fact]
    public void Intersect_and_union()
    {
        var a = new PxRect(0, 0, 100, 100);
        var b = new PxRect(50, -20, 100, 60);
        Assert.Equal(new PxRect(50, 0, 50, 40), a.Intersect(b));
        Assert.Equal(new PxRect(0, -20, 150, 120), a.Union(b));
        Assert.Equal(PxRect.Empty, a.Intersect(new PxRect(100, 0, 10, 10))); // touching edges do not overlap
        Assert.Equal(a, a.Union(PxRect.Empty));
        Assert.Equal(a, PxRect.Empty.Union(a));
    }

    [Fact]
    public void Contains_rect_and_empty_rects()
    {
        var a = new PxRect(-183, -1080, 1920, 1080);
        Assert.True(a.Contains(new PxRect(-183, -1080, 1920, 1080)));
        Assert.False(a.Contains(new PxRect(-183, -1080, 1921, 1080)));
        Assert.True(new PxRect(0, 0, 0, 5).IsEmpty);
        Assert.False(new PxRect(0, 0, 0, 5).Contains(PxPoint.Origin));
        Assert.Equal(0, new PxRect(0, 0, -3, 5).Area);
    }

    [Fact]
    public void Clamp_and_distance()
    {
        var r = new PxRect(0, 0, 10, 10);
        Assert.Equal(new PxPoint(9, 0), r.Clamp(new PxPoint(50, -5)));
        Assert.Equal(0, r.DistanceSquared(new PxPoint(3, 3)));
        Assert.Equal(25, r.DistanceSquared(new PxPoint(12, 13))); // nearest pixel (9, 9): 3² + 4²
    }

    [Fact]
    public void SplitIntoRows_covers_the_rect_exactly()
    {
        var r = new PxRect(0, 0, 3440, 1440);
        Assert.Equal([new PxRect(0, 0, 3440, 720), new PxRect(0, 720, 3440, 720)], r.SplitIntoRows(2));
        var odd = new PxRect(-183, -1080, 1920, 1081).SplitIntoRows(3);
        Assert.Equal(3, odd.Count);
        Assert.Equal(1081L * 1920, odd.Sum(b => b.Area));
        Assert.Equal(-1080, odd[0].Y);
        Assert.Equal(1, odd[^1].Bottom);
        for (int i = 1; i < odd.Count; i++) Assert.Equal(odd[i - 1].Bottom, odd[i].Y);
        Assert.Single(new PxRect(0, 0, 10, 1).SplitIntoRows(4)); // never an empty band
    }

    [Fact]
    public void Inflate_and_offset()
    {
        Assert.Equal(new PxRect(-2, -2, 14, 14), new PxRect(0, 0, 10, 10).Inflate(2));
        Assert.Equal(new PxRect(5, -5, 10, 10), new PxRect(0, 0, 10, 10).Offset(5, -5));
    }
}

public sealed class MonitorLayoutTests
{
    /// <summary>The development machine's layout (bakeoff/SPIKE.md): DISPLAY1 at 150 % above the primary.</summary>
    internal static readonly IReadOnlyList<MonitorInfo> Reference =
    [
        new(@"\\.\DISPLAY4", new PxRect(0, 0, 3440, 1440), new PxRect(0, 0, 3440, 1392), 96, true),
        new(@"\\.\DISPLAY2", new PxRect(-183, -1080, 1920, 1080), new PxRect(-183, -1080, 1920, 1032), 96, false),
        new(@"\\.\DISPLAY1", new PxRect(1737, -1080, 2560, 1080), new PxRect(1737, -1080, 2560, 1032), 144, false),
        new(@"\\.\DISPLAY3", new PxRect(3440, 0, 1920, 1080), new PxRect(3440, 0, 1920, 1032), 96, false),
    ];

    [Fact]
    public void Virtual_bounds_cover_all_monitors()
    {
        Assert.Equal(new PxRect(-183, -1080, 5543, 2520), MonitorLayout.VirtualBounds(Reference));
    }

    [Fact]
    public void Point_lookup_across_the_dpi_boundary()
    {
        Assert.Equal("DISPLAY1", MonitorLayout.FromPoint(Reference, new PxPoint(2000, -1))!.ShortName);
        Assert.Equal("DISPLAY4", MonitorLayout.FromPoint(Reference, new PxPoint(2000, 0))!.ShortName);
        Assert.Null(MonitorLayout.FromPoint(Reference, new PxPoint(5000, -500))); // gap right of DISPLAY1
        Assert.Equal("DISPLAY3", MonitorLayout.Nearest(Reference, new PxPoint(5000, -10)).ShortName);
        Assert.Equal(1.5, MonitorLayout.FromPoint(Reference, new PxPoint(2000, -1))!.Scale);
    }

    [Fact]
    public void Dominant_monitor_of_a_straddling_rect()
    {
        // case 3 of the mixed-DPI test: 200 rows on DISPLAY1, 300 on the primary
        Assert.Equal("DISPLAY4", MonitorLayout.Dominant(Reference, new PxRect(2000, -200, 800, 500))!.ShortName);
        Assert.Null(MonitorLayout.Dominant(Reference, new PxRect(9000, 9000, 10, 10)));
    }

    [Fact]
    public void Uncovered_rects_fill_exactly_the_gaps()
    {
        var bounds = MonitorLayout.VirtualBounds(Reference);
        var gaps = MonitorLayout.UncoveredRects(bounds, Reference);
        long monitorArea = Reference.Sum(m => m.Bounds.Area);
        Assert.Equal(bounds.Area, monitorArea + gaps.Sum(g => g.Area));
        foreach (var g in gaps)
        {
            Assert.False(g.IsEmpty);
            Assert.True(bounds.Contains(g));
            Assert.DoesNotContain(Reference, m => m.Bounds.Intersects(g));
            Assert.DoesNotContain(gaps, o => o != g && o.Intersects(g));
        }
        Assert.Contains(gaps, g => g.Contains(new PxPoint(5000, -500)));
        Assert.Contains(gaps, g => g.Contains(new PxPoint(-100, 500)));
    }

    [Fact]
    public void Rectangular_layout_has_no_gaps()
    {
        IReadOnlyList<MonitorInfo> two =
        [
            new("A", new PxRect(0, 0, 1920, 1080), new PxRect(0, 0, 1920, 1040), 96, true),
            new("B", new PxRect(1920, 0, 1920, 1080), new PxRect(1920, 0, 1920, 1040), 96, false),
        ];
        Assert.Empty(MonitorLayout.UncoveredRects(MonitorLayout.VirtualBounds(two), two));
    }

    [Fact]
    public void Primary_and_short_name()
    {
        Assert.Equal("DISPLAY4", MonitorLayout.Primary(Reference).ShortName);
    }
}

public sealed class SnapGeometryTests
{
    private static readonly IReadOnlyList<MonitorInfo> Mons = MonitorLayoutTests.Reference;

    [Fact]
    public void Topmost_window_containing_the_point_wins()
    {
        var front = new SnapCandidate(1, new PxRect(100, 100, 200, 200), SnapKind.Window, false);
        var back = new SnapCandidate(2, new PxRect(0, 0, 1000, 800), SnapKind.Window, false);
        var hit = SnapGeometry.Resolve([front, back], new PxPoint(150, 150), Mons);
        Assert.Equal(front.Rect, hit!.Value.Rect);
        Assert.Same(front, hit.Value.Window);
        Assert.Same(back, SnapGeometry.Resolve([front, back], new PxPoint(50, 50), Mons)!.Value.Window);
    }

    [Fact]
    public void Desktop_and_empty_space_snap_to_the_monitor_under_the_cursor()
    {
        var desktop = new SnapCandidate(3, new PxRect(-183, -1080, 5543, 2520), SnapKind.Desktop, false);
        var onDesktop = SnapGeometry.Resolve([desktop], new PxPoint(2000, -500), Mons)!.Value;
        Assert.Equal(new PxRect(1737, -1080, 2560, 1080), onDesktop.Rect);
        Assert.Null(onDesktop.Window);
        Assert.Equal(new PxRect(0, 0, 3440, 1440), SnapGeometry.Resolve([], new PxPoint(10, 10), Mons)!.Value.Rect);
        Assert.Null(SnapGeometry.Resolve([], new PxPoint(5000, -500), Mons)); // gap: nothing to snap to
    }

    [Fact]
    public void Maximized_frames_are_clamped_to_the_work_area()
    {
        var frame = new PxRect(-8, -8, 3456, 1408); // a maximized window's frame hangs off the monitor
        Assert.Equal(new PxRect(0, 0, 3440, 1392), SnapGeometry.NormalizeFrame(frame, maximized: true, Mons));
        Assert.Equal(frame, SnapGeometry.NormalizeFrame(frame, maximized: false, Mons));
        Assert.Equal(PxRect.Empty, SnapGeometry.NormalizeFrame(new PxRect(-32000, -32000, 160, 28), false, Mons));
        Assert.Equal(PxRect.Empty, SnapGeometry.NormalizeFrame(new PxRect(10, 10, 0, 100), false, Mons));
    }
}
