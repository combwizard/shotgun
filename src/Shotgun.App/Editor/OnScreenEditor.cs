using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Shotgun.App.Output;
using Shotgun.App.Overlay;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Editor;

/// <summary>
/// Annotating on the screen (V1.md 1.4.1), ShareX style: the frozen overlay is the editor. The capture source leaves
/// the overlay up and hands over the whole frozen frame (<see cref="CaptureResult.IsWholeFrame"/>); this host puts the
/// editor's toolbar on the overlay as soon as it is on screen, on the monitor the cursor is on, and runs the same
/// <see cref="EditorController"/>, tools, renderer and key map as the editor window over a whole-frame
/// <see cref="EditorSession"/> (sparse canvas). Annotations can be drawn anywhere on the frozen screen; the region is
/// the document's crop, picked with the Region tool (the Crop tool, which is the default here): while there is none
/// the overlay's own drag and window snap pick it, as without the editor; afterwards the crop tool's handles adjust it,
/// and it is undoable like any edit. Outside the region everything is dimmed, annotations included: what is not
/// dimmed is what is exported. The overlays draw the frozen slice plus the renderer's tiles, so the region shows the
/// exported pixels (WYSIWYG).
///
/// Enter / Done delivers to every enabled destination and closes; Ctrl+C / Ctrl+S deliver to one and close too (an
/// overlay cannot stay over the desktop). Esc and right-click close at once without annotations and ask once, inline
/// in the toolbar, with them. A capture trigger while open follows the editor window's rule (V1.md 1.4).
/// </summary>
internal sealed class OnScreenEditor : IEditorHost, IEditorKeyHost
{
    private readonly OverlayManager _overlays;
    private readonly Func<EditorWindow> _editorWindow;
    private readonly EditorToolRegistry _tools;
    private readonly ITextMeasurer _text;
    private readonly Func<Color> _accent;
    private readonly Func<(string Color, StrokeSize Stroke)> _loadStyle;
    private readonly Action<string, StrokeSize> _saveStyle;
    private readonly Func<(bool Copy, bool Save)> _outputs;
    private readonly Action<bool>? _holdEscape;
    private readonly DispatcherTimer _caretTimer;
    private bool _toolbarWired;

    // Per session.
    private EditorSession? _session;
    private EditorController? _controller;
    private OverlaySession? _overlay;
    private TaskCompletionSource<EditorOutcome>? _done;
    private PxRect _full;
    private ToolbarPlacement? _placement;
    private PxPoint _lastCursor;
    private bool _buttonHeld;
    private bool _interactive;
    private bool _toolbarShown;
    private bool _escHeld;
    private Action? _proceedAfterDiscard;
    private PxRect _lastChrome;
    private readonly List<Task> _pending = [];

    /// <param name="holdEscape">Interactive sessions hold the temporary global Esc hotkey while the overlay is up (as the
    /// overlay does while selecting), except while text is typed, so Esc reaches the IME and the text tool.</param>
    public OnScreenEditor(OverlayManager overlays, Func<EditorWindow> editorWindow, EditorToolRegistry tools, ITextMeasurer text, Func<Color> accent,
        Func<(string, StrokeSize)> loadStyle, Action<string, StrokeSize> saveStyle, Func<(bool Copy, bool Save)> outputs, Action<bool>? holdEscape)
    {
        _overlays = overlays;
        _editorWindow = editorWindow;
        _tools = tools;
        _text = text;
        _accent = accent;
        _loadStyle = loadStyle;
        _saveStyle = saveStyle;
        _outputs = outputs;
        _holdEscape = holdEscape;
        _caretTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _caretTimer.Tick += (_, _) =>
        {
            CaretOn = !CaretOn;
            if (_controller is { TextEdit: not null } c) InvalidateVirtual(ToVirtual(EditorChrome.TextBox(c)).Inflate(8));
        };
    }

    public bool IsOpen => _session != null;

    public EditorSession? Session => _session;

    public EditorController? Controller => _controller;

    public OverlaySession? Overlay => _overlay;

    /// <summary>The shared toolbar (the editor window's; the two hosts never run at the same time).</summary>
    public EditorToolbar Toolbar => _editorWindow().Toolbar;

    public nint ToolbarHwnd => _editorWindow().ToolbarHwnd;

    /// <summary>Virtual-screen position of frozen-frame pixel (0, 0): image coordinates + Origin = screen pixels.</summary>
    public PxPoint Origin { get; private set; }

