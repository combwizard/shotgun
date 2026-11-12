using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Input.TextInput;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Shotgun.App.Editor;
using Shotgun.App.Theme;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Overlay;

/// <summary>
/// Renders one monitor's slice of the frozen frame plus the selection chrome. All inputs are physical pixels;
/// the single physical -> logical conversion happens here (divide by the window's RenderScaling). Edges are
/// filled rectangles on integer device-pixel boundaries with aliased edges, so every border is exactly one
/// device pixel at any DPI. Ported from the spike unchanged in behaviour.
/// </summary>
internal sealed class OverlaySurface : Control, IEditorImeHost
{
    private static readonly IBrush DimBrush = new ImmutableSolidColorBrush(Color.FromArgb(140, 0, 0, 0)); // ~55 %
    private static readonly IBrush CrosshairBrush = new ImmutableSolidColorBrush(Color.FromArgb(110, 255, 255, 255));
    private static readonly IBrush GridBrush = new ImmutableSolidColorBrush(Color.FromArgb(56, 128, 128, 128));
    // The readout pill is Overlay chrome on the screen: the dark palette whatever the app theme (docs/SETTINGS.md 5).
    private static readonly IBrush PillBrush = new ImmutableSolidColorBrush(Palette.Wash(Palette.ScreenChrome.Overlay, 0.92));
    private static readonly IBrush PillStroke = new ImmutableSolidColorBrush(Palette.ScreenChrome.Line2);
    private static readonly IBrush PillText = new ImmutableSolidColorBrush(Palette.ScreenChrome.TextPrimary);
    private static readonly IBrush MagBorder = new ImmutableSolidColorBrush(Color.FromArgb(200, 255, 255, 255));
    private static readonly IBrush InfoBrush = new ImmutableSolidColorBrush(Palette.ScreenChrome.TextSoft);
    private static readonly Typeface UiTypeface = new("Segoe UI Variable Text, Segoe UI");
    private static readonly Typeface UiTypefaceBold = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyle.Normal, FontWeight.SemiBold, FontStretch.Normal);

    private readonly OverlayWindow _owner;
    private IBrush _accent = Brushes.DeepSkyBlue;
    private Color _accentColor = Colors.DeepSkyBlue;
    private bool _awaitFirstFrame;
    private bool _purgeOnNextRender;
    private readonly EditorImeClient _ime;
    private readonly Dictionary<int, (PxRect Virtual, WriteableBitmap Bitmap)> _tiles = [];
    private TaskCompletionSource? _nextFrame;

    public OverlaySurface(OverlayWindow owner)
    {
        _owner = owner;
        Focusable = true;
        ClipToBounds = true;
        _ime = new EditorImeClient(this);
        TextInputMethodClientRequested += (_, e) =>
        {
            if (Editor?.Controller?.TextEdit != null) e.Client = _ime;
        };
    }

    /// <summary>The on-screen editor working on this overlay (V1.md 1.4.1), or null while selecting for the editor window.</summary>
    public OnScreenEditor? Editor { get; private set; }

    /// <summary>Rendered annotation tiles this surface holds (each a copy of one sparse-canvas tile on this monitor).</summary>
    public int TileCount => _tiles.Count;

    public void AttachEditor(OnScreenEditor editor)
    {
        DetachEditor();
        Editor = editor;
        InvalidateVisual();
    }

    public void DetachEditor()
    {
        foreach (var t in _tiles.Values) t.Bitmap.Dispose();
        _tiles.Clear();
        Editor = null;
        Cursor = null;
        InvalidateVisual();
    }

    /// <summary>
    /// Copies the sparse canvas' tiles inside <paramref name="imageRects"/> (frozen-frame pixels) that lie on this
    /// monitor into the bitmaps drawn over the frozen slice: a rendered tile is copied, a dropped one removed (the
    /// slice shows the source there). The tiles are the renderer's output, so the overlay shows exported pixels.
    /// </summary>
    public unsafe void UpdateTiles(IReadOnlyList<PxRect> imageRects)
    {
        if (Editor is not { Session: { } session }) return;
        var tiles = session.Tiles;
        var origin = Editor.Origin;
        var mon = _owner.Monitor.Bounds;
        bool any = false;
        foreach (var r in imageRects)
        {
            foreach (var (col, row) in tiles.TilesIn(r))
            {
                var rect = tiles.TileRect(col, row);
                var v = rect.Offset(origin.X, origin.Y);
                if (!v.Intersects(mon)) continue;
                any = true;
                int key = row * tiles.Columns + col;
                var buf = tiles.Tile(col, row);
                if (buf == null)
                {
                    if (_tiles.Remove(key, out var gone)) gone.Bitmap.Dispose();
                    continue;
                }
                if (!_tiles.TryGetValue(key, out var t))
                {
                    t = (v, new WriteableBitmap(new PixelSize(rect.Width, rect.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque));
                    _tiles[key] = t;
                }
                using var fb = t.Bitmap.Lock();
                long bytes = (long)rect.Width * 4;
                for (int y = 0; y < rect.Height; y++)
                {
                    Buffer.MemoryCopy((byte*)buf.Address + (long)y * buf.Stride, (byte*)fb.Address + (long)y * fb.RowBytes, bytes, bytes);
                }
            }
        }
        if (any) InvalidateVisual();
    }

    /// <summary>Completes when the next frame (with everything invalidated so far) has been rendered by the compositor.</summary>
    public Task NextFrameRenderedAsync()
    {
        _nextFrame ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = _nextFrame.Task;
        InvalidateVisual();
        return t;
    }

    /// <summary>Frozen-frame pixels to DIPs of this surface (zoom 1, the frame's origin relative to this monitor).</summary>
    public ImageToDip Map
    {
        get
        {
            var origin = Editor?.Origin ?? PxPoint.Origin;
            var mon = _owner.Monitor.Bounds;
            return new ImageToDip(origin.X - mon.X, origin.Y - mon.Y, 1, TopLevel.GetTopLevel(this)?.RenderScaling ?? _owner.Monitor.Scale);
        }
    }

    Visual IEditorImeHost.ImeVisual => this;

    /// <summary>The IME client this surface gives Avalonia while text is typed (the harness composes through it).</summary>
    internal EditorImeClient Ime => _ime;

    public Rect CaretRectDip => EditorChrome.CaretRect(Editor?.Controller, Map);

    EditorController? IEditorImeHost.Controller => Editor?.Controller;

    /// <summary>A text edit started or ended: the IME re-queries its client (Avalonia 12 needs the specific args, FRICTION P2-9).</summary>
    public void NotifyTextEdit()
    {
        _ime.NotifyCaretMoved();
        RaiseEvent(new TextInputMethodClientRequeryRequestedEventArgs { RoutedEvent = InputMethod.TextInputMethodClientRequeryRequestedEvent });
    }

    private static ToolModifiers Mods(KeyModifiers m) =>
        (m.HasFlag(KeyModifiers.Shift) ? ToolModifiers.Shift : 0) |
        (m.HasFlag(KeyModifiers.Control) ? ToolModifiers.Control : 0) |
        (m.HasFlag(KeyModifiers.Alt) ? ToolModifiers.Alt : 0);

    public OverlaySession? Session { get; private set; }

    public Bitmap? Slice { get; private set; }

    /// <summary>Raised (on the render thread) when the first frame after <see cref="Attach"/> was rendered.</summary>
    public event Action<OverlaySurface, long>? FirstFramePresented;

    /// <summary>Raised after each Render with its CPU cost in ms (frame-time stats).</summary>
    public event Action<double>? Rendered;

    public void Attach(OverlaySession session, Bitmap slice, Color accent)
    {
        Session = session;
        Slice = slice;
        _accent = new ImmutableSolidColorBrush(accent);
        _accentColor = accent;
        _awaitFirstFrame = true;
        InvalidateVisual();
    }

    public void Detach()
    {
        Session = null;
        Slice?.Dispose();
        Slice = null;
        _awaitFirstFrame = false;
        _purgeOnNextRender = true;
    }

    /// <summary>Mouse buttons: left starts / ends a drag or a snap click, right cancels. Shared by real input and the harness.</summary>
    public void HandleButtonPressed(MouseButton button, PxPoint p)
    {
        if (Session == null) return;
        if (button == MouseButton.Right) Session.Cancel();
        else if (button == MouseButton.Left) Session.PointerPressed(p);
    }

    public void HandleButtonReleased(MouseButton button, PxPoint p)
    {
        if (button == MouseButton.Left) Session?.PointerReleased(p);
    }

    /// <summary>Screen (virtual) position → image pixels under the current pick-time zoom.</summary>
    private PxPoint ImageAtScreen(PxPoint screen) => Session?.Zoom.Unproject(screen) ?? screen;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerMoved(e);
        if (Session is not { Automated: false } s) return;
        var img = ImageAtScreen(NativeCursor.GetPosition());
        if (Editor is { } ed) ed.Pointer(PointerAction.Move, img, Mods(e.KeyModifiers));
        else s.PointerMoved(img);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (Session is { Automated: false } && Editor is { } ed) ed.PointerLeft();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (Session is { Automated: false } && Editor is { } ed) ed.CaptureLost();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerPressed(e);
        if (Session is not { Automated: false }) return;
        var props = e.GetCurrentPoint(this).Properties;
        var img = ImageAtScreen(NativeCursor.GetPosition());
        if (Editor is { } ed)
        {
            Focus(); // keyboard, text input and the IME come to the window the user works in
            if (props.IsRightButtonPressed)
            {
                ed.RightClick();
            }
            else if (props.IsLeftButtonPressed)
            {
                e.Pointer.Capture(this);
                ed.Pointer(PointerAction.Down, img, Mods(e.KeyModifiers), e.ClickCount);
            }
            e.Handled = true;
            return;
        }
        if (props.IsRightButtonPressed)
        {
            HandleButtonPressed(MouseButton.Right, img);
        }
        else if (props.IsLeftButtonPressed)
        {
            e.Pointer.Capture(this);
            HandleButtonPressed(MouseButton.Left, img);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerReleased(e);
        if (Session is not { Automated: false }) return;
        if (e.InitialPressMouseButton == MouseButton.Left)
        {
            var img = ImageAtScreen(NativeCursor.GetPosition());
            if (Editor is { } ed)
            {
                ed.Pointer(PointerAction.Up, img, Mods(e.KeyModifiers));
                e.Pointer.Capture(null);
                return;
            }
            e.Pointer.Capture(null);
            HandleButtonReleased(MouseButton.Left, img);
        }
    }

    /// <summary>Pick-time zoom while choosing a region (V1.md 1.3). Ignored once a region exists on the on-screen editor.</summary>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerWheelChanged(e);
        if (Session is not { Automated: false } s || e.Handled) return;
        // On-screen: only while still picking a region (after that the frozen screen stays 1:1).
        if (Editor is { IsPicking: false }) return;
        int sign = e.Delta.Y > 0 ? 1 : e.Delta.Y < 0 ? -1 : 0;
        if (sign == 0) return;
        // Keep the image pixel under the pointer: refresh cursor from the screen position before stepping zoom.
        s.PointerMoved(ImageAtScreen(NativeCursor.GetPosition()));
        if (s.HandleWheel(sign, e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
        {
            if (!s.Automated) NativeCursor.MoveTo(s.Zoom.Project(s.Cursor));
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var session = Session;
        var slice = Slice;
        if (session == null || slice == null)
        {
            // Parked frame after a capture: let Skia drop GPU resources nothing references any more.
            if (_purgeOnNextRender)
            {
                _purgeOnNextRender = false;
                context.Custom(new SkiaPurgeOperation());
            }
            return;
        }
        long t0 = Timing.Now;

        var mon = _owner.Monitor;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? mon.Scale;
        var zoom = session.Zoom;
        bool zoomedHere = !zoom.IsIdentity && zoom.Monitor == mon.Bounds;
        int zf = zoomedHere ? zoom.Factor : 1;
        // Physical (virtual-screen) image pixels -> logical DIPs of this control. When this monitor is zoomed, each
        // image pixel becomes zf device pixels around the zoom anchor (V1.md 1.3 pick-time zoom).
        Rect L(double x, double y, double w, double h)
        {
            if (!zoomedHere) return new((x - mon.Bounds.X) / scale, (y - mon.Bounds.Y) / scale, w / scale, h / scale);
            double sx0 = zoom.AnchorImage.X + (x - zoom.AnchorImage.X) * zf;
            double sy0 = zoom.AnchorImage.Y + (y - zoom.AnchorImage.Y) * zf;
            return new((sx0 - mon.Bounds.X) / scale, (sy0 - mon.Bounds.Y) / scale, w * zf / scale, h * zf / scale);
        }
        Rect LR(PxRect r) => L(r.X, r.Y, r.Width, r.Height);
        // 1-device-pixel strokes in image space: at zoom zf they stay 1 device pixel (not zf image-pixels wide).
        double hair = zoomedHere ? 1.0 / zf : 1.0;

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased, BitmapInterpolationMode = BitmapInterpolationMode.None }))
        {
            if (zoomedHere)
            {
                // Areas the zoomed image does not cover (beyond the projected monitor content) stay black.
                context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, Bounds.Width, Bounds.Height));
            }

            // 1. Frozen frame: 1:1, or nearest-neighbour at pick-time zoom on this monitor.
            context.DrawImage(slice, new Rect(0, 0, slice.PixelSize.Width, slice.PixelSize.Height), LR(mon.Bounds));

            // 1b. Annotating on the screen: the renderer's tiles wherever annotations are, 1:1 over the frozen frame, so
            //     the region shows exactly the exported pixels (V1.md 1.4.1). Pick-time zoom is cleared once a region exists.
            var editor = Editor;
            foreach (var (v, bmp) in _tiles.Values)
            {
                if (v.Intersects(mon.Bounds)) context.DrawImage(bmp, new Rect(0, 0, bmp.PixelSize.Width, bmp.PixelSize.Height), LR(v));
            }

            // 1c. Pixel grid at 4× / 8× (the view is the magnifier).
            if (zoomedHere && zf >= 4)
            {
                var a = zoom.AnchorImage;
                // Visible image columns/rows that intersect this monitor's projected window.
                int imgLeft = a.X + (int)Math.Floor((double)(mon.Bounds.X - a.X) / zf);
                int imgTop = a.Y + (int)Math.Floor((double)(mon.Bounds.Y - a.Y) / zf);
                int imgRight = a.X + (int)Math.Ceiling((double)(mon.Bounds.Right - a.X) / zf);
                int imgBottom = a.Y + (int)Math.Ceiling((double)(mon.Bounds.Bottom - a.Y) / zf);
                imgLeft = Math.Max(mon.Bounds.X, imgLeft);
                imgTop = Math.Max(mon.Bounds.Y, imgTop);
                imgRight = Math.Min(mon.Bounds.Right, imgRight);
                imgBottom = Math.Min(mon.Bounds.Bottom, imgBottom);
                for (int x = imgLeft; x <= imgRight; x++)
                    FillPx(context, GridBrush, L(x, imgTop, hair, imgBottom - imgTop));
                for (int y = imgTop; y <= imgBottom; y++)
                    FillPx(context, GridBrush, L(imgLeft, y, imgRight - imgLeft, hair));
            }

            // 2. Dim everything except the highlight (the on-screen editor's region, or the snap / drag highlight).
            var hl = editor != null ? editor.ShownRegion : session.Highlight;
            var local = hl is { } h ? h.Intersect(mon.Bounds) : PxRect.Empty;
            if (editor is { DimsOutsideRegion: false })
            {
                // Annotating before any region exists: the frozen screen stays undimmed (V1.md 1.4.1).
            }
            else if (local.IsEmpty)
            {
                context.DrawRectangle(DimBrush, null, LR(mon.Bounds));
            }
            else
            {
                var b = mon.Bounds;
                FillPx(context, DimBrush, L(b.X, b.Y, b.Width, local.Y - b.Y));                          // top
                FillPx(context, DimBrush, L(b.X, local.Bottom, b.Width, b.Bottom - local.Bottom));      // bottom
                FillPx(context, DimBrush, L(b.X, local.Y, local.X - b.X, local.Height));                // left
                FillPx(context, DimBrush, L(local.Right, local.Y, b.Right - local.Right, local.Height)); // right
            }

            // 3. 1-device-pixel border just outside the highlight.
            if (hl is { IsEmpty: false } r)
            {
                FillPx(context, _accent, L(r.X - hair, r.Y - hair, r.Width + 2 * hair, hair));
                FillPx(context, _accent, L(r.X - hair, r.Bottom, r.Width + 2 * hair, hair));
                FillPx(context, _accent, L(r.X - hair, r.Y, hair, r.Height));
                FillPx(context, _accent, L(r.Right, r.Y, hair, r.Height));
            }

            // 3b. On-screen editor chrome: region handles and size (Region tool), the selected annotation, the text
            //     being typed. Drawn by the same painter as the editor window's chrome.
            if (editor?.Controller is { } controller)
            {
                var map = Map;
                if (editor.ShowsRegionHandles && hl is { IsEmpty: false } region)
                {
                    foreach (var (_, pos) in AnnotationGeometry.RectHandles(RectD.FromPx(region)))
                    {
                        EditorChrome.DrawHandle(context, L(pos.X, pos.Y, 0, 0).TopLeft, square: true, _accentColor);
                    }
                    var labelAt = new PxPoint(region.X + region.Width / 2, Math.Min(region.Bottom, mon.Bounds.Bottom - 1));
                    if (mon.Bounds.Contains(labelAt))
                    {
                        EditorChrome.DrawSizeLabel(context, LR(region), string.Create(CultureInfo.InvariantCulture, $"{region.Width} × {region.Height}"), Bounds.Height, 0);
                    }
                }
                EditorChrome.DrawSelection(context, controller, map, _accentColor);
                EditorChrome.DrawTextEdit(context, controller, map, _accentColor, editor.CaretOn);
            }

            // 4. Crosshair, magnifier and readout (only on the cursor's monitor; on-screen: with the Region tool).
            if ((editor == null || editor.ShowsCrosshair) && session.HasCursor && mon.Bounds.Contains(session.Cursor))
            {
                var c = session.Cursor;
                FillPx(context, CrosshairBrush, L(mon.Bounds.X, c.Y, mon.Bounds.Width, hair));
                FillPx(context, CrosshairBrush, L(c.X, mon.Bounds.Y, hair, mon.Bounds.Height));
                DrawMagnifierAndReadout(context, session, slice, mon, scale, hl, zoomedHere);
            }
        }

        var next = _nextFrame;
        _nextFrame = null;
        if (_awaitFirstFrame || next != null)
        {
            bool first = _awaitFirstFrame;
            _awaitFirstFrame = false;
            var compositor = ElementComposition.GetElementVisual(this)?.Compositor;
            if (compositor != null)
            {
                compositor.RequestCompositionBatchCommitAsync().Rendered.ContinueWith(_ =>
                {
                    if (first) FirstFramePresented?.Invoke(this, Timing.Now);
                    next?.TrySetResult();
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            else
            {
                if (first) FirstFramePresented?.Invoke(this, Timing.Now);
                next?.TrySetResult();
            }
        }
        Rendered?.Invoke(Timing.Ms(t0, Timing.Now));
    }

    private static void FillPx(DrawingContext ctx, IBrush brush, Rect r)
    {
        if (r.Width > 0 && r.Height > 0) ctx.DrawRectangle(brush, null, r);
    }

    private static void DrawMagnifierAndReadout(DrawingContext ctx, OverlaySession session, Bitmap slice, MonitorInfo mon, double scale, PxRect? hl, bool viewZoomed)
    {
        const int cells = 15; // odd => a centre pixel
        int zoom = Math.Max(8, (int)Math.Round(8 * scale)); // device pixels per source pixel (>= 8x)
        int size = cells * zoom; // 120 device px at 100 %
        int gap = (int)Math.Round(24 * scale);
        var c = session.Cursor;
        // Screen position of the crosshair cell (under pick-time zoom the image cursor maps here).
        var screenC = session.Zoom.Project(c);

        int pillH = (int)Math.Round(44 * scale);
        int pillW = viewZoomed ? (int)Math.Round(160 * scale) : size;
        int mx = screenC.X + gap, my = screenC.Y + gap;
        if (mx + pillW > mon.Bounds.Right) mx = screenC.X - gap - pillW;
        if (my + (viewZoomed ? 0 : size) + pillH + 6 > mon.Bounds.Bottom) my = screenC.Y - gap - (viewZoomed ? 0 : size) - pillH - 6;

        const double radius = 6;
        Rect magL = default;
        if (!viewZoomed)
        {
            // Loupe is hidden while the whole view is zoomed (the view is the magnifier).
            magL = new Rect((mx - mon.Bounds.X) / scale, (my - mon.Bounds.Y) / scale, size / scale, size / scale);

            using (ctx.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Antialias }))
            {
                ctx.DrawRectangle(Brushes.Black, null, new RoundedRect(magL, radius),
                    new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 4, Blur = 16, Color = Color.FromArgb(110, 0, 0, 0) }));
            }

            using (ctx.PushClip(new RoundedRect(magL, radius)))
            {
                // Source pixels around the cursor, clamped to this monitor's slice.
                int sx = c.X - cells / 2 - mon.Bounds.X, sy = c.Y - cells / 2 - mon.Bounds.Y;
                int sx0 = Math.Max(0, sx), sy0 = Math.Max(0, sy);
                int sx1 = Math.Min(slice.PixelSize.Width, sx + cells), sy1 = Math.Min(slice.PixelSize.Height, sy + cells);
                if (sx1 > sx0 && sy1 > sy0)
                {
                    var src = new Rect(sx0, sy0, sx1 - sx0, sy1 - sy0);
                    double dx = mx + (sx0 - sx) * zoom, dy = my + (sy0 - sy) * zoom;
                    var dst = new Rect((dx - mon.Bounds.X) / scale, (dy - mon.Bounds.Y) / scale, (sx1 - sx0) * zoom / scale, (sy1 - sy0) * zoom / scale);
                    ctx.DrawImage(slice, src, dst); // BitmapInterpolationMode.None from the outer scope: hard pixels
                }
                // Pixel grid, 1 device px lines.
                for (int i = 1; i < cells; i++)
                {
                    FillPx(ctx, GridBrush, new Rect((mx + i * zoom - mon.Bounds.X) / scale, (my - mon.Bounds.Y) / scale, 1 / scale, size / scale));
                    FillPx(ctx, GridBrush, new Rect((mx - mon.Bounds.X) / scale, (my + i * zoom - mon.Bounds.Y) / scale, size / scale, 1 / scale));
                }
                // Centre pixel outline (inner + outer for contrast on any colour).
                int cx = mx + cells / 2 * zoom, cy = my + cells / 2 * zoom;
                StrokePx(ctx, Brushes.Black, cx - 1, cy - 1, zoom + 2, zoom + 2, mon, scale);
                StrokePx(ctx, Brushes.White, cx, cy, zoom, zoom, mon, scale);
            }
            using (ctx.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Antialias }))
            {
                ctx.DrawRectangle(null, new Pen(MagBorder, 1 / scale), new RoundedRect(magL.Deflate(0.5 / scale), radius));
            }
        }

        // Readout pill: W x H (or typed size), then position / hex / zoom factor.
        string dims;
        if (!session.SizeInput.IsEmpty) dims = session.SizeInput.DisplayText;
        else if (hl is { } m) dims = string.Create(CultureInfo.InvariantCulture, $"{m.Width} × {m.Height}");
        else dims = "—";
        uint rgb = session.Frame.PixelAt(c.X, c.Y);
        string info = viewZoomed
            ? string.Create(CultureInfo.InvariantCulture, $"{c.X}, {c.Y}   #{rgb:X6}   {session.Zoom.Factor}×")
            : string.Create(CultureInfo.InvariantCulture, $"{c.X}, {c.Y}   #{rgb:X6}");
        var ftDims = new FormattedText(dims, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiTypefaceBold, 13, PillText);
        var ftInfo = new FormattedText(info, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiTypeface, 11, InfoBrush);
        double pillX = viewZoomed ? (mx - mon.Bounds.X) / scale : magL.X;
        double pillY = viewZoomed ? (my - mon.Bounds.Y) / scale : magL.Bottom + 6;
        var pill = new Rect(pillX, pillY, pillW / scale, pillH / scale);
        using (ctx.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Antialias }))
        {
            ctx.DrawRectangle(PillBrush, new Pen(PillStroke, 1 / scale), new RoundedRect(pill, 6));
            ctx.DrawText(ftDims, new Point(Math.Round(pill.X + (pill.Width - ftDims.Width) / 2), Math.Round(pill.Y + 4)));
            ctx.DrawText(ftInfo, new Point(Math.Round(pill.X + (pill.Width - ftInfo.Width) / 2), Math.Round(pill.Y + 4 + ftDims.Height)));
        }
    }

    private static void StrokePx(DrawingContext ctx, IBrush brush, int x, int y, int w, int h, MonitorInfo mon, double scale)
    {
        Rect P(int px, int py, int pw, int ph) => new((px - mon.Bounds.X) / scale, (py - mon.Bounds.Y) / scale, pw / scale, ph / scale);
        FillPx(ctx, brush, P(x, y, w, 1));
        FillPx(ctx, brush, P(x, y + h - 1, w, 1));
        FillPx(ctx, brush, P(x, y, 1, h));
        FillPx(ctx, brush, P(x + w - 1, y, 1, h));
    }
}

/// <summary>
/// Custom draw operation that runs on the render thread with the Skia GPU context and purges its unlocked
/// resources (textures of disposed slices). Public Avalonia.Skia API (ISkiaSharpApiLeaseFeature).
/// </summary>
internal sealed class SkiaPurgeOperation : Avalonia.Rendering.SceneGraph.ICustomDrawOperation
{
    public Rect Bounds => new(0, 0, 1, 1);

    public bool HitTest(Point p) => false;

    public bool Equals(Avalonia.Rendering.SceneGraph.ICustomDrawOperation? other) => false;

    public void Dispose()
    {
    }

    public void Render(ImmediateDrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var feature = context.TryGetFeature<Avalonia.Skia.ISkiaSharpApiLeaseFeature>();
        if (feature == null) return;
        using var lease = feature.Lease();
        lease.GrContext?.PurgeUnlockedResources(false);
    }
}
