using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;

namespace Shotgun.App.Editor;

/// <summary>Pointer events the view understands; real input and the in-process harness both go through <see cref="EditorView.HandlePointer"/>.</summary>
internal enum PointerAction
{
    Down,
    Move,
    Up,
}

/// <summary>
/// Shows the session's canvas (the output of Shotgun.Rendering, WYSIWYG) and the editing chrome on top of it.
///
/// The canvas is copied into a <see cref="WriteableBitmap"/>, only in the rectangles the controller reports as
/// changed. At 100 % zoom it is drawn 1:1 with nearest-neighbour sampling at a whole-device-pixel offset, so every
/// screen pixel is a canvas pixel. Avalonia draws only chrome: the area outside the crop, selection handles, the crop
/// frame and the text caret. In-progress shapes are previews rendered by the real renderer, so committing changes
/// nothing on screen.
///
/// Zoom: fit (Ctrl+0), 100 % (Ctrl+1), Ctrl+wheel around the cursor; wheel / Shift+wheel / middle-drag pan.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The bitmap belongs to the current session and is disposed by Detach, which every session end calls; the control itself lives as long as the app.")]
internal sealed class EditorView : Control
{
    private static readonly double[] ZoomSteps = [0.1, 0.125, 0.167, 0.25, 0.333, 0.5, 0.667, 0.75, 1, 1.25, 1.5, 2, 3, 4, 6, 8, 12, 16];
    private static readonly IBrush CropShade = new ImmutableSolidColorBrush(Color.FromArgb(150, 0, 0, 0));
    private static readonly IPen CropBorder = new ImmutablePen(Brushes.White, 1);
    private static readonly IPen CropBorderShadow = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(110, 0, 0, 0)), 1);

    private readonly EditorImeClient _ime;
    private readonly DispatcherTimer _caretTimer;
    private WriteableBitmap? _bitmap;
    private PixelBuffer? _canvas;
    private EditorController? _controller;
    private bool _awaitFirstFrame;
    private double _zoom = 1;
    private Vector _offset; // device px: where image pixel (0,0) is drawn, relative to the control's top-left
    private bool _fit = true;
    private bool _caretOn = true;
    private Point? _panFrom;
    private Vector _panOffset;
    private TaskCompletionSource? _nextFrame;
    private readonly DispatcherTimer _settleTimer;
    private bool _changing;

    public EditorView()
    {
        ClipToBounds = true;
        Focusable = true;
        _ime = new EditorImeClient(this);
        _caretTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _caretTimer.Tick += (_, _) =>
        {
            _caretOn = !_caretOn;
            InvalidateVisual();
        };
        _settleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _settleTimer.Tick += (_, _) =>
        {
            _settleTimer.Stop();
            _changing = false;
            InvalidateVisual();
        };
        TextInputMethodClientRequested += (_, e) =>
        {
            if (_controller?.TextEdit != null) e.Client = _ime;
        };
    }

    /// <summary>Raised on the render thread after the first frame of a new image was rendered.</summary>
    public event Action<long>? FirstFramePresented;

    /// <summary>Zoom changed (toolbar shows the percentage).</summary>
    public event Action<double>? ZoomChanged;

    /// <summary>Real pointer / wheel input is ignored (automated sessions: a user at the desk must not disturb a test).</summary>
    public bool IgnoreRealInput { get; set; }

    /// <summary>Editor backdrop (outside the image and outside the crop).</summary>
    public IBrush Backdrop { get; set; } = new ImmutableSolidColorBrush(Color.FromRgb(32, 32, 32));

    /// <summary>Accent colour for selection chrome.</summary>
    public Func<Color> Accent { get; set; } = () => Color.FromRgb(0, 120, 212);

    public EditorController? Controller => _controller;

    /// <summary>The whole image's rectangle in DIPs of this control.</summary>
    public Rect ViewRect { get; private set; }

    /// <summary>Device pixels per image pixel (1 when shown 1:1).</summary>
    public double DevicePixelsPerImagePixel => _zoom;

    public bool IsOneToOne => Math.Abs(_zoom - 1.0) < 1e-9;

    /// <summary>Device-pixel offset of image pixel (0,0) from the control's top-left (whole pixels).</summary>
    public PxPoint ImageOffsetDevice => new((int)_offset.X, (int)_offset.Y);

    private double Scaling => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    /// <summary>
    /// Filter when the view is scaled down. High quality builds mipmaps, which Skia redoes whenever the bitmap changes:
    /// on a 4K capture that costs a whole extra frame per update (measured, FRICTION P2-12). So while the canvas is
    /// changing (drags, typing) the view uses bilinear, and switches to high quality once it has been still for 200 ms.
    /// At 100 % and above the view is nearest-neighbour (1:1 pixels) and none of this applies.
    /// </summary>
    private BitmapInterpolationMode DownscaleMode => _changing ? BitmapInterpolationMode.LowQuality : BitmapInterpolationMode.HighQuality;

    // ------------------------------------------------------------------ session

    /// <summary>Starts showing a session's canvas (already rendered). Zoom starts at fit (which is 1:1 when the image fits).</summary>
    public void Attach(EditorController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        Detach();
        _controller = controller;
        _canvas = controller.Session.Canvas;
        _bitmap = new WriteableBitmap(new PixelSize(_canvas.Width, _canvas.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        CopyRegions([new PxRect(PxPoint.Origin, _canvas.Size)]);
        controller.CanvasChanged += OnCanvasChanged;
        controller.ChromeChanged += OnChromeChanged;
        controller.CursorChanged += OnCursorChanged;
        controller.TextEditChanged += OnTextEditChanged;
        _fit = true;
        _awaitFirstFrame = true;
        UpdateLayoutTransform();
        InvalidateVisual();
    }

    public void Detach()
    {
        if (_controller != null)
        {
            _controller.CanvasChanged -= OnCanvasChanged;
            _controller.ChromeChanged -= OnChromeChanged;
            _controller.CursorChanged -= OnCursorChanged;
            _controller.TextEditChanged -= OnTextEditChanged;
        }
        _controller = null;
        _canvas = null;
        _bitmap?.Dispose();
        _bitmap = null;
        _caretTimer.Stop();
        _settleTimer.Stop();
        _changing = false;
        _panFrom = null;
        Cursor = null;
        InvalidateVisual();
    }

    private void OnCanvasChanged(IReadOnlyList<PxRect> rects)
    {
        long t0 = Timing.Now;
        CopyRegions(rects);
        LastCopyMs = Timing.Ms(t0, Timing.Now);
        if (_zoom < 1 - 1e-9)
        {
            _changing = true;
            _settleTimer.Stop();
            _settleTimer.Start();
        }
        InvalidateVisual();
    }

    /// <summary>Time the last canvas update spent copying changed rectangles into the displayed bitmap (bench).</summary>
    public double LastCopyMs { get; private set; }

    private void OnChromeChanged()
    {
        if (_controller?.TextEdit != null) RestartCaret();
        InvalidateVisual();
    }

    private void OnCursorChanged(ToolCursor c) => Cursor = new Cursor(c switch
    {
        ToolCursor.Crosshair => StandardCursorType.Cross,
        ToolCursor.IBeam => StandardCursorType.Ibeam,
        ToolCursor.Move => StandardCursorType.SizeAll,
        ToolCursor.SizeNorthSouth => StandardCursorType.SizeNorthSouth,
        ToolCursor.SizeWestEast => StandardCursorType.SizeWestEast,
        ToolCursor.SizeNorthWestSouthEast => StandardCursorType.TopLeftCorner,
        ToolCursor.SizeNorthEastSouthWest => StandardCursorType.TopRightCorner,
        _ => StandardCursorType.Arrow,
    });

    private void OnTextEditChanged(bool editing)
    {
        if (editing)
        {
            RestartCaret();
            if (!IgnoreRealInput) Focus();
        }
        else
        {
            _caretTimer.Stop();
        }
        // Ask the IME to re-query the client (enabled only while typing).
        // Avalonia 12 casts this event's args to the specific type; a plain RoutedEventArgs throws (FRICTION P2-9).
        RaiseEvent(new TextInputMethodClientRequeryRequestedEventArgs { RoutedEvent = InputMethod.TextInputMethodClientRequeryRequestedEvent });
        InvalidateVisual();
    }

    private void RestartCaret()
    {
        _caretOn = true;
        _caretTimer.Stop();
        _caretTimer.Start();
        _ime.NotifyCaretMoved();
    }

    /// <summary>Copies changed canvas rectangles into the displayed bitmap (the canvas is the single source of pixels).</summary>
    private unsafe void CopyRegions(IReadOnlyList<PxRect> rects)
    {
        if (_bitmap == null || _canvas == null) return;
        using var fb = _bitmap.Lock();
        byte* dst = (byte*)fb.Address;
        byte* src = (byte*)_canvas.Address;
        int stride = _canvas.Stride;
        foreach (var r in rects)
        {
            long bytes = (long)r.Width * 4;
            for (int y = r.Y; y < r.Bottom; y++)
            {
                Buffer.MemoryCopy(src + (long)y * stride + (long)r.X * 4, dst + (long)y * fb.RowBytes + (long)r.X * 4, bytes, bytes);
            }
        }
    }

    // ------------------------------------------------------------------ zoom / coordinates

    /// <summary>Image point under a DIP position of this control.</summary>
    public PointD ImageFromView(Point dip)
    {
        double s = Scaling;
        return new PointD((dip.X * s - _offset.X) / _zoom, (dip.Y * s - _offset.Y) / _zoom);
    }

    /// <summary>DIP position of an image point.</summary>
    public Point ViewFromImage(PointD p)
    {
        double s = Scaling;
        return new Point((_offset.X + p.X * _zoom) / s, (_offset.Y + p.Y * _zoom) / s);
    }

    private Rect ViewFromImage(RectD r)
    {
        var a = ViewFromImage(r.TopLeft);
        var b = ViewFromImage(r.BottomRight);
        return new Rect(a, b);
    }

    private double FitZoom()
    {
        if (_canvas == null) return 1;
        double s = Scaling;
        var b = Bounds.Size;
        if (b.Width <= 0 || b.Height <= 0) return 1;
        return Math.Min(1.0, Math.Min(b.Width * s / _canvas.Width, b.Height * s / _canvas.Height));
    }

    /// <summary>Ctrl+0: fit the image into the window (never above 100 %).</summary>
    public void ZoomToFit()
    {
        _fit = true;
        UpdateLayoutTransform();
        InvalidateVisual();
    }

    /// <summary>Ctrl+1: 100 % (one image pixel per device pixel), around <paramref name="anchor"/> (DIP) or the centre.</summary>
    public void ZoomToActual(Point? anchor = null) => ZoomTo(1, anchor);

    /// <summary>One wheel notch in (+1) or out (-1), around <paramref name="anchor"/>.</summary>
    public void ZoomStep(int direction, Point? anchor = null)
    {
        double z = _zoom;
        double next = direction > 0 ? ZoomSteps.FirstOrDefault(v => v > z + 1e-6, ZoomSteps[^1]) : ZoomSteps.LastOrDefault(v => v < z - 1e-6, ZoomSteps[0]);
        ZoomTo(next, anchor);
    }

    public void ZoomTo(double zoom, Point? anchor = null)
    {
        if (_canvas == null) return;
        double s = Scaling;
        var a = anchor ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var img = ImageFromView(a);
        _fit = false;
        _zoom = Math.Clamp(zoom, ZoomSteps[0], ZoomSteps[^1]);
        _offset = new Vector(a.X * s - img.X * _zoom, a.Y * s - img.Y * _zoom);
        ClampOffset();
        ZoomChanged?.Invoke(_zoom);
        InvalidateVisual();
    }

    /// <summary>Pans by a DIP delta (wheel, middle-drag).</summary>
    public void PanBy(Vector dip)
    {
        if (_canvas == null) return;
        _offset += dip * Scaling;
        ClampOffset();
        InvalidateVisual();
    }

    private void UpdateLayoutTransform()
    {
        if (_canvas == null) return;
        if (_fit)
        {
            _zoom = FitZoom();
            _offset = default;
        }
        ClampOffset();
        ZoomChanged?.Invoke(_zoom);
    }

    /// <summary>Keeps the image covering the view (or centred when smaller), on whole device pixels.</summary>
    private void ClampOffset()
    {
        if (_canvas == null) return;
        double s = Scaling;
        double vw = Bounds.Width * s, vh = Bounds.Height * s;
        double iw = _canvas.Width * _zoom, ih = _canvas.Height * _zoom;
        double x = iw <= vw ? (vw - iw) / 2 : Math.Clamp(_offset.X, vw - iw, 0);
        double y = ih <= vh ? (vh - ih) / 2 : Math.Clamp(_offset.Y, vh - ih, 0);
        _offset = new Vector(Math.Round(x), Math.Round(y));
        ViewRect = new Rect(_offset.X / s, _offset.Y / s, iw / s, ih / s);
        if (_controller != null) _controller.ImagePxPerDip = s / _zoom;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateLayoutTransform();
    }

    // ------------------------------------------------------------------ input

    private static ToolModifiers Mods(KeyModifiers m) =>
        (m.HasFlag(KeyModifiers.Shift) ? ToolModifiers.Shift : 0) |
        (m.HasFlag(KeyModifiers.Control) ? ToolModifiers.Control : 0) |
        (m.HasFlag(KeyModifiers.Alt) ? ToolModifiers.Alt : 0);

    /// <summary>The one entry point for pointer input: real events and the harness (DIP position in this control).</summary>
    public void HandlePointer(PointerAction action, Point dip, ToolModifiers modifiers, int clickCount = 1)
    {
        if (_controller == null) return;
        var p = ImageFromView(dip);
        var sample = new ToolPointer(p.X, p.Y, modifiers, Math.Max(1, clickCount));
        switch (action)
        {
            case PointerAction.Down:
                _controller.PointerDown(sample);
                break;
            case PointerAction.Move:
                _controller.PointerMove(sample);
                break;
            case PointerAction.Up:
                _controller.PointerUp(sample);
                break;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerPressed(e);
        if (IgnoreRealInput || _controller == null) return;
        var pt = e.GetCurrentPoint(this);
        Focus();
        if (pt.Properties.IsMiddleButtonPressed)
        {
            _panFrom = pt.Position;
            _panOffset = _offset;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (!pt.Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(this);
        HandlePointer(PointerAction.Down, pt.Position, Mods(e.KeyModifiers), e.ClickCount);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerMoved(e);
        if (IgnoreRealInput || _controller == null) return;
        var pos = e.GetPosition(this);
        if (_panFrom is { } from)
        {
            _offset = _panOffset + (pos - from) * Scaling;
            ClampOffset();
            InvalidateVisual();
            return;
        }
        HandlePointer(PointerAction.Move, pos, Mods(e.KeyModifiers));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerReleased(e);
        if (IgnoreRealInput || _controller == null) return;
        if (_panFrom != null)
        {
            _panFrom = null;
            e.Pointer.Capture(null);
            return;
        }
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        HandlePointer(PointerAction.Up, e.GetPosition(this), Mods(e.KeyModifiers));
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        HandleCaptureLost();
    }

    /// <summary>
    /// The pointer capture went elsewhere (a window took the mouse, Alt+Tab mid-drag): the release will never come, so
    /// a pan ends and a gesture is dropped uncommitted instead of following the next hover. Also the harness entry point.
    /// </summary>
    public bool HandleCaptureLost()
    {
        _panFrom = null;
        return _controller?.CancelGesture() == true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerWheelChanged(e);
        if (IgnoreRealInput || _controller == null) return;
        var pos = e.GetPosition(this);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Delta.Y != 0) ZoomStep(e.Delta.Y > 0 ? 1 : -1, pos);
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            PanBy(new Vector(e.Delta.Y * 48, 0));
        }
        else
        {
            PanBy(new Vector(e.Delta.X * 48, e.Delta.Y * 48));
        }
        e.Handled = true;
    }

    // ------------------------------------------------------------------ rendering

    /// <summary>Completes when the next frame (with everything invalidated so far) has been rendered by the compositor.</summary>
    public Task NextFrameRenderedAsync()
    {
        _nextFrame ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = _nextFrame.Task;
        InvalidateVisual();
        return t;
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        UpdateLayoutTransformIfNeeded();
        var bounds = new Rect(Bounds.Size);
        context.DrawRectangle(Backdrop, null, bounds);
        if (_bitmap != null && _controller != null && _canvas != null)
        {
            var interp = _zoom >= 1 - 1e-9 ? BitmapInterpolationMode.None : DownscaleMode;
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = interp }))
            {
                context.DrawImage(_bitmap, new Rect(0, 0, _canvas.Width, _canvas.Height), ViewRect);
            }
            DrawCropMask(context, bounds);
            DrawSelection(context);
            DrawTextEdit(context);
        }

        var tcs = _nextFrame;
        _nextFrame = null;
        if (_awaitFirstFrame || tcs != null)
        {
            bool first = _awaitFirstFrame;
            _awaitFirstFrame = false;
            var compositor = ElementComposition.GetElementVisual(this)?.Compositor;
            if (compositor != null)
            {
                compositor.RequestCompositionBatchCommitAsync().Rendered.ContinueWith(_ =>
                {
                    if (first) FirstFramePresented?.Invoke(Timing.Now);
                    tcs?.TrySetResult();
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            else
            {
                if (first) FirstFramePresented?.Invoke(Timing.Now);
                tcs?.TrySetResult();
            }
        }
    }

    /// <summary>
    /// Fit zoom depends on the DIP size and the DPI scale; a DPI change without a size change raises no SizeChanged, so
    /// the render pass re-checks. No events from inside Render: the toolbar is told on the next dispatcher turn.
    /// </summary>
    private void UpdateLayoutTransformIfNeeded()
    {
        if (!_fit || _canvas == null || Math.Abs(_zoom - FitZoom()) <= 1e-9) return;
        _zoom = FitZoom();
        _offset = default;
        ClampOffset();
        double z = _zoom;
        Dispatcher.UIThread.Post(() => ZoomChanged?.Invoke(z));
    }

    private void DrawCropMask(DrawingContext context, Rect bounds)
    {
        var c = _controller!;
        var crop = c.Displayed.Crop;
        bool cropMode = c.ActiveTool.ShowsCropFrame;
        var full = new PxRect(PxPoint.Origin, _canvas!.Size);
        if (crop == full && !cropMode) return;
        var r = Snap(ViewFromImage(RectD.FromPx(crop)));
        var shade = cropMode ? CropShade : Backdrop;
        // Four bands around the crop (whole device pixels, no anti-aliased seams).
        context.FillRectangle(shade, new Rect(bounds.X, bounds.Y, bounds.Width, Math.Max(0, r.Y - bounds.Y)));
        context.FillRectangle(shade, new Rect(bounds.X, r.Bottom, bounds.Width, Math.Max(0, bounds.Bottom - r.Bottom)));
        context.FillRectangle(shade, new Rect(bounds.X, r.Y, Math.Max(0, r.X - bounds.X), r.Height));
        context.FillRectangle(shade, new Rect(r.Right, r.Y, Math.Max(0, bounds.Right - r.Right), r.Height));
        if (!cropMode) return;

        double px = 1 / Scaling;
        context.DrawRectangle(null, CropBorderShadow, r.Inflate(px * 1.5).Deflate(0));
        context.DrawRectangle(null, CropBorder, Snap(r.Deflate(px * 0.5)), 0, 0);
        foreach (var (_, pos) in AnnotationGeometry.RectHandles(RectD.FromPx(crop))) DrawHandle(context, ViewFromImage(pos), square: true);
        DrawSizeLabel(context, r, $"{crop.Width} × {crop.Height}");
    }

    private void DrawSelection(DrawingContext context)
    {
        var c = _controller!;
        if (c.Selection is not { } id || c.Displayed.Find(id) is not { } a) return;
        var accent = new ImmutableSolidColorBrush(Accent());
        var handles = a.HandlePoints(c.UnitScale, c.Text);
        if (a.Frame != SelectionFrame.HandlesOnly)
        {
            var box = ViewFromImage(a.Bounds(c.UnitScale, c.Text));
            if (a.Frame == SelectionFrame.PaddedBox) box = box.Inflate(4);
            var pen = new ImmutablePen(accent, 1, handles.Count == 0 ? new ImmutableDashStyle([3, 2], 0) : null);
            context.DrawRectangle(null, pen, Snap(box).Deflate(0.5 / Scaling));
        }
        foreach (var (_, pos) in handles) DrawHandle(context, ViewFromImage(pos), square: false);
    }

    private void DrawHandle(DrawingContext context, Point center, bool square)
    {
        var accent = new ImmutableSolidColorBrush(Accent());
        var pen = new ImmutablePen(accent, 1.5);
        if (square)
        {
            context.DrawRectangle(Brushes.White, new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(160, 0, 0, 0)), 1), new Rect(center.X - 4.5, center.Y - 4.5, 9, 9), 1.5, 1.5);
            return;
        }
        context.DrawEllipse(Brushes.White, pen, center, 4.5, 4.5);
    }

    private void DrawSizeLabel(DrawingContext context, Rect cropRect, string text)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI Variable Text, Segoe UI"), 12, Brushes.White);
        double w = ft.Width + 16, h = ft.Height + 6;
        double x = cropRect.X + (cropRect.Width - w) / 2;
        double y = cropRect.Bottom + 8;
        if (y + h > Bounds.Height - 4) y = cropRect.Bottom - h - 8;
        var pill = new Rect(x, y, w, h);
        context.DrawRectangle(new ImmutableSolidColorBrush(Color.FromArgb(200, 32, 32, 32)), null, pill, h / 2, h / 2);
        context.DrawText(ft, new Point(x + 8, y + 3));
    }

    private void DrawTextEdit(DrawingContext context)
    {
        var c = _controller!;
        if (c.TextEdit is not { } te) return;
        var layout = c.Text.Measure(te.DisplayText, te.Style.Size, c.UnitScale);
        // The box the text grows in (at least one em wide, so an empty edit is visible).
        double em = StyleMetrics.FontSize(te.Style.Size, c.UnitScale);
        var box = ViewFromImage(new RectD(te.Origin.X, te.Origin.Y, Math.Max(layout.Width, em * 0.6), layout.Height)).Inflate(4);
        var accent = new ImmutableSolidColorBrush(Accent());
        context.DrawRectangle(null, new ImmutablePen(accent, 1, new ImmutableDashStyle([3, 2], 0)), Snap(box).Deflate(0.5 / Scaling));

        // IME composition: underline the preedit range.
        if (te.Preedit.Length > 0)
        {
            var (x0, top, h) = layout.Caret(te.Caret);
            var (x1, _, _) = layout.Caret(te.Caret + te.Preedit.Length);
            var a = ViewFromImage(new PointD(te.Origin.X + x0, te.Origin.Y + top + h * 0.92));
            var b = ViewFromImage(new PointD(te.Origin.X + x1, te.Origin.Y + top + h * 0.92));
            context.DrawLine(new ImmutablePen(new ImmutableSolidColorBrush(new Color(255, te.Style.Color.R, te.Style.Color.G, te.Style.Color.B)), 1.5), a, b);
        }

        if (!_caretOn) return;
        var caret = CaretRectDip;
        var color = new Color(255, te.Style.Color.R, te.Style.Color.G, te.Style.Color.B);
        context.FillRectangle(new ImmutableSolidColorBrush(color), caret);
    }

    /// <summary>The caret rectangle in DIPs (also the IME candidate window anchor).</summary>
    public Rect CaretRectDip
    {
        get
        {
            var c = _controller;
            if (c?.TextEdit is not { } te) return default;
            var layout = c.Text.Measure(te.DisplayText, te.Style.Size, c.UnitScale);
            var (x, top, h) = layout.Caret(te.DisplayCaret);
            var p = ViewFromImage(new PointD(te.Origin.X + x, te.Origin.Y + top));
            double s = Scaling;
            double w = Math.Max(1, Math.Round(Math.Max(1.5, h * _zoom / s / 18) * s)) / s;
            return new Rect(Math.Round(p.X * s) / s, p.Y, w, h * _zoom / s);
        }
    }

    /// <summary>Snaps a DIP rect to whole device pixels.</summary>
    private Rect Snap(Rect r)
    {
        double s = Scaling;
        double x0 = Math.Round(r.X * s) / s, y0 = Math.Round(r.Y * s) / s, x1 = Math.Round(r.Right * s) / s, y1 = Math.Round(r.Bottom * s) / s;
        return new Rect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    /// <summary>The IME client for the text being typed: composition goes to the controller; the caret anchors the candidate window.</summary>
    internal EditorImeClient Ime => _ime;
}

/// <summary>Avalonia's IME bridge for the editor's text tool (Win32 IMM32 underneath).</summary>
internal sealed class EditorImeClient(EditorView view) : TextInputMethodClient
{
    public override Visual TextViewVisual => view;

    public override bool SupportsPreedit => true;

    public override bool SupportsSurroundingText => false;

    public override string SurroundingText => "";

    public override Rect CursorRectangle => view.CaretRectDip;

    public override TextSelection Selection
    {
        get => new(0, 0);
        set { }
    }

    public override void SetPreeditText(string? preeditText) => SetPreeditText(preeditText, null);

    public override void SetPreeditText(string? preeditText, int? cursorPos) => view.Controller?.SetPreedit(preeditText, cursorPos);

    public void NotifyCaretMoved() => RaiseCursorRectangleChanged();
}
