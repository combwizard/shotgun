using System.Collections.Concurrent;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Shotgun.App.Overlay;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Time;
using Shotgun.Platform.Windows;
using Shotgun.Platform.Windows.Capture;

namespace Shotgun.App.Capture;

/// <summary>
/// The v1 capture source (V1.md 1.3): freeze the whole virtual desktop (parallel per-monitor capture on worker
/// threads) before any overlay shows, then let the user drag or snap a region on the per-monitor overlays.
/// </summary>
internal sealed class RegionCaptureSource : ICaptureSource
{
    private readonly ICaptureBackend _backend;
    private readonly OverlayManager _overlays;
    private readonly Func<Color> _accent;
    private readonly IClock _clock;
    private readonly Action<bool>? _holdEscapeHotkey;

    /// <param name="holdEscapeHotkey">Interactive captures hold a temporary global Esc hotkey while the overlay is up,
    /// so Esc works even if Windows refuses to activate the overlay (spike). Never for automated runs.</param>
    public RegionCaptureSource(ICaptureBackend backend, OverlayManager overlays, Func<Color> accent, IClock clock, Action<bool>? holdEscapeHotkey)
    {
        _backend = backend;
        _overlays = overlays;
        _accent = accent;
        _clock = clock;
        _holdEscapeHotkey = holdEscapeHotkey;
        _overlays.OverlayPresented += (_, _) => SettleGc();
    }

