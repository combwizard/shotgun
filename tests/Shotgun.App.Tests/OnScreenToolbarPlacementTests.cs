using Shotgun.App.Editor;
using Shotgun.Core.Geometry;

namespace Shotgun.App.Tests;

/// <summary>
/// The on-screen toolbar's placement (V1.md 1.4.1): it follows the cursor's monitor at that monitor's DPI, stays in
/// the work area, gets out of the way of a dragging cursor or the region, and never flickers back and forth.
/// A synthetic four-monitor layout with mixed DPI (not the real desktop): a 2560 x 1440 primary with a taskbar, a
/// 1920 x 1080 at 150 % above it, a 1920 x 1080 to its right (rotated monitors are plain rectangles here too) and a
/// small 1366 x 768 laptop panel to its left.
/// </summary>
public sealed class OnScreenToolbarPlacementTests
{
    private static readonly MonitorInfo Primary = new(@"\\.\DISPLAY1", new PxRect(0, 0, 2560, 1440), new PxRect(0, 0, 2560, 1392), 96, true);
    private static readonly MonitorInfo Above = new(@"\\.\DISPLAY2", new PxRect(320, -1080, 1920, 1080), new PxRect(320, -1080, 1920, 1080), 144, false);
    private static readonly MonitorInfo Right = new(@"\\.\DISPLAY3", new PxRect(2560, 0, 1920, 1080), new PxRect(2560, 0, 1920, 1040), 96, false);
    private static readonly MonitorInfo Laptop = new(@"\\.\DISPLAY4", new PxRect(-1366, 600, 1366, 768), new PxRect(-1366, 600, 1366, 728), 120, false);
    private static readonly MonitorInfo[] Layout = [Primary, Above, Right, Laptop];

    /// <summary>A 1100 x 52 DIP toolbar (its frame) on each monitor.</summary>
    private static PxSize SizeOn(MonitorInfo m) => new((int)Math.Round(1100 * m.Scale), (int)Math.Round(52 * m.Scale));

    private static ToolbarPlacement Decide(ToolbarPlacement? current, PxPoint cursor, bool dragging = false, PxRect? region = null) =>
        OnScreenToolbarPlacement.Decide(Layout, current, cursor, dragging, SizeOn, region);

    [Fact]
    public void It_starts_at_the_top_centre_of_the_cursors_monitor_work_area()
    {
        var p = Decide(null, new PxPoint(1000, 700));
        Assert.Equal(Primary.DeviceName, p.Monitor);
        Assert.Equal(ToolbarSpot.Top, p.Spot);
        Assert.Equal(new PxRect((2560 - 1100) / 2, 12, 1100, 52), p.Rect);
    }

    [Fact]
    public void It_follows_the_cursor_to_every_monitor_at_that_monitors_DPI_and_inside_its_work_area()
    {
        ToolbarPlacement? current = null;
        foreach (var m in Layout)
        {
            current = Decide(current, m.Bounds.Center);
            Assert.Equal(m.DeviceName, current.Value.Monitor);
            Assert.Equal(ToolbarSpot.Top, current.Value.Spot);
            var r = current.Value.Rect;
            Assert.Equal(SizeOn(m), r.Size);
            Assert.True(r.X >= m.WorkArea.X && r.Y >= m.WorkArea.Y && r.Bottom <= m.WorkArea.Bottom, $"{r} outside {m.WorkArea}");
            if (r.Width <= m.WorkArea.Width) Assert.True(m.WorkArea.Contains(r), $"{r} outside {m.WorkArea}");
            Assert.Equal((int)Math.Round(12 * m.Scale), current.Value.Rect.Y - m.WorkArea.Y); // the margin is DIPs at that DPI
        }
        // 150 %: 1100 x 52 DIP is 1650 x 78 px.
        var above = Decide(current, Above.Bounds.Center);
        Assert.Equal(new PxSize(1650, 78), above.Rect.Size);
    }

    [Fact]
    public void Wider_than_the_work_area_it_is_clamped_to_the_left_edge_not_off_screen()
    {
        // The laptop at 125 %: 1100 DIP = 1375 px on a 1366 px work area (the editor picks the two-row layout there).
        var p = Decide(null, Laptop.Bounds.Center);
        Assert.Equal(Laptop.WorkArea.X, p.Rect.X);
    }

    [Fact]
    public void A_bottom_taskbar_is_not_room_it_uses()
    {
        var top = Decide(null, Primary.Bounds.Center);
        var p = Decide(top, new PxPoint(top.Rect.Center.X, top.Rect.Y + 5), dragging: true);
        Assert.Equal(ToolbarSpot.Bottom, p.Spot);
        Assert.Equal(1392 - 12 - 52, p.Rect.Y); // above the taskbar (work area bottom 1392), not at the monitor's bottom
    }

