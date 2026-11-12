namespace Shotgun.Core.Geometry;

/// <summary>
/// Pick-time view zoom on the frozen overlay (V1.md 1.3): each image pixel becomes <see cref="Factor"/> device
/// pixels around an anchor so click-and-drag can land on exact pixels. Overlay windows stay full-monitor; only
/// the draw transform and pointer unproject change. Allowed factors are 1, 2, 4 and 8.
/// </summary>
public readonly record struct OverlayViewZoom
{
    public static readonly int[] Steps = [1, 2, 4, 8];

    public static OverlayViewZoom Identity { get; } = new(1, PxPoint.Origin, PxRect.Empty);

    /// <param name="factor">Device pixels per image pixel (1, 2, 4 or 8).</param>
    /// <param name="anchorImage">Image pixel that stays under the pointer when the factor changes.</param>
    /// <param name="monitor">The zoomed monitor's bounds in virtual-screen pixels; empty means identity.</param>
    public OverlayViewZoom(int factor, PxPoint anchorImage, PxRect monitor)
    {
        Factor = NormalizeFactor(factor);
        AnchorImage = anchorImage;
        Monitor = monitor;
    }

    /// <summary>Device pixels per image pixel.</summary>
    public int Factor { get; }

    /// <summary>Image pixel kept under the pointer across zoom steps.</summary>
    public PxPoint AnchorImage { get; }

    /// <summary>Bounds of the zoomed monitor (virtual-screen pixels).</summary>
    public PxRect Monitor { get; }

    public bool IsIdentity => Factor == 1 || Monitor.IsEmpty;

    /// <summary>Clamps <paramref name="factor"/> to the nearest allowed step.</summary>
    public static int NormalizeFactor(int factor)
    {
        if (factor <= 1) return 1;
        if (factor <= 2) return 2;
        if (factor <= 4) return 4;
        return 8;
    }

    /// <summary>Next factor after a wheel notch: up zooms in, down zooms out. Shift jumps to 8 or 1.</summary>
    public static int StepFactor(int current, int wheelDeltaSign, bool shift)
    {
        int f = NormalizeFactor(current);
        if (shift) return wheelDeltaSign > 0 ? 8 : 1;
        int i = Array.IndexOf(Steps, f);
        if (i < 0) i = 0;
        if (wheelDeltaSign > 0) return Steps[Math.Min(Steps.Length - 1, i + 1)];
        return Steps[Math.Max(0, i - 1)];
    }

    /// <summary>
    /// Builds a zoom that keeps <paramref name="cursorImage"/> under the screen point it currently maps to
    /// (the image pixel under the pointer stays put).
    /// </summary>
    public static OverlayViewZoom AroundCursor(int factor, PxPoint cursorImage, PxRect monitor) =>
        new(factor, cursorImage, monitor);

    /// <summary>
    /// Virtual-screen (device) point → image pixel. Outside the zoomed monitor, or at factor 1, identity.
    /// When zoomed, the pointer is clamped to the monitor so a drag cannot span another display.
    /// </summary>
    public PxPoint Unproject(PxPoint screen)
    {
        if (IsIdentity) return screen;
        var p = Monitor.Clamp(screen);
        // Top-left of the zoomed view is placed so AnchorImage maps to the same screen cell it had at 1×
        // when the zoom was applied: screen = monitor.Origin + (image - anchor) * factor + (anchor - monitor.Origin)
        // simplifies to: image = anchor + floor((screen - anchor) / factor) when the anchor was the cursor.
        int ix = AnchorImage.X + FloorDiv(p.X - AnchorImage.X, Factor);
        int iy = AnchorImage.Y + FloorDiv(p.Y - AnchorImage.Y, Factor);
        return Monitor.Clamp(new PxPoint(ix, iy));
    }

    /// <summary>Image pixel → virtual-screen point (top-left of that pixel's zoomed cell).</summary>
    public PxPoint Project(PxPoint image)
    {
        if (IsIdentity) return image;
        int sx = AnchorImage.X + (image.X - AnchorImage.X) * Factor;
        int sy = AnchorImage.Y + (image.Y - AnchorImage.Y) * Factor;
        return new PxPoint(sx, sy);
    }

    /// <summary>
    /// DIP offset and scale for drawing one monitor's slice: image pixel (mx, my) in monitor-local coords draws at
    /// <c>((mx - originLocal) * factor + originLocal) / dpiScale</c> when this zoom applies to that monitor.
    /// </summary>
    public (double OffsetX, double OffsetY, double PixelScale) DrawTransform(PxRect monitorBounds, double dpiScale)
    {
        if (IsIdentity || monitorBounds != Monitor)
            return (0, 0, 1 / dpiScale);
        // Image pixel I maps to screen S = A + (I - A) * F. In monitor-local image coords L = I - mon.Origin,
        // local screen = (A - mon) + (L - (A - mon)) * F = (1-F)*(A-mon) + L*F.
        double ax = AnchorImage.X - monitorBounds.X;
        double ay = AnchorImage.Y - monitorBounds.Y;
        double ox = (1 - Factor) * ax;
        double oy = (1 - Factor) * ay;
        return (ox / dpiScale, oy / dpiScale, Factor / dpiScale);
    }

    private static int FloorDiv(int a, int b)
    {
        // Truncation toward -∞ for negative numerators (pointer left/above the anchor).
        if (a >= 0) return a / b;
        return (a - (b - 1)) / b;
    }
}
