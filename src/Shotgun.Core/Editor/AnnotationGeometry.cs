using Shotgun.Core.Geometry;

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
/// Editing geometry shared by every kind (the per-kind geometry is on the annotation types): picking the annotation
/// under the pointer, rectangle handles and rectangle resizing. Pure functions over the immutable model (unit-tested).
/// </summary>
public static class AnnotationGeometry
{
    /// <summary>The topmost annotation under <paramref name="p"/>, or null.</summary>
    public static Annotation? HitTop(IReadOnlyList<Annotation> annotations, PointD p, HitContext context)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        for (int i = annotations.Count - 1; i >= 0; i--)
        {
            if (annotations[i].HitTest(p, context)) return annotations[i];
        }
        return null;
    }

    /// <summary>
    /// The topmost text annotation under <paramref name="p"/>, whatever lies above it, or null. Editing text (a
    /// click with the Text tool, a double-click with Select) must reach a label even under a highlighter or a box.
    /// </summary>
    public static TextAnnotation? HitTopText(IReadOnlyList<Annotation> annotations, PointD p, HitContext context)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        for (int i = annotations.Count - 1; i >= 0; i--)
        {
            if (annotations[i] is TextAnnotation t && t.HitTest(p, context)) return t;
        }
        return null;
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

    public static bool IsWest(HandleKind h) => h is HandleKind.West or HandleKind.NorthWest or HandleKind.SouthWest;

    public static bool IsEast(HandleKind h) => h is HandleKind.East or HandleKind.NorthEast or HandleKind.SouthEast;

    public static bool IsNorth(HandleKind h) => h is HandleKind.North or HandleKind.NorthWest or HandleKind.NorthEast;

    public static bool IsSouth(HandleKind h) => h is HandleKind.South or HandleKind.SouthWest or HandleKind.SouthEast;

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

    /// <summary>The pixel rectangle of a whole-pixel shape (edges rounded to the nearest pixel).</summary>
    public static PxRect RoundToPx(RectD r) =>
        PxRect.FromEdges((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Right), (int)Math.Round(r.Bottom));
}
