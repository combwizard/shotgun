using Avalonia.Threading;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Output;

/// <summary>Destination ids used by editor commands (Ctrl+C = clipboard, Ctrl+S = folder).</summary>
internal static class OutputIds
{
    public const string Clipboard = "clipboard";
    public const string Folder = "folder";
}

/// <summary>
/// PNG + CF_DIBV5 (flattened on white) via Win32 (V1.md 1.5). Immediate stage: runs first, synchronously, on the
/// UI thread (the clipboard is owned by our message window, which lives on the UI thread).
/// </summary>
internal sealed class ClipboardDestination : IOutputDestination
{
    private readonly Func<nint> _owner;
    private readonly Func<AppSettings> _settings;

    public ClipboardDestination(Func<nint> ownerHwnd, Func<AppSettings> settings)
    {
        _owner = ownerHwnd;
        _settings = settings;
    }

    public string Id => OutputIds.Clipboard;

    public DeliveryStage Stage => DeliveryStage.Immediate;

    public bool IsEnabled => _settings().Output.CopyToClipboard;

    public Task<OutputResult> DeliverAsync(EncodedImage image, CaptureContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!Dispatcher.UIThread.CheckAccess())
        {
            // The stage calls immediate destinations on the caller's thread; marshal if that was not the UI thread.
            return Dispatcher.UIThread.InvokeAsync(() => Write(image)).GetTask();
        }
        return Task.FromResult(Write(image));
    }

    private OutputResult Write(EncodedImage image)
    {
        long t0 = Timing.Now;
        ClipboardWriter.SetPngAndDibV5(_owner(), image.Bytes.Span, image.Pixels);
        Core.Diagnostics.Log.Info($"clipboard: PNG {image.Bytes.Length} bytes + CF_DIBV5 {image.Size} in {Timing.Ms(t0, Timing.Now):F2} ms");
        return OutputResult.Ok(Id);
    }
}
