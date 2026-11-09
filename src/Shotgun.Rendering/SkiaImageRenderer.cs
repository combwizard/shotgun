using System.Runtime.CompilerServices;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using SkiaSharp;

namespace Shotgun.Rendering;

/// <summary>
/// The one renderer for screen and export (V1.md 2.3), on Skia's CPU raster backend. The canvas is rendered in
/// fixed 256-pixel tiles: the source pixels (copied byte for byte; a non-opaque source is flattened on white), then
/// every annotation whose footprint touches the tile, in z-order, clipped to the tile. The transform is always the
/// identity in capture pixels and the clip is always one whole tile, so re-rendering any set of tiles produces
/// exactly the pixels of a full render (unit-tested).
///
/// Geometry rules that keep edges crisp: rectangles, highlighters and pixelate areas sit on whole pixels and the
/// rectangle stroke is inset by half its (whole-pixel) width, so its edges fall on pixel boundaries.
/// </summary>
public sealed class SkiaImageRenderer : IImageRenderer, IDisposable
{
    private static readonly SKSamplingOptions Exact = new(SKFilterMode.Nearest, SKMipmapMode.None);
    private readonly ConditionalWeakTable<Annotation, Footprints> _footprints = [];

    public SkiaImageRenderer() : this(new TextEngine()) { }

    public SkiaImageRenderer(TextEngine text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
    }

    /// <summary>The text engine the renderer draws with (also the editor's <see cref="ITextMeasurer"/>).</summary>
    public TextEngine Text { get; }

    /// <summary>Tile edge in pixels. Tiles are aligned to the canvas origin.</summary>
    public const int Tile = 256;

    public int TileSize => Tile;

    /// <summary>The smallest union of whole tiles covering <paramref name="region"/> (clipped to the canvas).</summary>
    public static PxRect AlignToTiles(PxRect region, PxSize canvas)
    {
        var r = region.Intersect(new PxRect(PxPoint.Origin, canvas));
        if (r.IsEmpty) return PxRect.Empty;
        int x0 = r.X / Tile * Tile, y0 = r.Y / Tile * Tile;
        int x1 = Math.Min(canvas.Width, (r.Right + Tile - 1) / Tile * Tile), y1 = Math.Min(canvas.Height, (r.Bottom + Tile - 1) / Tile * Tile);
        return PxRect.FromEdges(x0, y0, x1, y1);
    }

    public void RenderRegion(RenderScene scene, PixelBuffer canvas, PxRect region)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(canvas);
        var src = scene.Source;
        if (canvas.Size != src.Size) throw new ArgumentException($"canvas {canvas.Size} != source {src.Size}", nameof(canvas));
        // Skia's anti-aliased scan conversion depends on the clip rectangle (the same path clipped differently can
        // differ by a few levels at some pixels; FRICTION P2-8), so the clip is always exactly one tile.
        region = AlignToTiles(region, src.Size);
        if (region.IsEmpty) return;

        var info = new SKImageInfo(canvas.Width, canvas.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info, canvas.Address, canvas.Stride) ?? throw new InvalidOperationException("SKSurface.Create failed");
        var c = surface.Canvas;

        // 1. Base: the source, flattened on white (byte copy for opaque captures).
        if (src.IsOpaque)
        {
            src.CopyTo(region, canvas, region.TopLeft);
        }
        else
        {
            c.Save();
            c.ClipRect(SKRect.Create(region.X, region.Y, region.Width, region.Height), SKClipOperation.Intersect, antialias: false);
            c.Clear(SKColors.White);
            var srcInfo = new SKImageInfo(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var pixmap = new SKPixmap(srcInfo, src.Address, src.Stride);
            using var image = SKImage.FromPixels(pixmap);
            var r = SKRect.Create(region.X, region.Y, region.Width, region.Height);
            c.DrawImage(image, r, r, Exact, paint: null);
            c.Restore();
        }
        if (scene.Annotations.Count == 0)
        {
            c.Flush();
            return;
        }

        // 2. Annotations in z-order, one tile at a time (step numbers count every step, drawn or not).
        for (int ty = region.Y; ty < region.Bottom; ty += Tile)
        {
            for (int tx = region.X; tx < region.Right; tx += Tile)
            {
                var tile = PxRect.FromEdges(tx, ty, Math.Min(tx + Tile, region.Right), Math.Min(ty + Tile, region.Bottom));
                bool clipped = false;
                int step = 0;
                foreach (var a in scene.Annotations)
                {
                    if (a is StepAnnotation) step++;
                    if (!Touches(a, scene.UnitScale, tile)) continue;
                    if (!clipped)
                    {
                        c.Save();
                        c.ClipRect(SKRect.Create(tile.X, tile.Y, tile.Width, tile.Height), SKClipOperation.Intersect, antialias: false);
                        clipped = true;
                    }
                    Draw(c, a, scene, step);
                }
                if (clipped) c.Restore();
            }
        }
        c.Flush();
    }

