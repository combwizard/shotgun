using Shotgun.Core.Geometry;

namespace Shotgun.Core.Tests;

public sealed class RegionSizeInputTests
{
    [Theory]
    [InlineData("256x942", 256, 942)]
    [InlineData("256X942", 256, 942)]
    [InlineData("256×942", 256, 942)]
    [InlineData("80*50", 80, 50)]
    public void Parses_common_size_forms(string text, int w, int h)
    {
        var input = new RegionSizeInput();
        Assert.True(input.TryAppend(text));
        Assert.Equal(new PxSize(w, h), input.ParsedSize);
        Assert.Equal(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{w} × {h}"), input.DisplayText);
    }

    [Fact]
    public void Incomplete_and_invalid_sizes_are_not_parsed()
    {
        var input = new RegionSizeInput();
        Assert.True(input.TryAppend("256"));
        Assert.Null(input.ParsedSize);
        // Without a separator the display is the raw digits until one is typed.
        Assert.Equal("256", input.DisplayText);

        Assert.True(input.TryAppend('x'));
        Assert.Equal("256 × _", input.DisplayText);
        Assert.Null(input.ParsedSize);

        Assert.True(input.TryAppend("1"));
        Assert.Null(input.ParsedSize); // height 1 < 2
        Assert.True(input.Backspace());
        Assert.True(input.TryAppend("0"));
        Assert.Null(input.ParsedSize); // 0 < 2

        var junk = new RegionSizeInput();
        Assert.False(junk.TryAppend("ab"));
        Assert.True(junk.IsEmpty);
        Assert.False(junk.TryAppend('x')); // separator with no width
    }

    [Fact]
    public void Backspace_and_clear()
    {
        var input = new RegionSizeInput();
        Assert.False(input.Backspace());
        Assert.False(input.Clear());
        Assert.True(input.TryAppend("12x34"));
        Assert.True(input.Backspace());
        Assert.Equal("12x3", input.Buffer);
        Assert.True(input.Clear());
        Assert.True(input.IsEmpty);
    }

    [Fact]
    public void PlaceAtCursor_clamps_size_and_keeps_the_rect_inside_the_frame()
    {
        var frame = new PxRect(0, 0, 100, 80);
        Assert.Equal(new PxSize(100, 80), RegionSizeInput.ClampToFrame(new PxSize(500, 900), frame));
        Assert.Equal(new PxRect(0, 0, 80, 50), RegionSizeInput.PlaceAtCursor(new PxPoint(0, 0), new PxSize(80, 50), frame));
        // Near the bottom-right: top-left slides so the rect still fits.
        Assert.Equal(new PxRect(20, 30, 80, 50), RegionSizeInput.PlaceAtCursor(new PxPoint(90, 70), new PxSize(80, 50), frame));
    }

    [Fact]
    public void Second_separator_and_leading_separator_are_ignored()
    {
        var input = new RegionSizeInput();
        Assert.True(input.TryAppend("10x20"));
        Assert.False(input.TryAppend('x'));
        Assert.Equal(new PxSize(10, 20), input.ParsedSize);
    }
}

public sealed class OverlayViewZoomTests
{
    private static readonly PxRect Mon = new(100, 200, 1920, 1080);

    [Fact]
    public void StepFactor_walks_1_2_4_8_and_shift_jumps()
    {
        Assert.Equal(2, OverlayViewZoom.StepFactor(1, +1, shift: false));
        Assert.Equal(4, OverlayViewZoom.StepFactor(2, +1, shift: false));
        Assert.Equal(8, OverlayViewZoom.StepFactor(4, +1, shift: false));
        Assert.Equal(8, OverlayViewZoom.StepFactor(8, +1, shift: false));
        Assert.Equal(4, OverlayViewZoom.StepFactor(8, -1, shift: false));
        Assert.Equal(1, OverlayViewZoom.StepFactor(2, -1, shift: false));
        Assert.Equal(8, OverlayViewZoom.StepFactor(1, +1, shift: true));
        Assert.Equal(1, OverlayViewZoom.StepFactor(8, -1, shift: true));
    }

    [Fact]
    public void Unproject_at_4x_maps_four_screen_pixels_to_one_image_pixel()
    {
        var cursor = new PxPoint(500, 400);
        var z = OverlayViewZoom.AroundCursor(4, cursor, Mon);
        Assert.Equal(cursor, z.Unproject(cursor));
        Assert.Equal(cursor, z.Unproject(cursor.Offset(1, 0)));
        Assert.Equal(cursor, z.Unproject(cursor.Offset(3, 3)));
        Assert.Equal(cursor.Offset(1, 0), z.Unproject(cursor.Offset(4, 0)));
        Assert.Equal(cursor.Offset(0, 1), z.Unproject(cursor.Offset(0, 4)));
        Assert.Equal(cursor.Offset(-1, -1), z.Unproject(cursor.Offset(-1, -1)));
        Assert.Equal(cursor.Offset(-1, -1), z.Unproject(cursor.Offset(-4, -4)));
    }

    [Fact]
    public void Project_round_trips_with_Unproject_at_the_cell_origin()
    {
        var cursor = new PxPoint(500, 400);
        var z = OverlayViewZoom.AroundCursor(8, cursor, Mon);
        var img = cursor.Offset(3, -2);
        Assert.Equal(img, z.Unproject(z.Project(img)));
        Assert.Equal(cursor, z.Unproject(z.Project(cursor)));
    }

    [Fact]
    public void Zoom_in_keeps_the_image_pixel_under_the_pointer()
    {
        var cursor = new PxPoint(300, 350);
        // At 1×, screen == image. Zoom to 2× around that pixel: Unproject of the same screen point stays the same.
        var z2 = OverlayViewZoom.AroundCursor(2, cursor, Mon);
        Assert.Equal(cursor, z2.Unproject(cursor));
        var z4 = OverlayViewZoom.AroundCursor(4, cursor, Mon);
        Assert.Equal(cursor, z4.Unproject(cursor));
    }

    [Fact]
    public void Outside_the_monitor_clamps_to_the_zoomed_monitor()
    {
        var cursor = new PxPoint(500, 400);
        var z = OverlayViewZoom.AroundCursor(4, cursor, Mon);
        var outside = new PxPoint(Mon.Right + 50, Mon.Y + 10);
        var un = z.Unproject(outside);
        Assert.True(Mon.Contains(un));
        // Screen is clamped to the right edge, then unprojected; the image x is still inside the monitor.
        Assert.True(un.X >= Mon.X && un.X < Mon.Right);
    }

    [Fact]
    public void Identity_is_a_no_op()
    {
        var p = new PxPoint(12, 34);
        Assert.Equal(p, OverlayViewZoom.Identity.Unproject(p));
        Assert.Equal(p, OverlayViewZoom.Identity.Project(p));
        Assert.True(new OverlayViewZoom(1, p, Mon).IsIdentity);
    }
}