    /// <summary>The toolbar's monitor, spot and frame rectangle (null until it is shown).</summary>
    public ToolbarPlacement? Placement => _placement;

    /// <summary>The caret blinks: the overlays draw it only while this is on.</summary>
    public bool CaretOn { get; private set; } = true;

    /// <summary>Hotkey to toolbar on screen (ms) for the current session, once it is visible.</summary>
    public double? ToolbarVisibleMs { get; private set; }

    /// <summary>The last region picked: from the confirm to the frame that shows it with the Region tool's handles (ms).</summary>
    public double? RegionShownMs { get; private set; }

    /// <summary>Raised once per session when the toolbar is on screen, with hotkey to visible in ms.</summary>
    public event Action<double>? ToolbarShown;

    /// <summary>Raised when a region is picked and shown on screen, with confirm to shown in ms.</summary>
    public event Action<double>? RegionShown;

    /// <summary>Raised when a session starts (after the toolbar is wired, before it is shown).</summary>
    public event Action<OnScreenEditor>? SessionStarted;

    public IEditorTool RegionTool => _tools.Tools.First(t => t.ShowsCropFrame);

    private bool IsRegionTool => _controller?.ActiveTool.ShowsCropFrame == true;

    /// <summary>A region exists (shown: a gesture may be changing it right now).</summary>
    public bool HasRegion => _controller != null && _controller.Displayed.Crop != _full;

    /// <summary>The committed region in virtual-screen pixels, or null.</summary>
    public PxRect? Region => _controller is { } c && c.Document.Crop != _full ? c.Document.Crop.Offset(Origin.X, Origin.Y) : null;

    /// <summary>No region yet and the Region tool is active: the overlay's own drag and window snap pick one.</summary>
    public bool IsPicking => IsRegionTool && !HasRegion;

    /// <summary>What the overlays leave undimmed (virtual px): the region, or while picking the snap / drag highlight.</summary>
    public PxRect? ShownRegion
    {
        get
        {
            if (_controller is not { } c) return null;
            if (c.Displayed.Crop != _full) return c.Displayed.Crop.Offset(Origin.X, Origin.Y);
            return IsRegionTool ? _overlay?.Highlight : null;
        }
    }

    /// <summary>
    /// Whether the overlays dim what lies outside <see cref="ShownRegion"/>. While picking a region they do (today's
    /// capture look); once a region exists they do (what is not dimmed is what is exported). Annotating before any
    /// region exists shows the frozen screen undimmed: there is nothing to tell apart yet, and dimming it all would
    /// hide the annotations being drawn.
    /// </summary>
    public bool DimsOutsideRegion => IsRegionTool || HasRegion;

    public bool ShowsRegionHandles => IsRegionTool && HasRegion;

    public bool ShowsCrosshair => IsRegionTool;

    public bool IsPromptShown => _session != null && Toolbar.IsPromptShown;

    /// <summary>The question showing was asked by a capture trigger (a second trigger or Discard starts that capture).</summary>
    public bool IsPromptForCapture => IsPromptShown && _proceedAfterDiscard != null;

    // ------------------------------------------------------------------ session

