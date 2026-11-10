using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using SkiaSharp;

namespace Shotgun.Rendering;

/// <summary>
/// Draws one annotation of each kind onto a canvas in capture pixels: the per-kind half of
/// <see cref="SkiaImageRenderer"/>. It implements <see cref="IAnnotationVisitor{T}"/>, so a new annotation kind does not
/// build until it is painted here (never a "not supported" in the middle of a draw). Its footprint (the pixels a draw
/// may touch) is declared by the kind itself in Core and must cover everything drawn here; the region tests check it.
///
/// Geometry rules that keep edges crisp: rectangles, highlighters and pixelate areas sit on whole pixels and the
/// rectangle stroke is inset by half its (whole-pixel) width, so its edges fall on pixel boundaries.
/// </summary>
internal sealed class AnnotationPainter(SKCanvas canvas, RenderScene scene, TextEngine text) : IAnnotationVisitor<bool>
{
    /// <summary>1-based number of the step being drawn (the renderer counts every step in z-order, drawn or not).</summary>
    public int StepNumber { get; set; }

    private double Scale => scene.UnitScale;

    private int Width(Annotation a) => StyleMetrics.StrokeWidth(a.Style.Size, Scale);

    private static SKColor ColorOf(Annotation a) => new(a.Style.Color.Value);

    public bool Visit(RectangleAnnotation a)
    {
        var o = AnnotationGeometry.RoundToPx(a.Rect);
        if (o.IsEmpty) return true;
        int w = Width(a);
        var color = ColorOf(a);
        if (o.Width <= 2 * w || o.Height <= 2 * w)
        {
            using var fill = new SKPaint { Color = color, IsAntialias = false, Style = SKPaintStyle.Fill };
            canvas.DrawRect(SKRect.Create(o.X, o.Y, o.Width, o.Height), fill);
            return true;
        }
        using var paint = Stroke(color, w);
        paint.StrokeJoin = SKStrokeJoin.Miter; // square corners: the outer edge is exactly the rectangle
        float inset = w / 2f;
        canvas.DrawRect(SKRect.Create(o.X + inset, o.Y + inset, o.Width - w, o.Height - w), paint);
        return true;
    }

    public bool Visit(EllipseAnnotation a)
    {
        var o = AnnotationGeometry.RoundToPx(a.Rect);
        if (o.IsEmpty) return true;
        int w = Width(a);
        using var paint = Stroke(ColorOf(a), w);
        float inset = w / 2f;
        canvas.DrawOval(SKRect.Create(o.X + inset, o.Y + inset, Math.Max(0, o.Width - w), Math.Max(0, o.Height - w)), paint);
        return true;
    }

    public bool Visit(LineAnnotation a)
    {
        using var paint = Stroke(ColorOf(a), Width(a));
        paint.StrokeCap = SKStrokeCap.Round;
        canvas.DrawLine(P(a.Tail), P(a.Tip), paint);
        return true;
    }

