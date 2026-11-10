using Shotgun.Core.Capture;
using Shotgun.Core.Geometry;

namespace Shotgun.App.Overlay;

/// <summary>
/// State of one region selection: the frozen frame, the snap candidates, the cursor, the drag and the animated
/// snap highlight. Everything is physical (virtual-screen) pixels; overlay windows only read it and convert to
/// logical units when they render. Ported from the spike; snap rules now live in Core (<see cref="SnapGeometry"/>).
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
            if (!_hasSnapHighlight) return null;
            int x0 = (int)Math.Round(_curX), y0 = (int)Math.Round(_curY);
            int x1 = (int)Math.Round(_curX + _curW), y1 = (int)Math.Round(_curY + _curH);
            return new PxRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
        }
    }

    /// <summary>
    /// Hover snapping and the snap highlight (on by default). The on-screen editor turns it off while a region exists:
    /// the session then only tracks the cursor for the crosshair and magnifier (V1.md 1.4.1).
    /// </summary>
    public bool SnapEnabled
    {
        get => _snapEnabled;
        set
        {
            if (_snapEnabled == value) return;
            var before = Snapshot();
            _snapEnabled = value;
            if (!value)
            {
                _hasSnapHighlight = false;
                IsAnimating = false;
                SnapTarget = null;
                SnapWindow = null;
            }
            else if (HasCursor)
            {
                UpdateSnapTarget(Cursor);
            }
            RaiseChanged(before);
        }
    }

    private bool _snapEnabled = true;

    /// <summary>
    /// Back to choosing (on-screen editor: a region was taken over by the editor, or cleared again). The frozen frame,
    /// the snap candidates and the cursor stay; a press, a drag and the finished state do not.
    /// </summary>
    public void Reset()
    {
        var before = Snapshot();
        IsFinished = false;
        IsMouseDown = false;
        IsDragging = false;
        DragRect = PxRect.Empty;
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
        Cursor = p;
        HasCursor = true;
        if (!_snapEnabled && !IsMouseDown)
        {
            RaiseChanged(before);
            return;
        }
        if (IsMouseDown)
        {
            if (!IsDragging && (Math.Abs(p.X - _down.X) > DragThreshold || Math.Abs(p.Y - _down.Y) > DragThreshold)) IsDragging = true;
            if (IsDragging) DragRect = PxRect.FromCorners(_down, p).Intersect(Frame.Bounds);
        }
        else
        {
            UpdateSnapTarget(p);
        }
        RaiseChanged(before);
    }

    public void PointerPressed(PxPoint p)
    {
        if (IsFinished) return;
        Cursor = p;
        HasCursor = true;
        IsMouseDown = true;
        IsDragging = false;
        _down = p;
    }

    public void PointerReleased(PxPoint p)
    {
        if (IsFinished || !IsMouseDown) return;
        IsMouseDown = false;
        if (IsDragging)
        {
            var r = PxRect.FromCorners(_down, p).Intersect(Frame.Bounds);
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
    /// Arrow-key precision: moves the cursor by (dx, dy) physical pixels, clamped to the frame. Returns the new
    /// position (the window moves the real cursor there for interactive sessions).
    /// </summary>
    public PxPoint Nudge(int dx, int dy)
    {
        var p = Frame.Bounds.Clamp((HasCursor ? Cursor : Frame.Bounds.Center).Offset(dx, dy));
        PointerMoved(p);
        return p;
    }

    /// <summary>Enter: confirms the drag in progress, else the hovered snap rectangle.</summary>
    public bool ConfirmHovered()
    {
        if (IsFinished) return false;
        if (IsDragging && DragRect.Width >= 2 && DragRect.Height >= 2)
        {
            Confirm(DragRect);
            return true;
        }
        return ConfirmSnapTarget();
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
        Confirmed?.Invoke(r);
    }

    public void Cancel()
    {
        if (IsFinished) return;
        IsFinished = true;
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

    private void UpdateSnapTarget(PxPoint p)
    {
        if (!_snapEnabled) return;
        var resolved = SnapGeometry.Resolve(Windows, p, Monitors);
        SnapWindow = resolved?.Window;
        var target = resolved?.Rect;
        if (target == SnapTarget && _hasSnapHighlight) return;
        SnapTarget = target;
        if (target is not { } tr)
        {
            _hasSnapHighlight = false;
            IsAnimating = false;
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

    private (PxRect? Highlight, PxPoint Cursor, bool HasCursor) Snapshot() => (Highlight, Cursor, HasCursor);

    private void RaiseChanged((PxRect? Highlight, PxPoint Cursor, bool HasCursor) before)
    {
        var dirty = new List<PxRect>(4);
        // Cursor chrome (crosshair, magnifier, readout) is confined to the cursor's monitor.
        if (before.HasCursor) AddMonitorOf(dirty, before.Cursor);
        if (HasCursor) AddMonitorOf(dirty, Cursor);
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
