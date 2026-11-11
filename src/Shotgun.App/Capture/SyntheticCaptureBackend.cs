using Shotgun.Core.Capture;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Platform.Windows.Capture;

namespace Shotgun.App.Capture;

/// <summary>
/// --synthetic-frame: a capture backend that "captures" the deterministic <see cref="TestPattern"/> instead of the
/// desktop. Everything downstream (overlay, editor, output, WYSIWYG read-back) runs unchanged, but test runs are
/// reproducible and their evidence images show no browser tabs, window titles or hosts, so they are safe to commit.
/// </summary>
internal sealed class SyntheticCaptureBackend : ICaptureBackend
{
    public string Name => "synthetic";

    public string? LastUsed => "synthetic";

    public CapturedFrame CaptureVirtualScreen(IReadOnlyList<MonitorInfo> monitors, Action<PxRect, PixelBuffer>? tileReady = null)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        var bounds = MonitorLayout.VirtualBounds(monitors);
        var pixels = TestPattern.Create(bounds);
        if (tileReady != null)
        {
            foreach (var m in monitors) tileReady(m.Bounds, pixels);
        }
        return new CapturedFrame(pixels, bounds, monitors, Name);
    }

    public void Warmup(MonitorInfo monitor) => TestPattern.Create(new PxRect(monitor.Bounds.TopLeft, new PxSize(64, 64))).Dispose();
}
