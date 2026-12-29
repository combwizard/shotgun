using Avalonia.Threading;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Output;

/// <summary>Destination ids used by editor commands (Ctrl+C = clipboard, Ctrl+S = folder; <see cref="Editor.EditorOutputs"/>).</summary>
internal static class OutputIds
{
    public const string Clipboard = "clipboard";
    public const string Folder = "folder";
}

/// <summary>
/// PNG + CF_DIBV5 (flattened on white) via the Win32 clipboard (V1.md 1.5). Immediate stage: it completes before the
/// folder starts. All clipboard work, building the two blocks and handing them over, runs on the dedicated
/// <see cref="ClipboardThread"/>: SetClipboardData copies the blocks into system memory on the calling thread
/// (15-50 ms for a 4K image that does not compress), and the UI thread must not wait for that (V1.md 2.5).
/// </summary>
internal sealed class ClipboardDestination : IOutputDestination
{
    private readonly ClipboardThread _thread;
    private readonly Func<AppSettings> _settings;

    public ClipboardDestination(ClipboardThread thread, Func<AppSettings> settings)
    {
        _thread = thread;
        _settings = settings;
    }

    public string Id => OutputIds.Clipboard;

    public DeliveryStage Stage => DeliveryStage.Immediate;

    public bool IsEnabled => _settings().Output.CopyToClipboard;

    /// <summary>
    /// The last delivery, in ms: building the blocks and handing them over (both on the clipboard thread), and the
    /// UI thread's own share (posting the work and resuming afterwards).
    /// </summary>
    public (double PrepareMs, double SetMs, double UiThreadMs) LastTiming { get; private set; }

    public async Task<OutputResult> DeliverAsync(EncodedImage image, CaptureContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        var bytes = image.Bytes;
        var pixels = image.Pixels; // borrowed from the session, valid for the whole delivery
        long t0 = Timing.Now;
        var work = _thread.InvokeAsync(owner =>
        {
            long a = Timing.Now;
            using var payload = ClipboardWriter.Prepare(bytes.Span, pixels);
            long b = Timing.Now;
            ClipboardWriter.Set(owner, payload);
            return (Timing.Ms(a, b), Timing.Ms(b, Timing.Now));
        });
        double ui = Timing.Ms(t0, Timing.Now);
        var (prepare, set) = await work;
        long t1 = Timing.Now;
        LastTiming = (prepare, set, ui + Timing.Ms(t1, Timing.Now));
        Core.Diagnostics.Log.Info($"clipboard: PNG {image.Bytes.Length} bytes + CF_DIBV5 {image.Size} on the clipboard thread: built in {prepare:F2} ms, set in {set:F2} ms; UI thread {ui:F3} ms");
        return OutputResult.Ok(Id);
    }
}