    [Fact]
    public void Hovering_it_without_a_button_held_never_moves_it_so_it_can_be_clicked()
    {
        var top = Decide(null, Primary.Bounds.Center);
        var p = Decide(top, top.Rect.Center);
        Assert.Equal(top, p);
    }

    [Fact]
    public void A_dragging_cursor_reaching_it_moves_it_to_the_other_edge_once_and_it_does_not_flicker_back()
    {
        var current = Decide(null, Primary.Bounds.Center);
        int flips = 0;
        var spot = current.Spot;
        // From the middle straight up into the toolbar, then wobbling along it and back down to the middle.
        var path = new List<PxPoint>();
        for (int y = 700; y >= 20; y -= 10) path.Add(new PxPoint(1280, y));
        for (int x = 700; x <= 1900; x += 25) path.Add(new PxPoint(x, 30 + (x / 25 % 2 == 0 ? -6 : 6)));
        for (int y = 30; y <= 1300; y += 10) path.Add(new PxPoint(1280, y)); // down to just above the bottom spot's zone
        foreach (var p in path)
        {
            current = Decide(current, p, dragging: true);
            if (current.Spot != spot)
            {
                flips++;
                spot = current.Spot;
            }
        }
        // Down at the bottom it meets the toolbar again (now there): it goes back up, once. Two flips in all, each one
        // only because the cursor reached it.
        Assert.Equal(2, flips);
        Assert.Equal(ToolbarSpot.Top, spot);
        // Released: wherever the cursor is, no move.
        var released = Decide(current, new PxPoint(1280, 700));
        Assert.Equal(current, released);
    }

    [Fact]
    public void While_dragging_it_stays_on_its_monitor_even_if_the_cursor_crosses_to_another()
    {
        var current = Decide(null, Primary.Bounds.Center);
        var p = Decide(current, Right.Bounds.Center, dragging: true);
        Assert.Equal(Primary.DeviceName, p.Monitor);
        var released = Decide(p, Right.Bounds.Center);
        Assert.Equal(Right.DeviceName, released.Monitor);
        Assert.Equal(ToolbarSpot.Top, released.Spot); // a new monitor starts at the top
    }

    [Fact]
    public void A_region_covering_the_top_sends_it_to_the_bottom_and_one_covering_both_leaves_it_alone()
    {
        var top = Decide(null, Primary.Bounds.Center);
        var p = Decide(top, new PxPoint(1280, 900), region: new PxRect(600, 0, 1200, 500));
        Assert.Equal(ToolbarSpot.Bottom, p.Spot);
        var again = Decide(p, new PxPoint(1280, 900), region: new PxRect(600, 0, 1200, 500));
        Assert.Equal(p, again); // stable: no flicker between evaluations
        var full = Decide(top, new PxPoint(1280, 900), region: Primary.Bounds);
        Assert.Equal(ToolbarSpot.Top, full.Spot); // nowhere better: it stays
    }

    [Fact]
    public void A_region_on_another_monitor_does_not_move_it()
    {
        var top = Decide(null, Primary.Bounds.Center);
        var p = Decide(top, new PxPoint(1280, 900), region: new PxRect(2600, 0, 900, 600));
        Assert.Equal(ToolbarSpot.Top, p.Spot);
    }

    [Fact]
    public void A_region_spanning_two_monitors_moves_it_only_where_it_covers_the_toolbar()
    {
        // From the 150 % monitor above down into the primary's top: it covers the primary's top spot.
        var region = new PxRect(900, -300, 800, 600);
        var onPrimary = Decide(null, new PxPoint(1280, 900), region: region);
        Assert.Equal(ToolbarSpot.Bottom, onPrimary.Spot);
        var onAbove = Decide(null, new PxPoint(1280, -900), region: region);
        Assert.Equal(Above.DeviceName, onAbove.Monitor);
        Assert.Equal(ToolbarSpot.Top, onAbove.Spot); // the region is at the bottom of that monitor
    }

    [Fact]
    public void A_dragging_cursor_does_not_push_it_into_the_region()
    {
        // The region covers the bottom spot; the cursor drags into the top toolbar: moving down would cover the region.
        var top = Decide(null, Primary.Bounds.Center);
        var region = new PxRect(600, 900, 1200, 480);
        var p = Decide(top, top.Rect.Center, dragging: true, region: region);
        Assert.Equal(ToolbarSpot.Top, p.Spot);
    }

    [Fact]
    public void A_cursor_in_a_gap_between_monitors_uses_the_nearest()
    {
        var p = Decide(null, new PxPoint(-200, -500)); // left of the 150 % monitor, above the laptop: no monitor there
        Assert.Contains(p.Monitor, Layout.Select(m => m.DeviceName));
    }
}
