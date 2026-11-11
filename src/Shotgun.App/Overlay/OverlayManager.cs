using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Overlay;

/// <summary>
/// Owns the per-monitor overlay windows and wires them to the active <see cref="OverlaySession"/>. Windows are
/// shown DWM-cloaked and uncloaked together once every monitor has rendered its first frame, so nothing stale or
/// half-drawn appears and all monitors flip in the same DWM frame. Ported from the spike.
/// </summary>
internal sealed class OverlayManager
{
    private readonly List<OverlayWindow> _windows = [];
    private string _monitorKey = "";
    private bool _framePending;
    private int _presentedCount;
    private long _firstPresentedTs, _allPresentedTs;
    private int _parkGeneration;
    /// <summary>Window size (physical px) during the startup warm-up: big enough for the magnifier and readout.</summary>
    private const int WarmupWindowSize = 360;

    private readonly object _cloakGate = new();
    private bool _warmingUp;
    private bool _shownCloaked;
    private TaskCompletionSource? _warmupDone;

    public OverlaySession? Active { get; private set; }

    public bool IsActive => Active != null;

    /// <summary>The active session's overlays are uncloaked and composed (<see cref="OverlayPresented"/> was raised).</summary>
    public bool IsPresented { get; private set; }

    /// <summary>The windows are shown cloaked for a capture that has not reached its overlay yet (harness: never left so).</summary>
    public bool IsShownCloaked => _shownCloaked;

    public IReadOnlyList<OverlayWindow> Windows => _windows;

    /// <summary>Animation-frame timestamps (render clock) collected while <see cref="CollectFrameStats"/> is set.</summary>
    public List<double> FrameTimestampsMs { get; } = [];

    public List<double> RenderCpuMs { get; } = [];

    public bool CollectFrameStats { get; set; }

    /// <summary>Extra per-frame hook (the harness moves its virtual cursor every frame).</summary>
    public Action<TimeSpan>? FrameCallback { get; set; }

    /// <summary>(trigger -> all overlays rendered, trigger -> uncloaked and composed) in ms.</summary>
    public event Action<double, double>? OverlayPresented;

    /// <summary>Raised when the overlays have been parked (tiny, cloaked, off-screen).</summary>
    public event Action? Parked;

    /// <summary>Creates the hidden overlay windows ahead of time (cuts hotkey latency).</summary>
    public void Prewarm(IReadOnlyList<MonitorInfo> monitors) => EnsureWindows(monitors);

    private void EnsureWindows(IReadOnlyList<MonitorInfo> monitors)
    {
        var key = string.Join("|", monitors.Select(m => m.ToString()));
        if (key == _monitorKey && _windows.Count == monitors.Count) return;
        foreach (var w in _windows) w.CloseForReal();
        _windows.Clear();
        foreach (var m in monitors)
        {
            var w = new OverlayWindow(m);
            w.Surface.FirstFramePresented += OnFirstFramePresented;
            w.Surface.Rendered += ms =>
            {
                if (CollectFrameStats) RenderCpuMs.Add(ms);
            };
            _windows.Add(w);
        }
        _monitorKey = key;
        Log.Info($"overlay windows created (hidden): {_windows.Count}");
    }

