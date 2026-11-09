using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Shotgun.Core.Geometry;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Overlay;

/// <summary>
/// Renders one monitor's slice of the frozen frame plus the selection chrome. All inputs are physical pixels;
/// the single physical -> logical conversion happens here (divide by the window's RenderScaling). Edges are
/// filled rectangles on integer device-pixel boundaries with aliased edges, so every border is exactly one
/// device pixel at any DPI. Ported from the spike unchanged in behaviour.
/// </summary>
internal sealed class OverlaySurface : Control
{
    private static readonly IBrush DimBrush = new ImmutableSolidColorBrush(Color.FromArgb(140, 0, 0, 0)); // ~55 %
    private static readonly IBrush CrosshairBrush = new ImmutableSolidColorBrush(Color.FromArgb(110, 255, 255, 255));
    private static readonly IBrush GridBrush = new ImmutableSolidColorBrush(Color.FromArgb(56, 128, 128, 128));
    private static readonly IBrush PillBrush = new ImmutableSolidColorBrush(Color.FromArgb(235, 28, 28, 28));
    private static readonly IBrush PillStroke = new ImmutableSolidColorBrush(Color.FromArgb(40, 255, 255, 255));
    private static readonly IBrush MagBorder = new ImmutableSolidColorBrush(Color.FromArgb(200, 255, 255, 255));
    private static readonly IBrush InfoBrush = new ImmutableSolidColorBrush(Color.FromArgb(200, 255, 255, 255));
    private static readonly Typeface UiTypeface = new("Segoe UI Variable Text, Segoe UI");
    private static readonly Typeface UiTypefaceBold = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyle.Normal, FontWeight.SemiBold, FontStretch.Normal);

    private readonly OverlayWindow _owner;
    private IBrush _accent = Brushes.DeepSkyBlue;
    private bool _awaitFirstFrame;
    private bool _purgeOnNextRender;

    public OverlaySurface(OverlayWindow owner)
    {
        _owner = owner;
        Focusable = true;
        ClipToBounds = true;
    }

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

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Session is { Automated: false } s) s.PointerMoved(NativeCursor.GetPosition());
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerPressed(e);
        if (Session is not { Automated: false }) return;
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed)
        {
            HandleButtonPressed(MouseButton.Right, NativeCursor.GetPosition());
        }
        else if (props.IsLeftButtonPressed)
        {
            e.Pointer.Capture(this);
            HandleButtonPressed(MouseButton.Left, NativeCursor.GetPosition());
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerReleased(e);
        if (Session is not { Automated: false }) return;
        if (e.InitialPressMouseButton == MouseButton.Left)
        {
            e.Pointer.Capture(null);
            HandleButtonReleased(MouseButton.Left, NativeCursor.GetPosition());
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
        // Physical (virtual-screen) -> logical (this control). The ONLY conversion in the overlay.
        Rect L(double x, double y, double w, double h) => new((x - mon.Bounds.X) / scale, (y - mon.Bounds.Y) / scale, w / scale, h / scale);
        Rect LR(PxRect r) => L(r.X, r.Y, r.Width, r.Height);

        using (context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased, BitmapInterpolationMode = BitmapInterpolationMode.None }))
        {
            // 1. Frozen frame, 1:1 device pixels.
            context.DrawImage(slice, new Rect(0, 0, slice.PixelSize.Width, slice.PixelSize.Height), LR(mon.Bounds));

            // 2. Dim everything except the highlight.
            var hl = session.Highlight;
            var local = hl is { } h ? h.Intersect(mon.Bounds) : PxRect.Empty;
            if (local.IsEmpty)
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
                FillPx(context, _accent, L(r.X - 1, r.Y - 1, r.Width + 2, 1));
                FillPx(context, _accent, L(r.X - 1, r.Bottom, r.Width + 2, 1));
                FillPx(context, _accent, L(r.X - 1, r.Y, 1, r.Height));
                FillPx(context, _accent, L(r.Right, r.Y, 1, r.Height));
            }

            // 4. Crosshair, magnifier and readout (only on the cursor's monitor).
            if (session.HasCursor && mon.Bounds.Contains(session.Cursor))
            {
                var c = session.Cursor;
                FillPx(context, CrosshairBrush, L(mon.Bounds.X, c.Y, mon.Bounds.Width, 1));
                FillPx(context, CrosshairBrush, L(c.X, mon.Bounds.Y, 1, mon.Bounds.Height));
                DrawMagnifierAndReadout(context, session, slice, mon, scale, hl);
            }
        }

        if (_awaitFirstFrame)
        {
            _awaitFirstFrame = false;
            var compositor = ElementComposition.GetElementVisual(this)?.Compositor;
            if (compositor != null)
            {
                compositor.RequestCompositionBatchCommitAsync().Rendered
                    .ContinueWith(_ => FirstFramePresented?.Invoke(this, Timing.Now), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            else
            {
                FirstFramePresented?.Invoke(this, Timing.Now);
            }
        }
        Rendered?.Invoke(Timing.Ms(t0, Timing.Now));
    }

    private static void FillPx(DrawingContext ctx, IBrush brush, Rect r)
    {
        if (r.Width > 0 && r.Height > 0) ctx.DrawRectangle(brush, null, r);
    }

    private static void DrawMagnifierAndReadout(DrawingContext ctx, OverlaySession session, Bitmap slice, MonitorInfo mon, double scale, PxRect? hl)
    {
        const int cells = 15; // odd => a centre pixel
        int zoom = Math.Max(8, (int)Math.Round(8 * scale)); // device pixels per source pixel (>= 8x)
        int size = cells * zoom; // 120 device px at 100 %
        int gap = (int)Math.Round(24 * scale);
        var c = session.Cursor;

        int pillH = (int)Math.Round(44 * scale);
        int mx = c.X + gap, my = c.Y + gap;
        if (mx + size > mon.Bounds.Right) mx = c.X - gap - size;
        if (my + size + pillH + 6 > mon.Bounds.Bottom) my = c.Y - gap - size - pillH - 6;

        const double radius = 6;
        var magL = new Rect((mx - mon.Bounds.X) / scale, (my - mon.Bounds.Y) / scale, size / scale, size / scale);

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

        // Readout pill: W x H (physical px), then position and the centre pixel's colour.
        string dims = hl is { } m ? string.Create(CultureInfo.InvariantCulture, $"{m.Width} × {m.Height}") : "—";
        uint rgb = session.Frame.PixelAt(c.X, c.Y);
        string info = string.Create(CultureInfo.InvariantCulture, $"{c.X}, {c.Y}   #{rgb:X6}");
        var ftDims = new FormattedText(dims, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiTypefaceBold, 13, Brushes.White);
        var ftInfo = new FormattedText(info, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiTypeface, 11, InfoBrush);
        var pill = new Rect(magL.X, magL.Bottom + 6, magL.Width, pillH / scale);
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
