namespace Shotgun.Core.Geometry;

/// <summary>A point in image pixels with sub-pixel precision (pointer positions at a scaled view, shape geometry).</summary>
public readonly record struct PointD(double X, double Y)
{
    public static PointD Zero => default;

    public double Length => Math.Sqrt(X * X + Y * Y);

    public static PointD operator +(PointD a, PointD b) => new(a.X + b.X, a.Y + b.Y);

    public static PointD operator -(PointD a, PointD b) => new(a.X - b.X, a.Y - b.Y);

    public static PointD operator *(PointD a, double k) => new(a.X * k, a.Y * k);

    public static PointD Add(PointD a, PointD b) => a + b;

    public static PointD Subtract(PointD a, PointD b) => a - b;

    public static PointD Multiply(PointD a, double k) => a * k;

    public static double Distance(PointD a, PointD b) => (a - b).Length;

    public static PointD Mid(PointD a, PointD b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    /// <summary>Rounds to the nearest whole pixel coordinate (shape corners are kept on the pixel grid: crisp edges).</summary>
    public PointD Round() => new(Math.Round(X), Math.Round(Y));

    public override string ToString() => FormattableString.Invariant($"({X:0.##}, {Y:0.##})");
}

/// <summary>An axis-aligned rectangle in image pixels (double precision). Width and height are never negative.</summary>
public readonly record struct RectD
{
    public RectD(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = Math.Max(0, width);
        Height = Math.Max(0, height);
    }

    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public PointD TopLeft => new(X, Y);
    public PointD BottomRight => new(Right, Bottom);
    public PointD Center => new(X + Width / 2, Y + Height / 2);
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>The rectangle spanned by two corners, in any order.</summary>
    public static RectD FromPoints(PointD a, PointD b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    public static RectD FromEdges(double left, double top, double right, double bottom) => new(left, top, right - left, bottom - top);

    public static RectD FromPx(PxRect r) => new(r.X, r.Y, r.Width, r.Height);

    public bool Contains(PointD p) => p.X >= X && p.X <= Right && p.Y >= Y && p.Y <= Bottom;

    public RectD Inflate(double d) => new(X - d, Y - d, Width + 2 * d, Height + 2 * d);

    public RectD Offset(double dx, double dy) => new(X + dx, Y + dy, Width, Height);

    public RectD Union(RectD r) => FromEdges(Math.Min(X, r.X), Math.Min(Y, r.Y), Math.Max(Right, r.Right), Math.Max(Bottom, r.Bottom));

    /// <summary>Corners rounded to whole pixels (crisp, pixel-aligned shapes).</summary>
    public RectD Round() => FromEdges(Math.Round(X), Math.Round(Y), Math.Round(Right), Math.Round(Bottom));

    /// <summary>Smallest pixel rectangle covering this one (floor / ceiling of the edges).</summary>
    public PxRect ToPxRectOutside() =>
        PxRect.FromEdges((int)Math.Floor(X), (int)Math.Floor(Y), (int)Math.Ceiling(Right), (int)Math.Ceiling(Bottom));

    /// <summary>Bounding box of a set of points.</summary>
    public static RectD Bounds(IEnumerable<PointD> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        bool any = false;
        foreach (var p in points)
        {
            any = true;
            x0 = Math.Min(x0, p.X);
            y0 = Math.Min(y0, p.Y);
            x1 = Math.Max(x1, p.X);
            y1 = Math.Max(y1, p.Y);
        }
        return any ? FromEdges(x0, y0, x1, y1) : default;
    }

    public override string ToString() => FormattableString.Invariant($"{X:0.##},{Y:0.##} {Width:0.##}x{Height:0.##}");
}

/// <summary>Shift-constraints for drawing tools (V1.md 1.4: square, circle, 45 degrees).</summary>
public static class Constrain
{
    /// <summary>Moves <paramref name="p"/> so the rectangle from <paramref name="anchor"/> is a square (the longer side wins).</summary>
    public static PointD Square(PointD anchor, PointD p)
    {
        double dx = p.X - anchor.X, dy = p.Y - anchor.Y;
        double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
        return new PointD(anchor.X + (dx < 0 ? -side : side), anchor.Y + (dy < 0 ? -side : side));
    }

    /// <summary>Snaps the direction from <paramref name="anchor"/> to the nearest multiple of 45 degrees, keeping the length.</summary>
    public static PointD Angle45(PointD anchor, PointD p)
    {
        var d = p - anchor;
        double len = d.Length;
        if (len == 0) return p;
        double step = Math.PI / 4;
        double angle = Math.Round(Math.Atan2(d.Y, d.X) / step) * step;
        double cx = Math.Cos(angle), cy = Math.Sin(angle);
        // Exact axis / diagonal directions (cos(pi/2) is 6e-17, not 0).
        cx = Math.Abs(cx) < 1e-12 ? 0 : cx;
        cy = Math.Abs(cy) < 1e-12 ? 0 : cy;
        return new PointD(anchor.X + cx * len, anchor.Y + cy * len);
    }

    /// <summary>Distance from <paramref name="p"/> to the segment <paramref name="a"/>-<paramref name="b"/>.</summary>
    public static double DistanceToSegment(PointD p, PointD a, PointD b)
    {
        var ab = b - a;
        double len2 = ab.X * ab.X + ab.Y * ab.Y;
        if (len2 == 0) return PointD.Distance(p, a);
        double t = Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / len2, 0, 1);
        return PointD.Distance(p, a + ab * t);
    }
}