    /// <param name="prebuiltSlices">Per-monitor slices already built on the capture threads (by device name);
    /// missing ones are built here. Ownership passes to the overlay surfaces.</param>
    public void Begin(OverlaySession session, Color accent, IReadOnlyDictionary<string, Bitmap>? prebuiltSlices = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        EnsureWindows(session.Monitors);
        Active = session;
        IsPresented = false;
        _parkGeneration++; // cancel a pending park-hide
        bool alreadyShown = _shownCloaked && !_warmingUp;
        _shownCloaked = false;
        // Warm-up renders on small windows: full-size swap chains are never allocated at startup.
        foreach (var w in _windows)
        {
            if (_warmingUp) w.Park(WarmupWindowSize);
            else if (!alreadyShown) w.Unpark();
        }
        _presentedCount = 0;
        _firstPresentedTs = _allPresentedTs = 0;

        long t0 = Timing.Now;
        var frame = session.Frame;
        var slices = new Bitmap[_windows.Count];
        Parallel.For(0, _windows.Count, i =>
            slices[i] = prebuiltSlices != null && prebuiltSlices.TryGetValue(_windows[i].Monitor.DeviceName, out var b) ? b
                : CreateSlice(frame.Pixels, frame.Bounds, _windows[i].Monitor.Bounds));
        long t1 = Timing.Now;

        for (int i = 0; i < _windows.Count; i++) _windows[i].Surface.Attach(session, slices[i], accent);
        session.Changed += OnSessionChanged;
        session.AnimationFrameRequested += RequestFrame;

        // Seed the cursor so crosshair, magnifier and snap highlight are in the very first frame.
        if (!session.Automated) session.PointerMoved(NativeCursor.GetPosition());

        foreach (var w in alreadyShown ? [] : _windows)
        {
            Dwm.Cloak(w.Hwnd, true);
            // Never activate on Show: activating four windows one after another costs a round trip each. The window on
            // the cursor's monitor is activated once, after the overlay is on screen (interactive captures only).
            w.ShowActivated = false;
            w.Show();
            if (_warmingUp) continue;
            w.EnsureExactBounds();
            w.EnsureDpi(session.Monitors);
            w.RaiseToTop();
        }
        long t2 = Timing.Now;

        Log.Info($"overlay begin: slices {Timing.Ms(t0, t1):F2} ms, show {Timing.Ms(t1, t2):F2} ms, windows={_windows.Count}{(_warmingUp ? " (warm-up)" : "")}");
    }

    /// <summary>
    /// Shows the overlay windows DWM-cloaked and still empty while the capture threads run: the Show, the exact
    /// bounds and the DPI bounce leave the hotkey -> overlay critical path. DWM does not compose cloaked windows, so
    /// nothing becomes visible and nothing reaches the captured frame (the self-test checks the frame). <see cref="Begin"/>
    /// then only attaches the frozen slices and uncloaks after the first frame.
    /// </summary>
    public void ShowCloaked(IReadOnlyList<MonitorInfo> monitors)
    {
        EnsureWindows(monitors);
        _parkGeneration++; // cancel a pending park-hide
        var parts = new List<string>(_windows.Count);
        foreach (var w in _windows)
        {
            long t0 = Timing.Now;
            w.Unpark();
            Dwm.Cloak(w.Hwnd, true);
            w.ShowActivated = false;
            if (!w.IsVisible) w.Show();
            long t1 = Timing.Now;
            w.EnsureExactBounds();
            w.EnsureDpi(monitors);
            w.RaiseToTop();
            parts.Add($"{w.Monitor.ShortName} show {Timing.Ms(t0, t1):F1} + bounds/dpi {Timing.Ms(t1, Timing.Now):F1}");
        }
        _shownCloaked = true;
        Log.Info("overlays shown cloaked: " + string.Join(", ", parts));
    }

    /// <summary>The capture failed after <see cref="ShowCloaked"/>: park the (still cloaked) windows again.</summary>
    public void AbortShown()
    {
        if (!_shownCloaked || Active != null) return;
        _shownCloaked = false;
        int gen = ++_parkGeneration;
        foreach (var w in _windows) w.Park();
        _ = MoveOffScreenAfterParkedFrameAsync(gen);
    }