    public async Task<EditorOutcome> EditAsync(EditorSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!session.Capture.IsWholeFrame) throw new ArgumentException("the on-screen editor needs the whole frozen frame (CaptureRequest.RegionInEditor)", nameof(session));
        var overlay = _overlays.Active ?? throw new InvalidOperationException("the overlay is not up: the capture source must leave it for the on-screen editor");
        var done = new TaskCompletionSource<EditorOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        Open(session, overlay, done);
        await using var reg = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (_session == session) EndSession(EditorOutcome.Closed);
        }));
        var outcome = await done.Task;
        await Task.WhenAll(_pending.ToArray());
        return outcome;
    }

    private void Open(EditorSession session, OverlaySession overlay, TaskCompletionSource<EditorOutcome> done)
    {
        long t0 = Timing.Now;
        _session = session;
        _overlay = overlay;
        _done = done;
        Origin = session.Capture.Selection.TopLeft;
        _full = new PxRect(PxPoint.Origin, session.ImageSize);
        _interactive = !session.Capture.Request.Automated;
        _placement = null;
        _toolbarShown = false;
        _buttonHeld = false;
        _proceedAfterDiscard = null;
        _lastChrome = PxRect.Empty;
        ToolbarVisibleMs = null;
        RegionShownMs = null;
        _lastCursor = overlay.HasCursor ? overlay.Cursor : MonitorLayout.Primary(session.Capture.Monitors).Bounds.Center;

        session.ShowState(session.Document); // a sparse canvas: nothing to render yet
        var (color, stroke) = _loadStyle();
        var c = new EditorController(session, _tools, _text, () => Argb.FromRgb(_accent().R, _accent().G, _accent().B), color, stroke);
        c.SelectTool(RegionTool);
        c.CanvasChanged += OnCanvasChanged;
        c.ChromeChanged += OnChromeChanged;
        c.StateChanged += OnStateChanged;
        c.StyleChanged += _saveStyle;
        c.CursorChanged += OnCursorChanged;
        c.TextEditChanged += OnTextEditChanged;
        _controller = c;

        overlay.SnapEnabled = true;
        overlay.Confirmed += OnRegionPicked;
        overlay.Cancelled += OnOverlayCancelled;
        foreach (var w in _overlays.Windows) w.Surface.AttachEditor(this);
        if (_interactive && _holdEscape != null)
        {
            _holdEscape(true);
            _escHeld = true;
        }
        WireToolbar();
        SessionStarted?.Invoke(this);
        if (_overlays.IsPresented) ShowToolbar();
        else _overlays.OverlayPresented += OnOverlayPresented;
        Log.Info($"on-screen editor open: frame {session.Capture.Selection}, {session.Capture.Monitors.Count} monitors, set up in {Timing.Ms(t0, Timing.Now):F1} ms; tool {c.ActiveTool.Id} (Region)");
    }

    private void OnOverlayPresented(double rendered, double visible)
    {
        _overlays.OverlayPresented -= OnOverlayPresented;
        if (_session != null) ShowToolbar();
    }

    private void OnOverlayCancelled()
    {
        // Everything that cancels routes through the editor first (keys, right-click, Alt+F4); this is the fallback.
        if (_session != null) EndSession(EditorOutcome.Closed);
    }

    /// <summary>Hides the toolbar, detaches from the overlays and ends them, and completes <see cref="EditAsync"/>.</summary>
    public void EndSession(EditorOutcome outcome)
    {
        var session = _session;
        if (session == null) return;
        _session = null;
        _overlays.OverlayPresented -= OnOverlayPresented;
        if (_controller is { } c)
        {
            c.CanvasChanged -= OnCanvasChanged;
            c.ChromeChanged -= OnChromeChanged;
            c.StateChanged -= OnStateChanged;
            c.StyleChanged -= _saveStyle;
            c.CursorChanged -= OnCursorChanged;
            c.TextEditChanged -= OnTextEditChanged;
        }
        _caretTimer.Stop();
        if (_overlay is { } o)
        {
            o.Confirmed -= OnRegionPicked;
            o.Cancelled -= OnOverlayCancelled;
        }
        foreach (var w in _overlays.Windows) w.Surface.DetachEditor();
        ParkToolbar();
        if (_escHeld)
        {
            _holdEscape?.Invoke(false);
            _escHeld = false;
        }
        _overlays.End();
        _controller = null;
        _overlay = null;
        _proceedAfterDiscard = null;
        Log.Info($"on-screen editor closed: {outcome}");
        _done?.TrySetResult(outcome);
    }

    // ------------------------------------------------------------------ toolbar

    private void WireToolbar()
    {
        if (_toolbarWired) return;
        _toolbarWired = true;
        var tb = Toolbar;
        tb.CommandInvoked += cmd =>
        {
            if (_session != null) _ = ExecuteAsync(cmd);
        };
        tb.ToolPicked += t => With(c => c.SelectTool(t));
        tb.ColorPicked += k => With(c => c.SetColor(k));
        tb.StrokePicked += s => With(c => c.SetStroke(s));
        tb.UndoRequested += () => With(c => c.Undo());
        tb.RedoRequested += () => With(c => c.Redo());
        tb.PromptKeep += () =>
        {
            if (_session != null) HidePrompt();
        };
        tb.PromptDiscard += () =>
        {
            if (_session != null) Discard();
        };
        tb.KeyForwarded += e =>
        {
            if (!e.Handled && _session != null && _interactive && HandleKey(e.Key, e.KeyModifiers)) e.Handled = true;
        };
        tb.TextForwarded += e =>
        {
            if (!e.Handled && _session != null && _interactive && e.Text is { } t && HandleTextInput(t)) e.Handled = true;
        };
        // A layout change (compact rows, the prompt row) or a DPI change after moving to another monitor resizes it.
        tb.SizeChanged += (_, _) =>
        {
            if (_session != null && _toolbarShown) Place(_lastCursor, _buttonHeld, force: true);
        };
        // On a monitor with another DPI its DIP size stays the same (no SizeChanged) but its pixel size changes after
        // WM_DPICHANGED: placed again once Avalonia has applied the new scaling and size.
        tb.ScalingChanged += (_, _) => PlaceAgainSoon();
        tb.Resized += (_, _) => PlaceAgainSoon();
    }

    private void PlaceAgainSoon()
    {
        if (_session == null || !_toolbarShown) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_session != null && _toolbarShown) Place(_lastCursor, _buttonHeld, force: true);
        }, DispatcherPriority.Background);
    }

    /// <summary>Toolbar tool button, swatch, stroke, undo / redo (also the harness entry points).</summary>
    public void PickTool(IEditorTool tool) => With(c => c.SelectTool(tool));

    public void PickColor(string key) => With(c => c.SetColor(key));

    public void PickStroke(StrokeSize size) => With(c => c.SetStroke(size));

    private void With(Action<EditorController> action)
    {
        if (_controller is not { } c) return;
        HidePrompt();
        action(c);
        RefreshToolbar();
    }

    /// <summary>
    /// Puts the toolbar on the overlay, after the overlays are on screen (so it never delays the freeze): on the cursor's
    /// monitor, owned by that monitor's overlay window at the Win32 level (it stays above it when the overlay is
    /// activated) and topmost.
    /// </summary>
    private void ShowToolbar()
    {
        if (_session is not { } session) return;
        long t0 = Timing.Now;
        var tb = Toolbar;
        tb.SetOnScreen(true, RegionTool);
        RefreshToolbar();
        if (!tb.IsVisible)
        {
            tb.Show(); // normally already shown and parked by the editor window's warm-up
        }
        _toolbarShown = true;
        if (_interactive) _lastCursor = NativeCursor.GetPosition();
        Place(_lastCursor, dragging: false, force: true);
        Dwm.Cloak(ToolbarHwnd, false);
        long trigger = session.Capture.Request.TriggerTimestamp;
        long t1 = Timing.Now;
        _ = Task.Run(() =>
        {
            Dwm.Flush();
            long visible = Timing.Now;
            Dispatcher.UIThread.Post(() =>
            {
                if (_session != session) return;
                ToolbarVisibleMs = Timing.Ms(trigger, visible);
                Log.Info($"on-screen toolbar visible {ToolbarVisibleMs:F1} ms after {session.Capture.Request.Trigger} (placed in {Timing.Ms(t0, t1):F1} ms on {_placement?.Monitor} {_placement?.Spot}, frame {_placement?.Rect})");
                ToolbarShown?.Invoke(ToolbarVisibleMs.Value);
            });
        });
    }

    private void ParkToolbar()
    {
        var tb = Toolbar;
        var editor = _editorWindow();
        tb.HidePrompt();
        tb.SetOnScreen(false, null);
        tb.SetOutputsEnabled(true);
        if (editor.Hwnd != 0 && ToolbarHwnd != 0)
        {
            Dwm.SetOwner(ToolbarHwnd, editor.Hwnd); // back to the editor window (and never left owned by an overlay that a layout change may close)
            Dwm.SetTopmost(ToolbarHwnd, false);
        }
        tb.Park();
        _toolbarShown = false;
        _placement = null;
    }

    /// <summary>Frame size of the toolbar (px) as it would be on a monitor: its DIP size times that monitor's scale.</summary>
    private PxSize ToolbarSizeOn(MonitorInfo m)
    {
        var frame = Dwm.GetFrameBounds(ToolbarHwnd);
        double s = Toolbar.RenderScaling;
        return new PxSize((int)Math.Round(frame.Width / s * m.Scale), (int)Math.Round(frame.Height / s * m.Scale));
    }

    /// <summary>Moves the toolbar where <see cref="OnScreenToolbarPlacement"/> says (follows the cursor's monitor, gets out of the way).</summary>
    private void Place(PxPoint cursor, bool dragging, bool force = false)
    {
        if (!_toolbarShown || _session is not { } session || ToolbarHwnd == 0) return;
        var monitors = session.Capture.Monitors;
        // The region, or the one being dragged out; not the hover snap highlight (a preview must not move the toolbar).
        PxRect? region = HasRegion ? ShownRegion : _overlay is { IsDragging: true } o ? o.DragRect : null;
        var next = OnScreenToolbarPlacement.Decide(monitors, _placement, cursor, dragging, ToolbarSizeOn, region);
        bool moved = _placement is not { } prev || prev.Monitor != next.Monitor;
        var mon = monitors.First(m => m.DeviceName == next.Monitor);
        if (moved)
        {
            // One row where it fits the monitor's work area, else two (as under the editor window).
            if (Toolbar.FitTo(mon.WorkArea.Width / mon.Scale)) next = OnScreenToolbarPlacement.Decide(monitors, _placement, cursor, dragging, ToolbarSizeOn, region);
            if (_overlays.Windows.FirstOrDefault(w => w.Monitor.DeviceName == mon.DeviceName) is { } owner) Dwm.SetOwner(ToolbarHwnd, owner.Hwnd);
        }
        if (!force && !moved && _placement == next) return;
        if (_placement is { } before && before.Spot != next.Spot && !moved) Log.Info($"on-screen toolbar: {before.Spot} -> {next.Spot} on {next.Monitor} ({(dragging ? "out of the cursor's way" : "out of the region's way")})");
        _placement = next;
        var frame = Dwm.GetFrameBounds(ToolbarHwnd);
        var win = Dwm.GetWindowRect(ToolbarHwnd);
        double k = mon.Scale / Toolbar.RenderScaling;
        int ox = (int)Math.Round((frame.X - win.X) * k), oy = (int)Math.Round((frame.Y - win.Y) * k);
        int extraW = (int)Math.Round((win.Width - frame.Width) * k), extraH = (int)Math.Round((win.Height - frame.Height) * k);
        var r = next.Rect;
        Dwm.SetBounds(ToolbarHwnd, new PxRect(r.X - ox, r.Y - oy, r.Width + extraW, r.Height + extraH), topmost: true);
    }

    private void RefreshToolbar()
    {
        if (_controller is not { } c) return;
        var tb = Toolbar;
        tb.Refresh(c, 1, _accent());
        var (copy, save) = _outputs();
        tb.SetDoneOutputs(copy, save);
        tb.SetOutputsEnabled(HasRegion);
    }

    // ------------------------------------------------------------------ input (real events and the harness)

    /// <summary>
    /// The one entry point for pointer input on the overlays: real events (physical cursor position) and the harness.
    /// While picking, the overlay session's drag and window snap take it; otherwise the controller gets it in frozen-frame
    /// pixels (1 image pixel = 1 screen pixel; hit tolerances use the DPI of the monitor under the pointer).
    /// </summary>
    public void Pointer(PointerAction action, PxPoint p, ToolModifiers modifiers = ToolModifiers.None, int clickCount = 1)
    {
        if (_controller is not { } c || _overlay is not { } overlay || _session is not { } session) return;
        if (action == PointerAction.Down)
        {
            if (IsPromptShown) HidePrompt();
            _buttonHeld = true;
        }
        _lastCursor = p;
        var mon = MonitorLayout.FromPoint(session.Capture.Monitors, p) ?? MonitorLayout.Nearest(session.Capture.Monitors, p);
        c.ImagePxPerDip = mon.Scale;
        if (IsPicking && !c.IsDragging)
        {
            switch (action)
            {
                case PointerAction.Down:
                    overlay.PointerPressed(p);
                    break;
                case PointerAction.Move:
                    overlay.PointerMoved(p);
                    break;
                case PointerAction.Up:
                    overlay.PointerReleased(p);
                    break;
            }
        }
        else
        {
            if (IsRegionTool) overlay.PointerMoved(p); // crosshair and magnifier follow (no snapping while a region exists)
            if (action == PointerAction.Down && c.ActiveTool.StyleUse != ToolStyleUse.None && c.Document.Annotations.IsEmpty)
            {
                // Annotation sizes follow the DPI of the region's monitor (as in the editor window), or of the monitor
                // where annotating starts; fixed from the first annotation on.
                var at = Region is { } reg ? MonitorLayout.FromPoint(session.Capture.Monitors, reg.Center) ?? mon : mon;
                session.TrySetUnitScale(at.Scale);
            }
            var tp = new ToolPointer(p.X - Origin.X, p.Y - Origin.Y, modifiers, Math.Max(1, clickCount));
            switch (action)
            {
                case PointerAction.Down:
                    c.PointerDown(tp);
                    break;
                case PointerAction.Move:
                    c.PointerMove(tp);
                    break;
                case PointerAction.Up:
                    c.PointerUp(tp);
                    break;
            }
        }
        if (action == PointerAction.Up) _buttonHeld = false;
        Place(p, _buttonHeld);
    }

    /// <summary>Right-click: what Esc does (cancel a drag, close, or ask first with annotations).</summary>
    public void RightClick() => HandleKey(Key.Escape, KeyModifiers.None);

    /// <summary>The cursor left the overlays (onto the toolbar): no crosshair there.</summary>
    public void PointerLeft()
    {
        if (!_buttonHeld) _overlay?.PointerLeft();
    }

    /// <summary>The pointer capture went elsewhere mid-drag: the release never comes, so the gesture is dropped.</summary>
    public void CaptureLost()
    {
        if (!_buttonHeld) return;
        _buttonHeld = false;
        _controller?.CancelGesture();
        if (IsPicking) _overlay?.Reset();
    }

    /// <summary>
    /// Keyboard (the shared <see cref="EditorKeyMap"/>). While picking a region, typed size / nudges / Enter / Esc
    /// run first so digits are not stroke sizes and X is not Pixelate (V1.md 1.3).
    /// </summary>
    public bool HandleKey(Key key, KeyModifiers modifiers)
    {
        if (_controller == null || _overlay is not { } overlay) return false;
        if (IsPicking && !IsPromptShown)
        {
            // Size typing, Backspace, nudges, Enter and Esc-clear before tool letters / stroke 1/2/3.
            if (OverlayWindow.HandlePickingKey(overlay, key, modifiers, interactive: _interactive))
            {
                _lastCursor = overlay.Cursor;
                return true;
            }
            // Digits / size separators are reserved for typed size while picking even when the buffer rejects them
            // (e.g. X with an empty buffer must not switch to Pixelate).
            if (!modifiers.HasFlag(KeyModifiers.Control) && !modifiers.HasFlag(KeyModifiers.Alt)
                && !modifiers.HasFlag(KeyModifiers.Shift)
                && (key is >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.NumPad9 or Key.X or Key.Multiply))
            {
                return true;
            }
            // Esc with nothing to clear: fall through so EditorKeyMap closes (or asks).
        }
        return EditorKeyMap.Handle(this, key, modifiers);
    }

    /// <summary>Typed characters: size input while picking, else the text tool / IME (real input and the harness).</summary>
    public bool HandleTextInput(string text)
    {
        if (_controller == null) return false;
        if (IsPicking && _overlay is { } overlay && overlay.HandleTextInput(text))
        {
            HidePrompt();
            return true;
        }
        if (!_controller.TextInput(text)) return false;
        HidePrompt();
        return true;
    }

    // IEditorKeyHost
    void IEditorKeyHost.DiscardFromPrompt() => EndSession(EditorOutcome.Closed);

    public void HidePrompt()
    {
        _proceedAfterDiscard = null;
        if (_session != null && Toolbar.IsPromptShown) Toolbar.HidePrompt();
    }

    void IEditorKeyHost.Command(EditorCommand command) => _ = ExecuteAsync(command);

    void IEditorKeyHost.RequestClose() => RequestClose();

    bool IEditorKeyHost.HandleHostKey(Key key, KeyModifiers modifiers) => false;

    void IEditorKeyHost.RefreshToolbar() => RefreshToolbar();

    // ------------------------------------------------------------------ commands

    /// <summary>
    /// Done, Copy, Save (each closes the overlay; the pipeline then delivers, Copy / Save to that destination only) or
    /// Close (asks first with annotations). Without a region, the region is what a click would take now: the window
    /// under the cursor, or its monitor (the overlay's Enter, V1.md 1.3). Also the harness entry point.
    /// </summary>
    public Task<OutputReport?> ExecuteAsync(EditorCommand command)
    {
        if (_session is not { } session || _controller is not { } c) return Task.FromResult<OutputReport?>(null);
        HidePrompt();
        if (command == EditorCommand.Close)
        {
            RequestClose();
            return Task.FromResult<OutputReport?>(null);
        }
        c.EndInteraction(); // a half-typed text is committed, a drag cancelled: the image is exported as committed
        if (!HasRegion && !TakeRegionForFinish()) return Task.FromResult<OutputReport?>(null);
        var region = Region!.Value;
        var monitors = session.Capture.Monitors;
        var mon = MonitorLayout.FromPoint(monitors, region.Center) ?? MonitorLayout.Nearest(monitors, region.Center);
        int index = 1;
        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].DeviceName == mon.DeviceName) index = i + 1;
        }
        session.Context = new CaptureContext(session.Capture.CapturedAt, region, mon, index, session.Capture.SourceId);
        session.FinalOutputs = command switch
        {
            EditorCommand.Copy => OutputSelection.Only(OutputIds.Clipboard),
            EditorCommand.Save => OutputSelection.Only(OutputIds.Folder),
            _ => OutputSelection.AllEnabled,
        };
        Log.Info($"on-screen editor {command}: region {region} on {mon.ShortName}, {c.Document.Annotations.Count} annotations, delivering to {session.FinalOutputs}");
        EndSession(EditorOutcome.Done);
        return Task.FromResult<OutputReport?>(null);
    }

    /// <summary>Takes the region a click would take at the last cursor position (a drag in progress: that drag).</summary>
    private bool TakeRegionForFinish()
    {
        if (_controller is not { } c || _overlay is not { } overlay || _session is not { } session) return false;
        if (IsPicking && overlay.IsDragging && overlay.DragRect is { Width: >= 2, Height: >= 2 } drag)
        {
            CommitRegion(drag, Timing.Now);
            return HasRegion;
        }
        var monitors = session.Capture.Monitors;
        var target = SnapGeometry.Resolve(overlay.Windows, _lastCursor, monitors)?.Rect
                     ?? (MonitorLayout.FromPoint(monitors, _lastCursor) ?? MonitorLayout.Primary(monitors)).Bounds;
        CommitRegion(target, Timing.Now);
        return HasRegion;
    }

    /// <summary>Esc / Close: closes when there are no annotations, otherwise asks once, inline (a second Esc discards).</summary>
    public void RequestClose()
    {
        if (_controller is { HasAnnotations: true } && !IsPromptShown)
        {
            ShowPrompt(null);
            return;
        }
        EndSession(EditorOutcome.Closed);
    }

    /// <summary>
    /// A capture was triggered while this editor is open (V1.md 1.4, the editor window's rule): without annotations the
    /// session ends and the capture may start (true); with them the capture does not start and the toolbar asks inline
    /// (false); a second trigger while asking discards and lets it start (true), and Discard does too.
    /// </summary>
    public bool AskBeforeNewCapture(Action proceed)
    {
        ArgumentNullException.ThrowIfNull(proceed);
        if (_session == null) return true;
        if (_controller is not { HasAnnotations: true } || IsPromptShown)
        {
            if (_controller?.HasAnnotations == true) Log.Info("on-screen editor: capture triggered again while asking; discarding the annotations");
            EndSession(EditorOutcome.Closed);
            return true;
        }
        ShowPrompt(proceed);
        return false;
    }

    /// <summary>The prompt's Discard button (also the harness entry point): ends the session; asked by a capture trigger, it then starts that capture.</summary>
    public void Discard()
    {
        var proceed = _proceedAfterDiscard;
        EndSession(EditorOutcome.Closed);
        proceed?.Invoke();
    }

    private void ShowPrompt(Action? proceedCapture)
    {
        _proceedAfterDiscard = proceedCapture;
        Toolbar.ShowPrompt(proceedCapture == null ? "Esc again to discard" : "Shortcut again for a new capture, Esc discards");
        Log.Info(proceedCapture == null ? "on-screen editor: Esc with annotations, asking inline before discarding" : "on-screen editor: capture triggered with annotations, asking inline before discarding");
    }

    // ------------------------------------------------------------------ region

    /// <summary>The overlay's drag or snap click confirmed a rectangle (virtual px): it becomes the region (one undo step).</summary>
    private void OnRegionPicked(PxRect r)
    {
        long confirmed = _overlay is { ConfirmedTimestamp: > 0 } o ? o.ConfirmedTimestamp : Timing.Now;
        CommitRegion(r, confirmed);
    }

    private void CommitRegion(PxRect virtualRect, long confirmedTs)
    {
        if (_controller is not { } c || _overlay is not { } overlay) return;
        overlay.Reset();
        var local = virtualRect.Offset(-Origin.X, -Origin.Y).Intersect(_full);
        if (local.Width < 2 || local.Height < 2) return;
        c.Commit(c.Document.WithCrop(local), "Region");
        overlay.SnapEnabled = false;
        RefreshToolbar();
        Place(_lastCursor, _buttonHeld, force: true);
        var region = local.Offset(Origin.X, Origin.Y);
        var surface = _overlays.Windows.FirstOrDefault(w => w.Monitor.Bounds.Contains(region.Center))?.Surface;
        if (surface == null) return;
        _ = MeasureRegionShownAsync(surface, confirmedTs, region);
    }

    private async Task MeasureRegionShownAsync(OverlaySurface surface, long confirmedTs, PxRect region)
    {
        var session = _session;
        await surface.NextFrameRenderedAsync();
        if (_session != session) return;
        RegionShownMs = Timing.Ms(confirmedTs, Timing.Now);
        Log.Info($"on-screen region {region}: confirmed -> shown with the Region tool's handles in {RegionShownMs:F1} ms (the tools were usable throughout)");
        RegionShown?.Invoke(RegionShownMs.Value);
    }

    // ------------------------------------------------------------------ controller events -> overlays

    private void OnCanvasChanged(IReadOnlyList<PxRect> rects)
    {
        foreach (var w in _overlays.Windows) w.Surface.UpdateTiles(rects);
    }

    private void OnChromeChanged()
    {
        if (_controller is { TextEdit: not null })
        {
            CaretOn = true;
            _caretTimer.Stop();
            _caretTimer.Start();
            foreach (var w in _overlays.Windows) w.Surface.NotifyTextEdit();
        }
        var chrome = ChromeRect();
        InvalidateVirtual(chrome.Union(_lastChrome));
        _lastChrome = chrome;
    }

    private void OnStateChanged()
    {
        if (_overlay is { } o)
        {
            o.SnapEnabled = IsPicking;
            // Pick-time zoom ends the moment a region exists (V1.md 1.4.1: frozen screen is 1:1 after that).
            if (!IsPicking) o.ResetZoom();
        }
        RefreshToolbar();
        if (_controller is { } c) OnCursorChanged(c.Cursor);
        InvalidateVirtual(ChromeRect().Union(_lastChrome));
    }

    private void OnCursorChanged(ToolCursor cursor)
    {
        // Picking keeps the overlay's crosshair cursor; every other tool shows its own.
        var avaloniaCursor = IsPicking ? null : EditorChrome.CursorFor(cursor);
        foreach (var w in _overlays.Windows) w.Surface.Cursor = avaloniaCursor;
    }

    private void OnTextEditChanged(bool editing)
    {
        if (editing)
        {
            CaretOn = true;
            _caretTimer.Start();
        }
        else
        {
            _caretTimer.Stop();
        }
        foreach (var w in _overlays.Windows) w.Surface.NotifyTextEdit();
        // The temporary global Esc hotkey would swallow Esc before the IME and the text box: released while typing.
        if (_interactive && _holdEscape != null)
        {
            bool hold = !editing;
            if (hold != _escHeld)
            {
                _holdEscape(hold);
                _escHeld = hold;
            }
        }
    }

    /// <summary>Everything the overlays draw as chrome (virtual px, generously padded): region with handles and size label,
    /// the selected annotation, the text box.</summary>
    private PxRect ChromeRect()
    {
        if (_controller is not { } c) return PxRect.Empty;
        double scale = _session?.Capture.Monitors.Max(m => m.Scale) ?? 1;
        int pad = (int)Math.Ceiling(48 * scale);
        var r = PxRect.Empty;
        if (ShownRegion is { } region) r = r.Union(region.Inflate(pad));
        if (c.Selection is { } id && c.Displayed.Find(id) is { } a) r = r.Union(ToVirtual(a.Bounds(c.UnitScale, c.Text)).Inflate(pad));
        if (c.TextEdit != null) r = r.Union(ToVirtual(EditorChrome.TextBox(c)).Inflate(pad));
        return r;
    }

    private PxRect ToVirtual(RectD r) =>
        PxRect.FromEdges((int)Math.Floor(r.X) + Origin.X, (int)Math.Floor(r.Y) + Origin.Y, (int)Math.Ceiling(r.Right) + Origin.X, (int)Math.Ceiling(r.Bottom) + Origin.Y);

    private void InvalidateVirtual(PxRect r)
    {
        if (r.IsEmpty) return;
        foreach (var w in _overlays.Windows)
        {
            if (w.Monitor.Bounds.Intersects(r)) w.Surface.InvalidateVisual();
        }
    }
}
