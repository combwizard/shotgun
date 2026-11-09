using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;

namespace Shotgun.Core.Capture;

/// <summary>
/// The frozen frame: the whole virtual desktop in physical pixels, captured before any overlay is shown.
/// Virtual-screen pixel (x, y) is buffer pixel (x - Bounds.X, y - Bounds.Y). Areas covered by no monitor are black.
/// </summary>
public sealed class CapturedFrame : IDisposable
{
    public CapturedFrame(PixelBuffer pixels, PxRect bounds, IReadOnlyList<MonitorInfo> monitors, string backend)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Size != bounds.Size) throw new ArgumentException($"pixels {pixels.Size} != bounds {bounds.Size}", nameof(pixels));
        Pixels = pixels;
        Bounds = bounds;
        Monitors = monitors;
        Backend = backend;
    }

    public PixelBuffer Pixels { get; }

    /// <summary>Virtual-screen rectangle the buffer covers.</summary>
    public PxRect Bounds { get; }

    /// <summary>Monitor layout at capture time.</summary>
    public IReadOnlyList<MonitorInfo> Monitors { get; }

    /// <summary>Capture backend that produced the frame ("gdi", later "dxgi").</summary>
    public string Backend { get; }

    /// <summary>Virtual-screen rectangle to buffer coordinates.</summary>
    public PxRect ToLocal(PxRect virtualRect) => virtualRect.Offset(-Bounds.X, -Bounds.Y);

    /// <summary>0xRRGGBB at a virtual-screen pixel, or 0 outside the frame.</summary>
    public uint PixelAt(int x, int y) =>
        Bounds.Contains(new PxPoint(x, y)) && !Pixels.IsDisposed ? Pixels.GetPixel(x - Bounds.X, y - Bounds.Y) & 0x00FFFFFFu : 0u;

    /// <summary>Copies a virtual-screen region (must lie inside <see cref="Bounds"/>) into a new opaque buffer.</summary>
    public PixelBuffer CopyRegion(PxRect virtualRect, bool trackGcPressure = true) => Pixels.Copy(ToLocal(virtualRect), trackGcPressure);

    public void Dispose() => Pixels.Dispose();
}