    /// <summary>One monitor's part of the frame as an opaque Avalonia bitmap (Avalonia copies the pixels). Thread-safe.</summary>
    public static unsafe Bitmap CreateSlice(PixelBuffer px, PxRect frameBounds, PxRect monitorBounds)
    {
        var r = monitorBounds.Intersect(frameBounds).Offset(-frameBounds.X, -frameBounds.Y);
        var start = px.Address + (nint)((long)r.Y * px.Stride + (long)r.X * 4);
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, start, new PixelSize(r.Width, r.Height), new Vector(96, 96), px.Stride);
    }

    /// <summary>
    /// One complete cloaked overlay cycle at startup (nothing becomes visible), so window surfaces, the render
    /// path (frozen-frame draw, dimming, crosshair, magnifier, readout text), shaders, fonts and the JIT are hot
    /// before the first real hotkey. It runs on small (<see cref="WarmupWindowSize"/>) windows with 1x1 slices: the
    /// spike warmed up at full size, which committed ~250 MB of swap chains that parking then had to release, and left idle commit bimodal
    /// (FRICTION P1-15). Every later capture grows the windows from parked size anyway.
    /// </summary>
    public async Task WarmupAsync(IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        long t0 = Timing.Now;
        var origin = MonitorLayout.Primary(monitors).Bounds.Position;
        var pixels = PixelBuffer.Allocate(new PxSize(1, 1), clear: false);
        pixels.SetPixel(0, 0, 0xFF000000u);
        pixels.IsOpaque = true;
        using var frame = new CapturedFrame(pixels, new PxRect(origin, new PxSize(1, 1)), monitors, "warm-up");
        var tinySlices = monitors.ToDictionary(m => m.DeviceName, _ => CreateSlice(pixels, new PxRect(origin, new PxSize(1, 1)), new PxRect(origin, new PxSize(1, 1))));
        var session = new OverlaySession(frame, [], new CaptureRequest("warm-up", t0, Automated: true));
        _warmingUp = true;
        _warmupDone = new TaskCompletionSource();
        try
        {
            Begin(session, App.Theme.FixedAccent, tinySlices);
            // Cursor near each window's top-left so crosshair, magnifier (with its blurred shadow) and the readout
            // pill all land inside the small warm-up window and get drawn.
            foreach (var m in monitors) session.PointerMoved(m.Bounds.Position.Offset(20, 20));
            session.PointerMoved(origin.Offset(20, 20));
            await Task.WhenAny(_warmupDone.Task, Task.Delay(3000));
        }
        finally
        {
            _warmingUp = false;
            End();
            Log.Info($"overlay warm-up (cloaked, nothing visible) took {Timing.Ms(t0, Timing.Now):F1} ms");
        }
    }

    /// <summary>Hides the overlays instantly (cloak) and parks them.</summary>
    public void End()
    {
        var s = Active;
        if (s == null) return;
        s.Changed -= OnSessionChanged;
        s.AnimationFrameRequested -= RequestFrame;
        lock (_cloakGate)
        {
            // Same lock as the render thread's uncloak: once Active is null nothing can uncloak these windows.
            Active = null;
            IsPresented = false;
            foreach (var w in _windows) Dwm.Cloak(w.Hwnd, true);
        }
        // Disappear now (cloak), then park: shrink each window to 16x16 while still "shown" so the compositor
        // renders one tiny frame and releases the full-monitor swap-chain buffers; then move them off-screen. Parking is posted at
        // background priority so the four resizes do not sit on the confirm -> editor path.
        int gen = ++_parkGeneration;
        foreach (var w in _windows)
        {
            Dwm.Cloak(w.Hwnd, true);
            w.Surface.Detach();
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (gen != _parkGeneration || Active != null) return; // a new capture started meanwhile
            foreach (var w in _windows) w.Park();
            _ = MoveOffScreenAfterParkedFrameAsync(gen);
        }, DispatcherPriority.Background);
    }

    private async Task MoveOffScreenAfterParkedFrameAsync(int gen)
    {
        var compositor = _windows.Select(w => Avalonia.Rendering.Composition.ElementComposition.GetElementVisual(w)?.Compositor).FirstOrDefault(c => c != null);
        long t0 = Timing.Now;
        var batches = new List<string>();
        try
        {
            if (compositor != null)
            {
                // Two batches: the resize is applied in one, the tiny frame presented in the next.
                for (int i = 0; i < 2; i++)
                {
                    var rendered = compositor.RequestCompositionBatchCommitAsync().Rendered;
                    batches.Add(await Task.WhenAny(rendered, Task.Delay(500)) == rendered ? "rendered" : "TIMEOUT");
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Best effort: the compositor may be shutting down.
        }
        if (gen != _parkGeneration || Active != null) return; // a new capture started meanwhile
        var sizes = string.Join(" ", _windows.Select(w => $"{w.Monitor.ShortName}:{Dwm.GetClientScreenRect(w.Hwnd).Size}"));
        // Not hidden: a later Show() blocks for ~45 ms while the capture threads' screen BitBlts run (FRICTION P1-29).
        // Parked windows stay shown, cloaked, tiny and far off every monitor, so a capture only moves them back.
        foreach (var w in _windows) w.MoveOffScreen();
        Log.Info($"overlays parked (tiny, cloaked, off-screen) after {Timing.Ms(t0, Timing.Now):F1} ms (batches {string.Join(",", batches)}; client {sizes})");
        Parked?.Invoke();
    }

    public void CloseAll()
    {
        foreach (var w in _windows) w.CloseForReal();
        _windows.Clear();
        _monitorKey = "";
    }

    /// <summary>Asks the render loop for one animation frame (coalesced).</summary>
    public void RequestFrame()
    {
        if (_framePending || Active == null) return;
        var host = _windows.FirstOrDefault(w => w.IsVisible);
        if (host == null) return;
        _framePending = true;
        host.RequestAnimationFrame(ts =>
        {
            _framePending = false;
            if (CollectFrameStats) FrameTimestampsMs.Add(ts.TotalMilliseconds);
            Active?.Tick();
            FrameCallback?.Invoke(ts);
        });
    }

    private void ActivateCursorMonitor(OverlaySession s)
    {
        long t0 = Timing.Now;
        var cursorMon = MonitorLayout.FromPoint(s.Monitors, NativeCursor.GetPosition()) ?? s.Monitors[0];
        var focus = _windows.FirstOrDefault(w => w.Monitor.DeviceName == cursorMon.DeviceName) ?? _windows[0];
        focus.Activate();
        Dwm.ForceForeground(focus.Hwnd);
        focus.Surface.Focus();
        Log.Info($"overlay {focus.Monitor.ShortName} activated in {Timing.Ms(t0, Timing.Now):F1} ms (foreground is ours: {Dwm.Foreground() == focus.Hwnd})");
    }

    private void OnSessionChanged(IReadOnlyList<PxRect> dirty)
    {
        foreach (var w in _windows)
        {
            foreach (var r in dirty)
            {
                if (r.Intersects(w.Monitor.Bounds))
                {
                    w.Surface.InvalidateVisual();
                    break;
                }
            }
        }
    }

    // Render thread.
    private void OnFirstFramePresented(OverlaySurface surface, long ts)
    {
        var s = Active;
        if (s == null) return;
        int n = Interlocked.Increment(ref _presentedCount);
        if (n == 1) _firstPresentedTs = ts;
        if (n != _windows.Count) return;
        _allPresentedTs = ts;
        if (_warmingUp)
        {
            Dispatcher.UIThread.Post(() => _warmupDone?.TrySetResult(), DispatcherPriority.Send);
            return;
        }

        // Every overlay has a rendered frame: uncloak them together right here on the render thread. Cloaking is a
        // DWM attribute, not thread-affine; waiting for the UI thread first cost up to ~10 ms when it was busy
        // (FRICTION P1-28). DwmFlush (wait until DWM has composed the uncloaked windows) runs on a worker so the
        // render loop is not blocked, and "on screen" is still measured when the frame is actually composed.
        var hwnds = _windows.Select(w => w.Hwnd).ToArray();
        lock (_cloakGate)
        {
            if (Active != s) return; // ended on the UI thread meanwhile: stay cloaked
            foreach (var h in hwnds) Dwm.Cloak(h, false);
        }
        long tUncloaked = Timing.Now;
        long firstTs = _firstPresentedTs;
        _ = Task.Run(() =>
        {
            Dwm.Flush();
            long visible = Timing.Now;
            Dispatcher.UIThread.Post(() =>
            {
                double rendered = Timing.Ms(s.Request.TriggerTimestamp, ts);
                double first = Timing.Ms(s.Request.TriggerTimestamp, firstTs);
                double all = Timing.Ms(s.Request.TriggerTimestamp, visible);
                Log.Info($"overlay presented: first frame rendered {first:F2} ms, all {hwnds.Length} rendered {rendered:F2} ms, uncloaked + DwmFlush (on screen) {all:F2} ms after {s.Request.Trigger} " +
                         $"(uncloak {Timing.Ms(ts, tUncloaked):F2} ms, DwmFlush {Timing.Ms(tUncloaked, visible):F2} ms)");
                if (Active != s) return; // cancelled meanwhile
                IsPresented = true;
                OverlayPresented?.Invoke(rendered, all);
                if (!s.Automated) ActivateCursorMonitor(s); // keyboard focus for arrows / Enter / Esc; never in automated runs
            }, DispatcherPriority.Send);
        });
    }
}
