using Shotgun.Core.Capture;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Platform.Windows.Capture;

namespace Shotgun.App.Harness;

/// <summary>
/// <c>--selftest-faults</c> only: failures injected in-process, so the crash handling (a failed warm-up step, a capture
/// that throws, an encode that throws, exceptions nobody catches) is tested through the real code paths. Composed in
/// <see cref="AppHost"/> only in that mode; never in a normal run.
/// </summary>
internal sealed class FaultPlan
{
    /// <summary>The warm-up step that throws at startup ("overlays"), or null.</summary>
    public string? FailWarmupStep { get; set; } = "overlays";

    public static InjectedFaultException Fault(string what) => new($"injected fault: {what} (--selftest-faults)");
}

internal sealed class InjectedFaultException(string message) : Exception(message);

/// <summary>A capture backend whose next capture throws (once per <see cref="FailNext"/>).</summary>
internal sealed class FaultyCaptureBackend(ICaptureBackend inner) : ICaptureBackend
{
    public bool FailNext { get; set; }

    public string Name => inner.Name;

    public string? LastUsed => inner.LastUsed;

    public CapturedFrame CaptureVirtualScreen(IReadOnlyList<MonitorInfo> monitors, Action<PxRect, PixelBuffer>? tileReady = null)
    {
        if (FailNext)
        {
            FailNext = false;
            throw FaultPlan.Fault("capture backend");
        }
        return inner.CaptureVirtualScreen(monitors, tileReady);
    }

    public void Warmup(MonitorInfo monitor) => inner.Warmup(monitor);
}

/// <summary>An encoder whose next encode throws (once per <see cref="FailNext"/>).</summary>
internal sealed class FaultyEncoder(IImageEncoder inner) : IImageEncoder
{
    public volatile bool FailNext;

    public string FileExtension => inner.FileExtension;

    public EncodedImage Encode(PixelBuffer pixels)
    {
        if (FailNext)
        {
            FailNext = false;
            throw FaultPlan.Fault("PNG encoder");
        }
        return inner.Encode(pixels);
    }
}
