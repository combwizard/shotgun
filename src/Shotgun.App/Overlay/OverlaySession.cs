using Shotgun.Core.Capture;
using Shotgun.Core.Geometry;

namespace Shotgun.App.Overlay;

/// <summary>
/// State of one region selection: the frozen frame, the snap candidates, the cursor, the drag, typed size, pick-time
/// zoom and the animated snap highlight. Everything is physical (virtual-screen) pixels; overlay windows only read it
/// and convert to logical units when they render. Ported from the spike; snap rules now live in Core
/// (<see cref="SnapGeometry"/>).
/// </summary>
internal sealed class OverlaySession
{
    public const double SnapAnimationMs = 120;
    private const int DragThreshold = 3;

    // Snap highlight animation (double precision, rounded at render time).
    private double _fromX, _fromY, _fromW, _fromH, _toX, _toY, _toW, _toH, _curX, _curY, _curW, _curH;
    private long _animStart;
    private bool _hasSnapHighlight;
    private PxPoint _down;
    private bool _snapEnabled = true;
    private OverlayViewZoom _zoom = OverlayViewZoom.Identity;
    private readonly RegionSizeInput _sizeInput = new();

    public OverlaySession(CapturedFrame frame, IReadOnlyList<SnapCandidate> windows, CaptureRequest request)
    {
        Frame = frame;
        Monitors = frame.Monitors;
        Windows = windows;
        Request = request;
    }

    public CapturedFrame Frame { get; }
    public IReadOnlyList<MonitorInfo> Monitors { get; }
    public IReadOnlyList<SnapCandidate> Windows { get; }
    public CaptureRequest Request { get; }

    /// <summary>Driven by the in-process harness: real pointer and keyboard input are ignored, nothing global is touched.</summary>
    public bool Automated => Request.Automated;

    public PxPoint Cursor { get; private set; }
    public bool HasCursor { get; private set; }
    public bool IsMouseDown { get; private set; }
    public bool IsDragging { get; private set; }
    public PxRect DragRect { get; private set; }

    /// <summary>What a click (or Enter) would take right now: the snapped window, or the monitor over the desktop.</summary>
    public PxRect? SnapTarget { get; private set; }

    /// <summary>The window behind <see cref="SnapTarget"/>, null for a monitor rect.</summary>
    public SnapCandidate? SnapWindow { get; private set; }

    public bool IsFinished { get; private set; }

    /// <summary>When the selection was confirmed (origin of confirm -> editor latency).</summary>
    public long ConfirmedTimestamp { get; private set; }
    public bool IsAnimating { get; private set; }

    /// <summary>Typed <c>W×H</c> buffer while picking (empty when unused).</summary>
    public RegionSizeInput SizeInput => _sizeInput;

    /// <summary>True when both sides of the typed size parse and a fixed-size highlight follows the cursor.</summary>
    public bool HasFixedSize => _sizeInput.ParsedSize is not null;

    /// <summary>Pick-time view zoom (1 / 2 / 4 / 8). Identity once a region is confirmed or picking ends.</summary>
    public OverlayViewZoom Zoom => _zoom;

    public event Action<PxRect>? Confirmed;
    public event Action? Cancelled;

    /// <summary>Raised with the physical regions that changed so only the affected overlays repaint.</summary>
    public event Action<IReadOnlyList<PxRect>>? Changed;

    /// <summary>Raised when the session needs another animation frame.</summary>
    public event Action? AnimationFrameRequested;

    /// <summary>The rectangle shown un-dimmed right now (integer physical pixels), if any.</summary>
    public PxRect? Highlight
    {
        get
        {
            if (IsDragging) return DragRect;
            if (HasFixedSize && HasCursor && _sizeInput.ParsedSize is { } size)
                return RegionSizeInput.PlaceAtCursor(Cursor, size, ZoomClampBounds());
            if (!_hasSnapHighlight) return null;
            int x0 = (int)Math.Round(_curX), y0 = (int)Math.Round(_curY);
            int x1 = (int)Math.Round(_curX + _curW), y1 = (int)Math.Round(_curY + _curH);
            return new PxRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
        }
    }

    /// <summary>
    /// Hover snapping and the snap highlight (on by default). The on-screen editor turns it off while a region exists:
    /// the session then only tracks the cursor for the crosshair and magnifier (V1.md 1.4.1). Typed fixed-size also
    /// suppresses snap until cleared.
    /// </summary>
    public bool SnapEnabled
    {
        get => _snapEnabled && !HasFixedSize;
        set
        {
            if (_snapEnabled == value) return;
            var before = Snapshot();
            _snapEnabled = value;
            if (!value)
            {
                ClearSnapHighlight();
            }
            else if (HasCursor && !HasFixedSize)
            {
                UpdateSnapTarget(Cursor);
            }
            RaiseChanged(before);
        }
    }