    public bool Visit(ArrowAnnotation a)
    {
        var d = a.Tip - a.Tail;
        double len = d.Length;
        if (len < 0.5) return true;
        int w = Width(a);
        var color = ColorOf(a);
        var dir = d * (1 / len);
        var perp = new PointD(-dir.Y, dir.X);
        var (headLen, headWidth) = StyleMetrics.ArrowHead(w, Scale);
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
            canvas.DrawLine(P(a.Tail), P(notch + dir * (w * 0.5)), paint);
        }
        using var path = new SKPath();
        path.MoveTo(P(tip));
        path.LineTo(P(left));
        path.LineTo(P(notch));
        path.LineTo(P(right));
        path.Close();
        using var fill = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.StrokeAndFill, StrokeWidth = Math.Max(1f, w / 3f), StrokeJoin = SKStrokeJoin.Round };
        canvas.DrawPath(path, fill);
        return true;
    }

    public bool Visit(PenAnnotation a)
    {
        var pts = a.Points;
        if (pts.IsDefaultOrEmpty) return true;
        int w = Width(a);
        var color = ColorOf(a);
        if (pts.Length == 1)
        {
            using var dot = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Fill };
            canvas.DrawCircle(P(pts[0]), w / 2f, dot);
            return true;
        }
        using var path = new SKPath();
        path.MoveTo(P(pts[0]));
        for (int i = 1; i < pts.Length - 1; i++)
        {
            path.QuadTo(P(pts[i]), P(PointD.Mid(pts[i], pts[i + 1])));
        }
        path.LineTo(P(pts[^1]));
        using var paint = Stroke(color, w);
        canvas.DrawPath(path, paint);
        return true;
    }

    public bool Visit(HighlighterAnnotation a)
    {
        var o = AnnotationGeometry.RoundToPx(a.Rect);
        // A marker, not paint: the ink (white and black swatches map to a yellow and a grey marker, see
        // EditorPalette.HighlighterInk) is lightened 35 % towards white, then multiplied, so white paper takes a light
        // tint and dark text under it stays dark.
        var ink = EditorPalette.HighlighterInk(a.Style.Color);
        static byte Lift(byte v) => (byte)(v + (255 - v) * 35 / 100);
        var marker = new SKColor(Lift(ink.R), Lift(ink.G), Lift(ink.B));
        using var paint = new SKPaint { Color = marker, BlendMode = SKBlendMode.Multiply, IsAntialias = false, Style = SKPaintStyle.Fill };
        canvas.DrawRect(SKRect.Create(o.X, o.Y, o.Width, o.Height), paint);
        return true;
    }

    public bool Visit(TextAnnotation a)
    {
        DrawText(a.Text, a.Origin, (float)StyleMetrics.FontSize(a.Style.Size, Scale), ColorOf(a));
        return true;
    }

    public bool Visit(StepAnnotation a)
    {
        float r = (float)StyleMetrics.StepRadius(a.Style.Size, Scale);
        var center = P(a.Center);
        using (var fill = new SKPaint { Color = ColorOf(a).WithAlpha(255), IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            canvas.DrawCircle(center, r, fill);
        }
        string label = StepNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        float size = r * (label.Length >= 3 ? 0.78f : label.Length == 2 ? 0.98f : 1.15f);
        var layout = text.Layout(label, size);
        var ink = layout.InkBounds;
        if (ink.IsEmpty) return true;
        var origin = new PointD(center.X - ink.MidX, center.Y - ink.MidY);
        var textColor = a.Style.Color.Luminance > 0.62 ? new SKColor(0x1A, 0x1A, 0x1A) : SKColors.White;
        DrawText(label, origin, size, textColor);
        return true;
    }

    public bool Visit(PixelateAnnotation a)
    {
        var area = PixelateMath.Area(a.Rect, scene.Source.Size);
        if (area.IsEmpty) return true;
        int block = StyleMetrics.PixelateBlock(a.Style.Size, Scale);
        // The clip in canvas coordinates (a sparse-canvas tile is drawn translated, SkiaImageRenderer.RenderTile). Local
        // bounds may be outset by a pixel; that only lets a block through that the clip then cuts away.
        var clip = canvas.LocalClipBounds;
        var visible = area.Intersect(PxRect.FromEdges((int)Math.Floor(clip.Left), (int)Math.Floor(clip.Top), (int)Math.Ceiling(clip.Right), (int)Math.Ceiling(clip.Bottom)));
        if (visible.IsEmpty) return true;
        using var paint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill, BlendMode = SKBlendMode.Src };
        foreach (var b in PixelateMath.Blocks(area, block))
        {
            if (!b.Intersects(visible)) continue;
            paint.Color = new SKColor(PixelateMath.MeanColor(scene.Source, b)); // mean of the FULL block, original pixels only
            canvas.DrawRect(SKRect.Create(b.X, b.Y, b.Width, b.Height), paint);
        }
        return true;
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

    private void DrawText(string s, PointD origin, float size, SKColor color)
    {
        if (s.Length == 0) return;
        var layout = text.Layout(s, size);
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
            if (blob != null) canvas.DrawText(blob, 0, 0, paint);
        }
    }
}