    /// <summary>
    /// FRICTION P2-17: Avalonia reports bitmap memory as GC pressure (the overlay slices, the editor's bitmap), and .NET
    /// induces a blocking gen-2 collection once a few MB of new pressure have accumulated since the last gen-2. Left
    /// alone, that collection (~5 ms, compacting) landed on the confirm -> editor path. Once the overlay is on screen
    /// the user is choosing a region and the UI thread is idle, so a background (non-blocking) gen-2 is started there;
    /// the editor's allocations after confirm then stay under the threshold.
    /// </summary>
    private static void SettleGc() => GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);

    public string Id => "region";

    /// <summary>Test-only (<c>--selftest-dpi</c> case 7): offer our own windows as snap targets.</summary>
    public bool IncludeOwnWindowsInSnap { get; set; }

    /// <summary>Raised when the overlay session starts (the harness drives it from here).</summary>
    public event Action<OverlaySession>? SessionStarted;

    public OverlaySession? ActiveSession => _overlays.Active;

    public async Task<CaptureResult?> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        long t0 = Timing.Now;

        // 1. Freeze the whole virtual desktop BEFORE any overlay is shown: per-monitor BitBlt on worker threads. As
        //    each monitor's tile is final, its overlay slice (an Avalonia bitmap) is built right there on that thread.
        var monitors = Monitors.Enumerate();
        var capturedAt = _clock.Now;
        var bounds = MonitorLayout.VirtualBounds(monitors);
        var slices = new ConcurrentDictionary<string, Bitmap>();
        void OnTileReady(PxRect tile, PixelBuffer pixels)
        {
            foreach (var m in monitors)
            {
                if (tile.Contains(m.Bounds)) slices[m.DeviceName] = OverlayManager.CreateSlice(pixels, bounds, m.Bounds);
            }
        }
        // Not cancellable once asked for: a token cancelled before the task starts would skip the capture and leave the
        // overlays below shown (cloaked) for nothing. Cancellation is checked once the frame exists, and cleans up.
        var captureTask = Task.Run(() => _backend.CaptureVirtualScreen(monitors, OnTileReady), CancellationToken.None);
        long t1 = Timing.Now;

        // 2. Meanwhile, on the UI thread: the overlay windows get their monitor size back and are shown DWM-cloaked
        //    and empty (not composed, so neither visible nor in the capture), and the snap candidates are enumerated.
        _overlays.ShowCloaked(monitors);
        long tShown = Timing.Now;
        var windows = WindowSnapEnumerator.Enumerate(monitors, IncludeOwnWindowsInSnap);
        long t2 = Timing.Now;
        Log.Info($"capture ({request.Trigger}): UI thread during capture: overlays shown cloaked {Timing.Ms(t1, tShown):F2} ms, snap enumeration {Timing.Ms(tShown, t2):F2} ms");
        CapturedFrame frame;
        try
        {
            frame = await captureTask;
        }
        catch (Exception ex)
        {
            // Whatever failed, nothing may stay behind: the slices built so far and the overlays shown cloaked. The
            // failure goes on to the host, which logs it and shows an error toast (a silent "cancel" hid it).
            foreach (var s in slices.Values) s.Dispose();
            _overlays.AbortShown();
            Log.Error("capture failed", ex);
            throw;
        }
        long t3 = Timing.Now;
        if (cancellationToken.IsCancellationRequested)
        {
            foreach (var s in slices.Values) s.Dispose();
            frame.Dispose();
            _overlays.AbortShown();
            Log.Info($"capture ({request.Trigger}): cancelled before the overlay was shown");
            return null;
        }

        bool handedOver = false;
        try
        {
            var session = new OverlaySession(frame, windows, request);
            if (request.RegionInEditor)
            {
                // Annotating on the screen (V1.md 1.4.1): the overlay goes up exactly as below, then stays up for the
                // on-screen editor, which picks the region itself. The whole frame is handed over (no copy); the editor
                // session owns it now, and the editor ends the overlays before the session is disposed.
                _overlays.Begin(session, _accent(), slices);
                Log.Info($"capture ({request.Trigger}): capture started at {Timing.Ms(request.TriggerTimestamp, t1):F2} ms, overlays shown cloaked + {windows.Count} snap windows {Timing.Ms(t1, t2):F2} ms, " +
                         $"frame {frame.Bounds} ready at {Timing.Ms(request.TriggerTimestamp, t3):F2} ms, overlays shown at {Timing.Ms(request.TriggerTimestamp, Timing.Now):F2} ms; region chosen on the screen");
                SessionStarted?.Invoke(session);
                var at = request.Automated ? MonitorLayout.Primary(monitors).Bounds.Center : NativeCursor.GetPosition();
                var cursorMonitor = MonitorLayout.FromPoint(monitors, at) ?? MonitorLayout.Primary(monitors);
                handedOver = true;
                return new CaptureResult(frame.Pixels, frame.Bounds, cursorMonitor, monitors, capturedAt, Id, request) { IsWholeFrame = true, ConfirmedTimestamp = Timing.Now };
            }
            // Synchronous continuation: confirm -> crop -> editor runs inline on the UI thread like the spike did; an
            // asynchronous continuation would add a dispatcher round trip to confirm -> editor latency.
            var choice = new TaskCompletionSource<PxRect?>();
            session.Confirmed += r => choice.TrySetResult(r);
            session.Cancelled += () => choice.TrySetResult(null);
            using var reg = cancellationToken.Register(() => Dispatcher.UIThread.Post(session.Cancel));

            bool holdEsc = !request.Automated && _holdEscapeHotkey != null;
            if (holdEsc) _holdEscapeHotkey!(true);
            try
            {
                _overlays.Begin(session, _accent(), slices);
                Log.Info($"capture ({request.Trigger}): capture started at {Timing.Ms(request.TriggerTimestamp, t1):F2} ms, overlays shown cloaked + {windows.Count} snap windows {Timing.Ms(t1, t2):F2} ms, " +
                         $"frame {frame.Bounds} ready at {Timing.Ms(request.TriggerTimestamp, t3):F2} ms, overlays shown at {Timing.Ms(request.TriggerTimestamp, Timing.Now):F2} ms");
                SessionStarted?.Invoke(session);
                var rect = await choice.Task;
                long tConfirm = session.ConfirmedTimestamp != 0 ? session.ConfirmedTimestamp : Timing.Now;
                if (rect is not { } r)
                {
                    _overlays.End();
                    Log.Info("capture cancelled");
                    MemoryTrim.Schedule();
                    return null;
                }
                // The capture result owns the crop and the editor session disposes it: no GC pressure (FRICTION P2-17).
                var pixels = frame.CopyRegion(r, trackGcPressure: false);
                _overlays.End();
                var monitor = MonitorLayout.FromPoint(monitors, r.Center) ?? MonitorLayout.Nearest(monitors, r.Center);
                Log.Info($"selection confirmed: {r} on {monitor.ShortName}; crop + overlays hidden in {Timing.Ms(tConfirm, Timing.Now):F2} ms");
                return new CaptureResult(pixels, r, monitor, monitors, capturedAt, Id, request) { ConfirmedTimestamp = tConfirm };
            }
            finally
            {
                if (holdEsc) _holdEscapeHotkey!(false);
            }
        }
        finally
        {
            // Not compacted here on confirm: a blocking GC would land on the confirm -> editor latency. The host
            // trims after the editor closes, as the spike did.
            if (!handedOver) frame.Dispose();
        }
    }
}

/// <summary>Gives the large capture buffers back to the OS once a capture cycle ends (spike).</summary>
internal static class MemoryTrim
{
    public static void Schedule() => Dispatcher.UIThread.Post(() =>
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
    }, DispatcherPriority.Background);
}