    /// <summary>
    /// Back to choosing (on-screen editor: a region was taken over by the editor, or cleared again). The frozen frame,
    /// the snap candidates and the cursor stay; a press, a drag, typed size, zoom and the finished state do not.
    /// </summary>
    public void Reset()
    {
        var before = Snapshot();
        IsFinished = false;
        IsMouseDown = false;
        IsDragging = false;
        DragRect = PxRect.Empty;
        _sizeInput.Clear();
        SetZoomIdentity(raise: false);
        if (_snapEnabled && HasCursor) UpdateSnapTarget(Cursor);
        RaiseChanged(before);
    }

    /// <summary>The cursor left the overlays (it is over the toolbar): no crosshair or magnifier until it is back.</summary>
    public void PointerLeft()
    {
        if (!HasCursor || IsMouseDown) return;
        var before = Snapshot();
        HasCursor = false;
        RaiseChanged(before);
    }

    public void PointerMoved(PxPoint p)
    {
        if (IsFinished) return;
        var before = Snapshot();
        // While zoomed, keep the image cursor on the zoomed monitor (a drag cannot span another display).
        if (!_zoom.IsIdentity) p = _zoom.Monitor.Clamp(p);
        Cursor = p;
        HasCursor = true;
        if (!SnapEnabled && !IsMouseDown && !HasFixedSize)
        {
            RaiseChanged(before);
            return;
        }
        if (IsMouseDown)
        {
            if (!IsDragging && (Math.Abs(p.X - _down.X) > DragThreshold || Math.Abs(p.Y - _down.Y) > DragThreshold)) IsDragging = true;
            if (IsDragging)
            {
                var bounds = ZoomClampBounds();
                DragRect = PxRect.FromCorners(_down, p).Intersect(bounds);
            }
        }
        else if (!HasFixedSize)
        {
            UpdateSnapTarget(p);
        }
        else
        {
            ClearSnapHighlight();
        }
        RaiseChanged(before);
    }

    public void PointerPressed(PxPoint p)
    {
        if (IsFinished) return;
        if (!_zoom.IsIdentity) p = _zoom.Monitor.Clamp(p);
        Cursor = p;
        HasCursor = true;
        if (HasFixedSize && Highlight is { } fixedRect)
        {
            // Click confirms the typed size immediately (no drag needed).
            Confirm(fixedRect);
            return;
        }
        IsMouseDown = true;
        IsDragging = false;
        _down = p;
    }

    public void PointerReleased(PxPoint p)
    {
        if (IsFinished || !IsMouseDown) return;
        if (!_zoom.IsIdentity) p = _zoom.Monitor.Clamp(p);
        IsMouseDown = false;
        if (IsDragging)
        {
            var r = PxRect.FromCorners(_down, p).Intersect(ZoomClampBounds());
            IsDragging = false;
            if (r.Width >= 2 && r.Height >= 2)
            {
                Confirm(r);
                return;
            }
            RaiseChanged(Snapshot());
            return;
        }
        // Click without drag: take the snapped window (or the monitor over the desktop).
        UpdateSnapTarget(p);
        ConfirmSnapTarget();
    }

    /// <summary>
    /// Arrow-key precision: moves the cursor by (dx, dy) image pixels, clamped to the frame (or the zoomed monitor).
    /// Returns the new image position (the window projects it to screen for interactive sessions).
    /// </summary>
    public PxPoint Nudge(int dx, int dy)
    {
        var bounds = ZoomClampBounds();
        var p = bounds.Clamp((HasCursor ? Cursor : bounds.Center).Offset(dx, dy));
        PointerMoved(p);
        return p;
    }

    /// <summary>Enter: confirms the drag, the typed fixed-size rect, or the hovered snap rectangle.</summary>
    public bool ConfirmHovered()
    {
        if (IsFinished) return false;
        if (IsDragging && DragRect.Width >= 2 && DragRect.Height >= 2)
        {
            Confirm(DragRect);
            return true;
        }
        if (HasFixedSize && Highlight is { } fixedRect)
        {
            Confirm(fixedRect);
            return true;
        }
        return ConfirmSnapTarget();
    }

