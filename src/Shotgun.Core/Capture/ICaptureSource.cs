using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;

namespace Shotgun.Core.Capture;

/// <summary>
/// Pipeline seam 1 (V1.md 2.2): produces the pixels to work on. v1 has one source, the region overlay
/// (<c>RegionCaptureSource</c> in Shotgun.App). Returns null when the user cancels.
/// </summary>
public interface ICaptureSource
{
    /// <summary>Stable identifier, e.g. "region".</summary>
    string Id { get; }

    Task<CaptureResult?> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken);
}

/// <summary>Why and how a capture was started.</summary>
/// <param name="Trigger">What started it: "hotkey", "tray", "--capture", "selftest", ...</param>
/// <param name="TriggerTimestamp"><see cref="System.Diagnostics.Stopwatch"/> timestamp of the trigger (latency origin).</param>
/// <param name="Automated">Driven by the in-process test harness: real pointer and keyboard input are ignored,
/// no window takes focus, nothing global (cursor, hotkeys) is touched.</param>
public sealed record CaptureRequest(string Trigger, long TriggerTimestamp, bool Automated = false)
{
    /// <summary>
    /// The editor chooses the region on the frozen frame (annotating on the screen, V1.md 1.4.1): the source returns
    /// the whole frame (<see cref="CaptureResult.IsWholeFrame"/>) as soon as it is frozen and leaves its surface (the
    /// overlay) up for the editor host, which picks the region as the document's crop.
    /// </summary>
    public bool RegionInEditor { get; init; }
}

/// <summary>
/// A confirmed capture: the selected pixels (physical, 1:1 with the screen) and where they came from. Owns
/// <see cref="Pixels"/>.
/// </summary>
public sealed class CaptureResult : IDisposable
{
    public CaptureResult(PixelBuffer pixels, PxRect selection, MonitorInfo monitor, IReadOnlyList<MonitorInfo> monitors,
        DateTimeOffset capturedAt, string sourceId, CaptureRequest request)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Size != selection.Size) throw new ArgumentException($"pixels {pixels.Size} != selection {selection.Size}", nameof(pixels));
        Pixels = pixels;
        Selection = selection;
        Monitor = monitor;
        Monitors = monitors;
        CapturedAt = capturedAt;
        SourceId = sourceId;
        Request = request;
    }

    /// <summary>Selected pixels, opaque BGRA, exactly <see cref="Selection"/>.Size.</summary>
    public PixelBuffer Pixels { get; }

    /// <summary>Selection in virtual-screen pixels.</summary>
    public PxRect Selection { get; }

    /// <summary>Monitor the selection was made on (holds its centre, else the nearest).</summary>
    public MonitorInfo Monitor { get; }

    public IReadOnlyList<MonitorInfo> Monitors { get; }

    /// <summary>When the frame was captured (local time; used for file names).</summary>
    public DateTimeOffset CapturedAt { get; }

    public string SourceId { get; }

    public CaptureRequest Request { get; }

    /// <summary>Selection confirmed (Stopwatch timestamp); origin of confirm-to-editor latency.</summary>
    public long ConfirmedTimestamp { get; init; }

    /// <summary>
    /// <see cref="Pixels"/> is the whole frozen frame (<see cref="Selection"/> = the frame's bounds) and the region is
    /// chosen in the editor, as the document's crop (<see cref="CaptureRequest.RegionInEditor"/>). The editor session
    /// then keeps a sparse canvas: only tiles that annotations touch are rendered and held.
    /// </summary>
    public bool IsWholeFrame { get; init; }

    public void Dispose() => Pixels.Dispose();
}