    public IReadOnlyList<PxRect> Footprint(Annotation annotation, double unitScale)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        var f = _footprints.GetValue(annotation, _ => new Footprints());
        if (f.Rects == null || f.Scale != unitScale)
        {
            f.Rects = ComputeFootprint(annotation, unitScale);
            f.Scale = unitScale;
            var b = PxRect.Empty;
            foreach (var r in f.Rects) b = b.Union(r);
            f.Bounds = b;
        }
        return f.Rects;
    }

    public IReadOnlyList<PxRect>? ChangeFootprint(Annotation before, Annotation after, double unitScale)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        // A pen stroke growing at its end: only the geometry from the first differing point (minus the two segments
        // whose curves depend on it) changes. Caps, joins and anti-aliasing stay within half a width + 2 px of it.
        if (before is PenAnnotation p0 && after is PenAnnotation p1 && p0.Style == p1.Style && !p0.Points.IsDefaultOrEmpty && !p1.Points.IsDefaultOrEmpty)
        {
            int n = Math.Min(p0.Points.Length, p1.Points.Length);
            int k = 0;
            while (k < n && p0.Points[k] == p1.Points[k]) k++;
            if (k < 3) return null;
            int from = k - 2;
            double pad = StyleMetrics.StrokeWidth(p1.Style.Size, unitScale) / 2.0 + 2;
            var box = RectD.Bounds(p0.Points.Skip(from)).Union(RectD.Bounds(p1.Points.Skip(from))).Inflate(pad);
            return [box.ToPxRectOutside()];
        }
        return null;
    }

    private bool Touches(Annotation a, double unitScale, PxRect region)
    {
        Footprint(a, unitScale);
        var f = _footprints.GetValue(a, _ => new Footprints());
        if (!f.Bounds.Intersects(region)) return false;
        foreach (var r in f.Rects!)
        {
            if (r.Intersects(region)) return true;
        }
        return false;
    }

    private sealed class Footprints
    {
        public IReadOnlyList<PxRect>? Rects;
        public double Scale;
        public PxRect Bounds;
    }

    // ------------------------------------------------------------------ footprints

    private List<PxRect> ComputeFootprint(Annotation a, double s)
    {
        int w = StyleMetrics.StrokeWidth(a.Style.Size, s);
        switch (a)
        {
            case RectangleAnnotation r:
            {
                var o = ToPx(r.Rect).Inflate(1);
                if (o.Width <= 4 * (w + 2) || o.Height <= 4 * (w + 2)) return [o];
                int b = w + 2;
                return
                [
                    new PxRect(o.X, o.Y, o.Width, b),
                    new PxRect(o.X, o.Bottom - b, o.Width, b),
                    new PxRect(o.X, o.Y + b, b, o.Height - 2 * b),
                    new PxRect(o.Right - b, o.Y + b, b, o.Height - 2 * b),
                ];
            }
            case EllipseAnnotation e:
                return [ToPx(e.Rect).Inflate(2)];
            case HighlighterAnnotation h:
                return [ToPx(h.Rect)];
            case PixelateAnnotation p:
                return [ToPx(p.Rect)];
            case LineAnnotation l:
                return [RectD.FromPoints(l.Tail, l.Tip).Inflate(w / 2.0 + 2).ToPxRectOutside()];
            case ArrowAnnotation ar:
            {
                var (len, width) = StyleMetrics.ArrowHead(w, s);
                return [RectD.FromPoints(ar.Tail, ar.Tip).Inflate(Math.Max(len, width) + w + 2).ToPxRectOutside()];
            }
            case PenAnnotation pen:
            {
                if (pen.Points.IsDefaultOrEmpty) return [];
                double pad = w / 2.0 + 2;
                // Chunks of the stroke: a long diagonal stroke dirties a band, not its whole bounding box.
                const int chunk = 24;
                var list = new List<PxRect>();
                for (int i = 0; i < pen.Points.Length; i += chunk)
                {
                    int from = Math.Max(0, i - 1), to = Math.Min(pen.Points.Length, i + chunk + 1);
                    list.Add(RectD.Bounds(pen.Points.Skip(from).Take(to - from)).Inflate(pad).ToPxRectOutside());
                }
                return list;
            }
            case TextAnnotation t:
            {
                if (t.Text.Length == 0) return [];
                var layout = Text.Layout(t.Text, (float)StyleMetrics.FontSize(t.Style.Size, s));
                var box = new RectD(t.Origin.X, t.Origin.Y, layout.Info.Width, layout.Info.Height);
                var ink = layout.InkBounds;
                if (!ink.IsEmpty) box = box.Union(RectD.FromEdges(t.Origin.X + ink.Left, t.Origin.Y + ink.Top, t.Origin.X + ink.Right, t.Origin.Y + ink.Bottom));
                return [box.Inflate(2).ToPxRectOutside()];
            }
            case StepAnnotation st:
            {
                double r = StyleMetrics.StepRadius(st.Style.Size, s);
                return [new RectD(st.Center.X - r, st.Center.Y - r, 2 * r, 2 * r).Inflate(2).ToPxRectOutside()];
            }
            default:
                throw new NotSupportedException(a.Kind);
        }
    }

    private static PxRect ToPx(RectD r) => PxRect.FromEdges((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Right), (int)Math.Round(r.Bottom));

    // ------------------------------------------------------------------ drawing

    private void Draw(SKCanvas c, Annotation a, RenderScene scene, int stepNumber)
    {
        double s = scene.UnitScale;
        int w = StyleMetrics.StrokeWidth(a.Style.Size, s);
        var color = new SKColor(a.Style.Color.Value);
        switch (a)
        {
            case RectangleAnnotation r:
                DrawRectangle(c, ToPx(r.Rect), w, color);
                break;
            case EllipseAnnotation e:
            {
                var o = ToPx(e.Rect);
                if (o.IsEmpty) break;
                using var paint = Stroke(color, w);
                float inset = w / 2f;
                c.DrawOval(SKRect.Create(o.X + inset, o.Y + inset, Math.Max(0, o.Width - w), Math.Max(0, o.Height - w)), paint);
                break;
            }
            case LineAnnotation l:
            {
                using var paint = Stroke(color, w);
                paint.StrokeCap = SKStrokeCap.Round;
                c.DrawLine(P(l.Tail), P(l.Tip), paint);
                break;
            }
            case ArrowAnnotation ar:
                DrawArrow(c, ar, w, s, color);
                break;
            case PenAnnotation pen:
                DrawPen(c, pen, w, color);
                break;
            case HighlighterAnnotation h:
            {
                var o = ToPx(h.Rect);
                // A marker, not paint: the colour is lightened 35 % towards white, then multiplied, so white paper takes
                // a light tint and dark text under it stays dark.
                static byte Lift(byte v) => (byte)(v + (255 - v) * 35 / 100);
                var marker = new SKColor(Lift(color.Red), Lift(color.Green), Lift(color.Blue));
                using var paint = new SKPaint { Color = marker, BlendMode = SKBlendMode.Multiply, IsAntialias = false, Style = SKPaintStyle.Fill };
                c.DrawRect(SKRect.Create(o.X, o.Y, o.Width, o.Height), paint);
                break;
            }
            case TextAnnotation t:
                DrawText(c, t.Text, t.Origin, (float)StyleMetrics.FontSize(t.Style.Size, s), color);
                break;
            case StepAnnotation st:
                DrawStep(c, st, stepNumber, s, color);
                break;
            case PixelateAnnotation px:
                DrawPixelate(c, px, scene);
                break;
            default:
                throw new NotSupportedException(a.Kind);
        }
    }

    private static SKPoint P(PointD p) => new((float)p.X, (float)p.Y);

    private static SKPaint Stroke(SKColor color, int width) => new()
    {
        Color = color,
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = width,
        StrokeJoin = SKStrokeJoin.Round,
        StrokeCap = SKStrokeCap.Round,
    };

    private static void DrawRectangle(SKCanvas c, PxRect o, int w, SKColor color)
    {
        if (o.IsEmpty) return;
        if (o.Width <= 2 * w || o.Height <= 2 * w)
        {
            using var fill = new SKPaint { Color = color, IsAntialias = false, Style = SKPaintStyle.Fill };
            c.DrawRect(SKRect.Create(o.X, o.Y, o.Width, o.Height), fill);
            return;
        }
        using var paint = Stroke(color, w);
        paint.StrokeJoin = SKStrokeJoin.Miter; // square corners: the outer edge is exactly the rectangle
        float inset = w / 2f;
        c.DrawRect(SKRect.Create(o.X + inset, o.Y + inset, o.Width - w, o.Height - w), paint);
    }

    private static void DrawArrow(SKCanvas c, ArrowAnnotation a, int w, double s, SKColor color)
    {
        var d = a.Tip - a.Tail;
        double len = d.Length;
        if (len < 0.5) return;
        var dir = d * (1 / len);
        var perp = new PointD(-dir.Y, dir.X);
        var (headLen, headWidth) = StyleMetrics.ArrowHead(w, s);
        if (headLen > len * 0.6)
        {
            double k = len * 0.6 / headLen;
            headLen *= k;
            headWidth *= k;
        }
        var tip = a.Tip;
        var baseCenter = tip - dir * headLen;
        var notch = tip - dir * (headLen * 0.78);
        var left = baseCenter + perp * (headWidth / 2);
        var right = baseCenter - perp * (headWidth / 2);

        using (var paint = Stroke(color, w))
        {
            paint.StrokeCap = SKStrokeCap.Round;
            c.DrawLine(P(a.Tail), P(notch + dir * (w * 0.5)), paint);
        }
        using var path = new SKPath();
        path.MoveTo(P(tip));
        path.LineTo(P(left));
        path.LineTo(P(notch));
        path.LineTo(P(right));
        path.Close();
        using var fill = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.StrokeAndFill, StrokeWidth = Math.Max(1f, w / 3f), StrokeJoin = SKStrokeJoin.Round };
        c.DrawPath(path, fill);
    }

    private static void DrawPen(SKCanvas c, PenAnnotation pen, int w, SKColor color)
    {
        var pts = pen.Points;
        if (pts.IsDefaultOrEmpty) return;
        if (pts.Length == 1)
        {
            using var dot = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Fill };
            c.DrawCircle(P(pts[0]), w / 2f, dot);
            return;
        }
        using var path = new SKPath();
        path.MoveTo(P(pts[0]));
        for (int i = 1; i < pts.Length - 1; i++)
        {
            path.QuadTo(P(pts[i]), P(PointD.Mid(pts[i], pts[i + 1])));
        }
        path.LineTo(P(pts[^1]));
        using var paint = Stroke(color, w);
        c.DrawPath(path, paint);
    }

    private void DrawText(SKCanvas c, string text, PointD origin, float size, SKColor color)
    {
        if (text.Length == 0) return;
        var layout = Text.Layout(text, size);
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        foreach (var run in layout.Runs)
        {
            using var font = TextEngine.NewFont(run.Typeface, run.Size);
            using var builder = new SKTextBlobBuilder();
            var buffer = builder.AllocatePositionedRun(font, run.Glyphs.Length);
            var glyphs = buffer.Glyphs;
            var positions = buffer.Positions;
            for (int i = 0; i < run.Glyphs.Length; i++)
            {
                glyphs[i] = run.Glyphs[i];
                positions[i] = new SKPoint((float)(origin.X + run.Positions[i].X), (float)(origin.Y + run.Positions[i].Y));
            }
            using var blob = builder.Build();
            if (blob != null) c.DrawText(blob, 0, 0, paint);
        }
    }

    private void DrawStep(SKCanvas c, StepAnnotation st, int number, double s, SKColor color)
    {
        float r = (float)StyleMetrics.StepRadius(st.Style.Size, s);
        var center = P(st.Center);
        using (var fill = new SKPaint { Color = color.WithAlpha(255), IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            c.DrawCircle(center, r, fill);
        }
        string label = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        float size = r * (label.Length >= 3 ? 0.78f : label.Length == 2 ? 0.98f : 1.15f);
        var layout = Text.Layout(label, size);
        var ink = layout.InkBounds;
        if (ink.IsEmpty) return;
        var origin = new PointD(center.X - ink.MidX, center.Y - ink.MidY);
        var textColor = st.Style.Color.Luminance > 0.62 ? new SKColor(0x1A, 0x1A, 0x1A) : SKColors.White;
        DrawText(c, label, origin, size, textColor);
    }

    private static void DrawPixelate(SKCanvas c, PixelateAnnotation p, RenderScene scene)
    {
        var area = PixelateMath.Area(p.Rect, scene.Source.Size);
        if (area.IsEmpty) return;
        int block = StyleMetrics.PixelateBlock(p.Style.Size, scene.UnitScale);
        var clip = c.DeviceClipBounds;
        var visible = area.Intersect(PxRect.FromEdges(clip.Left, clip.Top, clip.Right, clip.Bottom));
        if (visible.IsEmpty) return;
        using var paint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill, BlendMode = SKBlendMode.Src };
        foreach (var b in PixelateMath.Blocks(area, block))
        {
            if (!b.Intersects(visible)) continue;
            paint.Color = new SKColor(PixelateMath.MeanColor(scene.Source, b)); // mean of the FULL block, original pixels only
            c.DrawRect(SKRect.Create(b.X, b.Y, b.Width, b.Height), paint);
        }
    }

    public void Dispose() => Text.Dispose();
}
