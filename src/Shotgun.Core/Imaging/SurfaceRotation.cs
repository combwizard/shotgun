using Shotgun.Core.Geometry;

namespace Shotgun.Core.Imaging;

/// <summary>
/// How a display's scan-out surface relates to its desktop rectangle (DXGI_MODE_ROTATION minus one). Desktop
/// Duplication hands out the surface in scan-out orientation; GDI and the frozen frame are in desktop orientation,
/// so a rotated output is turned upright while it is copied (<see cref="SurfaceCopy"/>).
/// </summary>
public enum SurfaceRotation
{
    /// <summary>Scan-out and desktop orientation are the same (landscape, the usual case).</summary>
    Identity = 0,

    /// <summary>DXGI_MODE_ROTATION_ROTATE90 (Windows "Portrait"): the desktop's top-left pixel is the surface's bottom-left.</summary>
    Rotate90 = 1,

    /// <summary>DXGI_MODE_ROTATION_ROTATE180 ("Landscape (flipped)"): the desktop's top-left pixel is the surface's bottom-right.</summary>
    Rotate180 = 2,

    /// <summary>DXGI_MODE_ROTATION_ROTATE270 ("Portrait (flipped)"): the desktop's top-left pixel is the surface's top-right.</summary>
    Rotate270 = 3,
}

/// <summary>
/// The pixel mapping between a scan-out surface and its upright desktop image. Matches the dirty-rectangle mapping
/// of Microsoft's Desktop Duplication sample (DisplayManager::SetDirtyVert): for ROTATE90 a surface pixel (u, v)
/// lands at desktop (W - 1 - v, u), for ROTATE180 at (W - 1 - u, H - 1 - v), for ROTATE270 at (v, H - 1 - u),
/// where W x H is the desktop size.
/// </summary>
public static class RotationMapping
{
    /// <summary>Maps a DXGI_MODE_ROTATION value (0 unspecified, 1 identity, 2 = 90, 3 = 180, 4 = 270).</summary>
    public static SurfaceRotation FromDxgi(int dxgiModeRotation) => dxgiModeRotation switch
    {
        2 => SurfaceRotation.Rotate90,
        3 => SurfaceRotation.Rotate180,
        4 => SurfaceRotation.Rotate270,
        _ => SurfaceRotation.Identity, // 0 (unspecified) and 1 (identity)
    };

    public static bool SwapsAxes(SurfaceRotation r) => r is SurfaceRotation.Rotate90 or SurfaceRotation.Rotate270;

    /// <summary>The upright (desktop) size of a surface of <paramref name="surface"/> size.</summary>
    public static PxSize DesktopSize(SurfaceRotation r, PxSize surface) => SwapsAxes(r) ? new PxSize(surface.Height, surface.Width) : surface;

    /// <summary>The surface size that shows a desktop of <paramref name="desktop"/> size.</summary>
    public static PxSize SurfaceSize(SurfaceRotation r, PxSize desktop) => DesktopSize(r, desktop); // a quarter turn is its own size inverse

    /// <summary>The surface pixel that is shown at desktop pixel <paramref name="d"/> (desktop-local coordinates).</summary>
    public static PxPoint SurfacePixelFor(SurfaceRotation r, PxSize desktop, PxPoint d) => r switch
    {
        SurfaceRotation.Rotate90 => new PxPoint(d.Y, desktop.Width - 1 - d.X),
        SurfaceRotation.Rotate180 => new PxPoint(desktop.Width - 1 - d.X, desktop.Height - 1 - d.Y),
        SurfaceRotation.Rotate270 => new PxPoint(desktop.Height - 1 - d.Y, d.X),
        _ => d,
    };

    /// <summary>The desktop pixel where surface pixel <paramref name="s"/> appears (inverse of <see cref="SurfacePixelFor"/>).</summary>
    public static PxPoint DesktopPixelFor(SurfaceRotation r, PxSize desktop, PxPoint s) => r switch
    {
        SurfaceRotation.Rotate90 => new PxPoint(desktop.Width - 1 - s.Y, s.X),
        SurfaceRotation.Rotate180 => new PxPoint(desktop.Width - 1 - s.X, desktop.Height - 1 - s.Y),
        SurfaceRotation.Rotate270 => new PxPoint(s.Y, desktop.Height - 1 - s.X),
        _ => s,
    };

    /// <summary>
    /// For one upright row: the byte offset of its first pixel in the surface and the byte step from one desktop
    /// pixel to the next (the row walks a surface column for the quarter turns).
    /// </summary>
    public static (long Start, long Step) RowWalk(SurfaceRotation r, PxSize desktop, int y, int surfacePitch, int bytesPerPixel)
    {
        var s0 = SurfacePixelFor(r, desktop, new PxPoint(0, y));
        long start = (long)s0.Y * surfacePitch + (long)s0.X * bytesPerPixel;
        long step = r switch
        {
            SurfaceRotation.Rotate90 => -surfacePitch,
            SurfaceRotation.Rotate180 => -bytesPerPixel,
            SurfaceRotation.Rotate270 => surfacePitch,
            _ => bytesPerPixel,
        };
        return (start, step);
    }
}
