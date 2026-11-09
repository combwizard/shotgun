using System.Collections.Immutable;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;

namespace Shotgun.Core.Editor;

/// <summary>Selection handles. Rect-like annotations have eight, segments two, text and steps none (move only).</summary>
public enum HandleKind
{
    None,
    NorthWest,
    North,
    NorthEast,
    East,
    SouthEast,
    South,
    SouthWest,
    West,
    Tail,
    Tip,
}

/// <summary>
/// Geometry of annotations for editing: selection bounds, hit testing, handles, move and resize. Pure functions over
/// the immutable model (unit-tested); the renderer draws, this decides what the pointer touches.
/// </summary>
public static class AnnotationGeometry
{
    /// <summary>The box the selection frame is drawn around (image px).</summary>
    public static RectD Bounds(Annotation annotation, double unitScale, ITextMeasurer text)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        ArgumentNullException.ThrowIfNull(text);
        switch (annotation)
        {
            case IRectAnnotation r:
                return r.Rect;
            case ISegmentAnnotation s:
                return RectD.FromPoints(s.Tail, s.Tip);
            case PenAnnotation p:
                return p.Points.IsDefaultOrEmpty ? default : RectD.Bounds(p.Points).Inflate(StyleMetrics.StrokeWidth(p.Style.Size, unitScale) / 2.0);
            case TextAnnotation t:
                var layout = text.Measure(t.Text, t.Style.Size, unitScale);
                return new RectD(t.Origin.X, t.Origin.Y, Math.Max(layout.Width, 1), layout.Height);
            case StepAnnotation st:
                double r0 = StyleMetrics.StepRadius(st.Style.Size, unitScale);
                return new RectD(st.Center.X - r0, st.Center.Y - r0, 2 * r0, 2 * r0);
            default:
                throw new NotSupportedException(annotation.Kind);
        }
    }

    /// <summary>Does a click at <paramref name="p"/> (tolerance in image px) touch the annotation?</summary>
    public static bool HitTest(Annotation annotation, PointD p, double tolerance, double unitScale, ITextMeasurer text)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        double half = StyleMetrics.StrokeWidth(annotation.Style.Size, unitScale) / 2.0;
        switch (annotation)
        {
            case EllipseAnnotation e:
            {
                var r = e.Rect.Inflate(tolerance);
                double rx = r.Width / 2, ry = r.Height / 2;
                if (rx <= 0 || ry <= 0) return false;
                double nx = (p.X - r.Center.X) / rx, ny = (p.Y - r.Center.Y) / ry;
                return nx * nx + ny * ny <= 1;
            }
            case IRectAnnotation r:
                return r.Rect.Inflate(tolerance).Contains(p);
            case ArrowAnnotation a:
            {
                double headLen = StyleMetrics.ArrowHead(StyleMetrics.StrokeWidth(a.Style.Size, unitScale), unitScale).Length;
                return Constrain.DistanceToSegment(p, a.Tail, a.Tip) <= half + tolerance || PointD.Distance(p, a.Tip) <= headLen * 0.6 + tolerance;
            }
            case ISegmentAnnotation s:
                return Constrain.DistanceToSegment(p, s.Tail, s.Tip) <= half + tolerance;
            case PenAnnotation pen:
            {
                var pts = pen.Points;
                if (pts.IsDefaultOrEmpty) return false;
                if (pts.Length == 1) return PointD.Distance(p, pts[0]) <= half + tolerance;
                for (int i = 1; i < pts.Length; i++)
                {
                    if (Constrain.DistanceToSegment(p, pts[i - 1], pts[i]) <= half + tolerance) return true;
                }
                return false;
            }
            case TextAnnotation:
                return Bounds(annotation, unitScale, text).Inflate(tolerance).Contains(p);
            case StepAnnotation st:
                return PointD.Distance(p, st.Center) <= StyleMetrics.StepRadius(st.Style.Size, unitScale) + tolerance;
            default:
                return false;
        }
    }

    /// <summary>The topmost annotation under <paramref name="p"/>, or null.</summary>
    public static Annotation? HitTop(IReadOnlyList<Annotation> annotations, PointD p, double tolerance, double unitScale, ITextMeasurer text)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        for (int i = annotations.Count - 1; i >= 0; i--)
        {
            if (HitTest(annotations[i], p, tolerance, unitScale, text)) return annotations[i];
        }
        return null;
    }

    /// <summary>Handles of an annotation and where they are (image px).</summary>
    public static IReadOnlyList<(HandleKind Kind, PointD Position)> Handles(Annotation annotation, double unitScale, ITextMeasurer text)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        switch (annotation)
        {
            case ISegmentAnnotation s:
                return [(HandleKind.Tail, s.Tail), (HandleKind.Tip, s.Tip)];
            case IRectAnnotation or PenAnnotation:
                return RectHandles(Bounds(annotation, unitScale, text));
            default:
                return [];
        }
    }

    /// <summary>Eight handles of a rectangle, clockwise from the top-left corner.</summary>
    public static IReadOnlyList<(HandleKind Kind, PointD Position)> RectHandles(RectD r) =>
    [
        (HandleKind.NorthWest, new PointD(r.X, r.Y)),
        (HandleKind.North, new PointD(r.Center.X, r.Y)),
        (HandleKind.NorthEast, new PointD(r.Right, r.Y)),
        (HandleKind.East, new PointD(r.Right, r.Center.Y)),
        (HandleKind.SouthEast, new PointD(r.Right, r.Bottom)),
        (HandleKind.South, new PointD(r.Center.X, r.Bottom)),
        (HandleKind.SouthWest, new PointD(r.X, r.Bottom)),
        (HandleKind.West, new PointD(r.X, r.Center.Y)),
    ];

    /// <summary>The handle within <paramref name="radius"/> of <paramref name="p"/> (nearest wins), or None.</summary>
    public static HandleKind HandleAt(IReadOnlyList<(HandleKind Kind, PointD Position)> handles, PointD p, double radius)
    {
        ArgumentNullException.ThrowIfNull(handles);
        var best = HandleKind.None;
        double bestD = radius;
        foreach (var (kind, pos) in handles)
        {
            double d = PointD.Distance(pos, p);
            if (d <= bestD)
            {
                bestD = d;
                best = kind;
            }
        }
        return best;
    }

    /// <summary>
    /// Resizes by dragging <paramref name="handle"/> to <paramref name="p"/>. Rectangles keep the opposite edge or
    /// corner, may flip, and stay on whole pixels; <paramref name="constrain"/> (Shift) keeps corner drags square and
    /// segment ends on 45 degrees. A pen stroke scales its points within its bounding box.
    /// </summary>
    public static Annotation Resize(Annotation original, HandleKind handle, PointD p, bool constrain, double unitScale, ITextMeasurer text)
    {
        ArgumentNullException.ThrowIfNull(original);
        switch (original)
        {
            case ISegmentAnnotation s when handle is HandleKind.Tail:
                return s.WithEnds(constrain ? Constrain.Angle45(s.Tip, p) : p, s.Tip);
            case ISegmentAnnotation s when handle is HandleKind.Tip:
                return s.WithEnds(s.Tail, constrain ? Constrain.Angle45(s.Tail, p) : p);
            case IRectAnnotation r:
                return r.WithRect(ResizeRect(r.Rect, handle, p, constrain).Round());
            case PenAnnotation pen when !pen.Points.IsDefaultOrEmpty:
            {
                var from = RectD.Bounds(pen.Points);
                var to = ResizeRect(from, handle, p, constrain);
                double sx = from.Width > 0 ? to.Width / from.Width : 1, sy = from.Height > 0 ? to.Height / from.Height : 1;
                // A flipped drag mirrors the stroke; ResizeRect normalises, so detect the flip from the handle side.
                bool flipX = IsWest(handle) ? p.X > from.Right : IsEast(handle) && p.X < from.X;
                bool flipY = IsNorth(handle) ? p.Y > from.Bottom : IsSouth(handle) && p.Y < from.Y;
                var pts = pen.Points.Select(q => new PointD(
                    flipX ? to.Right - (q.X - from.X) * sx : to.X + (q.X - from.X) * sx,
                    flipY ? to.Bottom - (q.Y - from.Y) * sy : to.Y + (q.Y - from.Y) * sy)).ToImmutableArray();
                return pen with { Points = pts };
            }
            default:
                return original;
        }
    }

    private static bool IsWest(HandleKind h) => h is HandleKind.West or HandleKind.NorthWest or HandleKind.SouthWest;

    private static bool IsEast(HandleKind h) => h is HandleKind.East or HandleKind.NorthEast or HandleKind.SouthEast;

    private static bool IsNorth(HandleKind h) => h is HandleKind.North or HandleKind.NorthWest or HandleKind.NorthEast;

    private static bool IsSouth(HandleKind h) => h is HandleKind.South or HandleKind.SouthWest or HandleKind.SouthEast;

    /// <summary>Moves the edges named by <paramref name="handle"/> to <paramref name="p"/>; the result is normalised.</summary>
    public static RectD ResizeRect(RectD r, HandleKind handle, PointD p, bool constrain)
    {
        double l = r.X, t = r.Y, rt = r.Right, b = r.Bottom;
        if (IsWest(handle)) l = p.X;
        if (IsEast(handle)) rt = p.X;
        if (IsNorth(handle)) t = p.Y;
        if (IsSouth(handle)) b = p.Y;
        if (constrain && handle is HandleKind.NorthWest or HandleKind.NorthEast or HandleKind.SouthEast or HandleKind.SouthWest)
        {
            var anchor = new PointD(IsWest(handle) ? r.Right : r.X, IsNorth(handle) ? r.Bottom : r.Y);
            var q = Constrain.Square(anchor, new PointD(IsWest(handle) ? l : rt, IsNorth(handle) ? t : b));
            return RectD.FromPoints(anchor, q);
        }
        return RectD.FromPoints(new PointD(l, t), new PointD(rt, b));
    }
}