    /// <summary>
    /// Digits / separators for typed size while picking. Returns true when the buffer changed.
    /// </summary>
    public bool HandleTextInput(string text)
    {
        if (IsFinished || IsDragging || IsMouseDown) return false;
        ArgumentNullException.ThrowIfNull(text);
        var before = Snapshot();
        bool any = false;
        foreach (char c in text)
        {
            if (_sizeInput.TryAppend(c)) any = true;
        }
        if (!any) return false;
        AfterSizeInputChanged(before);
        return true;
    }

    /// <summary>Backspace on the typed-size buffer. Returns true when handled.</summary>
    public bool HandleBackspace()
    {
        if (IsFinished || _sizeInput.IsEmpty) return false;
        var before = Snapshot();
        if (!_sizeInput.Backspace()) return false;
        AfterSizeInputChanged(before);
        return true;
    }

    /// <summary>
    /// Esc while picking: clear typed size / fixed-size first (back to snap); return false so the caller cancels
    /// the capture when there was nothing to clear. Same stacking as cancel-a-drag.
    /// </summary>
    public bool HandleEscapeClear()
    {
        if (IsFinished) return false;
        if (IsDragging || IsMouseDown)
        {
            var before = Snapshot();
            IsMouseDown = false;
            IsDragging = false;
            DragRect = PxRect.Empty;
            if (_snapEnabled && HasCursor) UpdateSnapTarget(Cursor);
            RaiseChanged(before);
            return true;
        }
        if (!_sizeInput.IsEmpty)
        {
            var before = Snapshot();
            _sizeInput.Clear();
            AfterSizeInputChanged(before);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Sets pick-time zoom around the current cursor (or the monitor centre). Factor 1 clears zoom. The image pixel
    /// under the pointer stays put. Returns true when the factor changed.
    /// </summary>
    public bool SetZoom(int factor)
    {
        if (IsFinished) return false;
        factor = OverlayViewZoom.NormalizeFactor(factor);
        if (factor == _zoom.Factor && (factor == 1) == _zoom.IsIdentity) return false;
        var before = Snapshot();
        if (factor == 1)
        {
            SetZoomIdentity(raise: false);
        }
        else
        {
            var mon = MonitorLayout.FromPoint(Monitors, HasCursor ? Cursor : Frame.Bounds.Center)
                ?? MonitorLayout.Nearest(Monitors, HasCursor ? Cursor : Frame.Bounds.Center);
            var anchor = mon.Bounds.Clamp(HasCursor ? Cursor : mon.Bounds.Center);
            _zoom = OverlayViewZoom.AroundCursor(factor, anchor, mon.Bounds);
            // Keep the image cursor on the anchor (Unproject of the old screen point equals the anchor).
            Cursor = anchor;
            HasCursor = true;
        }
        if (IsDragging) DragRect = PxRect.FromCorners(_down, Cursor).Intersect(ZoomClampBounds());
        RaiseChanged(before);
        return true;
    }

    /// <summary>Wheel while picking: step 1→2→4→8 (Shift jumps to 8 or 1). <paramref name="deltaSign"/> is +1 or -1.</summary>
    public bool HandleWheel(int deltaSign, bool shift)
    {
        if (IsFinished) return false;
        int next = OverlayViewZoom.StepFactor(_zoom.IsIdentity ? 1 : _zoom.Factor, deltaSign, shift);
        return SetZoom(next);
    }

    /// <summary>Forces zoom back to 1× (a region now exists, or the capture ended).</summary>
    public void ResetZoom()
    {
        if (_zoom.IsIdentity) return;
        var before = Snapshot();
        SetZoomIdentity(raise: false);
        RaiseChanged(before);
    }

    private bool ConfirmSnapTarget()
    {
        if (SnapTarget is not { } t) return false;
        var r = t.Intersect(Frame.Bounds);
        if (r.IsEmpty) return false;
        Confirm(r);
        return true;
    }

    /// <summary>Confirms a rectangle directly (also the harness entry point).</summary>
    public void Confirm(PxRect r)
    {
        if (IsFinished) return;
        IsFinished = true;
        ConfirmedTimestamp = Timing.Now;
        SetZoomIdentity(raise: false);
        Confirmed?.Invoke(r);
    }

    public void Cancel()
    {
        if (IsFinished) return;
        IsFinished = true;
        SetZoomIdentity(raise: false);
        Cancelled?.Invoke();
    }

    /// <summary>Advances the snap animation. Called once per animation frame.</summary>
    public void Tick()
    {
        if (!IsAnimating) return;
        var before = Snapshot();
        double t = Math.Clamp(Timing.Ms(_animStart, Timing.Now) / SnapAnimationMs, 0, 1);
        double e = 1 - Math.Pow(1 - t, 3); // ease-out cubic
        _curX = Lerp(_fromX, _toX, e);
        _curY = Lerp(_fromY, _toY, e);
        _curW = Lerp(_fromW, _toW, e);
        _curH = Lerp(_fromH, _toH, e);
        if (t >= 1) IsAnimating = false;
        RaiseChanged(before);
        if (IsAnimating) AnimationFrameRequested?.Invoke();
    }

    private void AfterSizeInputChanged((PxRect? Highlight, PxPoint Cursor, bool HasCursor, OverlayViewZoom Zoom, string SizeBuffer) before)
    {
        if (HasFixedSize)
        {
            ClearSnapHighlight();
        }
        else if (_snapEnabled && HasCursor)
        {
            UpdateSnapTarget(Cursor);
        }
        RaiseChanged(before);
    }

    private void ClearSnapHighlight()
    {
        _hasSnapHighlight = false;
        IsAnimating = false;
        SnapTarget = null;
        SnapWindow = null;
    }

    private void SetZoomIdentity(bool raise)
    {
        if (_zoom.IsIdentity) return;
        if (raise)
        {
            var before = Snapshot();
            _zoom = OverlayViewZoom.Identity;
            RaiseChanged(before);
        }
        else
        {
            _zoom = OverlayViewZoom.Identity;
        }
    }

    /// <summary>While zoomed, geometry is clamped to the zoomed monitor; otherwise the whole frame.</summary>
    private PxRect ZoomClampBounds() => _zoom.IsIdentity ? Frame.Bounds : _zoom.Monitor.Intersect(Frame.Bounds);

    private void UpdateSnapTarget(PxPoint p)
    {
        if (!SnapEnabled) return;
        var resolved = SnapGeometry.Resolve(Windows, p, Monitors);
        SnapWindow = resolved?.Window;
        var target = resolved?.Rect;
        if (target == SnapTarget && _hasSnapHighlight) return;
        SnapTarget = target;
        if (target is not { } tr)
        {
            ClearSnapHighlight();
            return;
        }
        if (!_hasSnapHighlight)
        {
            // First target: appear in place, no animation from nowhere.
            (_curX, _curY, _curW, _curH) = (tr.X, tr.Y, tr.Width, tr.Height);
            (_fromX, _fromY, _fromW, _fromH) = (_curX, _curY, _curW, _curH);
            (_toX, _toY, _toW, _toH) = (_curX, _curY, _curW, _curH);
            _hasSnapHighlight = true;
            IsAnimating = false;
            return;
        }
        (_fromX, _fromY, _fromW, _fromH) = (_curX, _curY, _curW, _curH);
        (_toX, _toY, _toW, _toH) = (tr.X, tr.Y, tr.Width, tr.Height);
        _animStart = Timing.Now;
        IsAnimating = true;
        AnimationFrameRequested?.Invoke();
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private (PxRect? Highlight, PxPoint Cursor, bool HasCursor, OverlayViewZoom Zoom, string SizeBuffer) Snapshot() =>
        (Highlight, Cursor, HasCursor, _zoom, _sizeInput.Buffer);

    private void RaiseChanged((PxRect? Highlight, PxPoint Cursor, bool HasCursor, OverlayViewZoom Zoom, string SizeBuffer) before)
    {
        var dirty = new List<PxRect>(4);
        // Cursor chrome (crosshair, magnifier, readout) is confined to the cursor's monitor; zoom dirties the whole zoomed monitor.
        if (before.HasCursor) AddMonitorOf(dirty, before.Cursor);
        if (HasCursor) AddMonitorOf(dirty, Cursor);
        if (!before.Zoom.IsIdentity) dirty.Add(before.Zoom.Monitor);
        if (!_zoom.IsIdentity) dirty.Add(_zoom.Monitor);
        if (before.Highlight is { } h0) dirty.Add(h0.Inflate(2));
        if (Highlight is { } h1) dirty.Add(h1.Inflate(2));
        if (dirty.Count > 0) Changed?.Invoke(dirty);
    }

    private void AddMonitorOf(List<PxRect> dirty, PxPoint p)
    {
        var m = MonitorLayout.FromPoint(Monitors, p);
        if (m != null) dirty.Add(m.Bounds);
    }
}
