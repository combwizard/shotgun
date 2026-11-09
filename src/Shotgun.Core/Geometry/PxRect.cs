namespace Shotgun.Core.Geometry;

/// <summary>
/// An axis-aligned rectangle in physical (device) pixels. <see cref="Right"/> and <see cref="Bottom"/> are
/// exclusive: the rectangle covers columns X .. Right-1 and rows Y .. Bottom-1. A rectangle with a non-positive
/// width or height is empty (<see cref="IsEmpty"/>); operations that produce no area return <see cref="Empty"/>.
/// </summary>
public readonly record struct PxRect(int X, int Y, int Width, int Height)
{
    public static PxRect Empty => default;

    public PxRect(PxPoint position, PxSize size) : this(position.X, position.Y, size.Width, size.Height) { }

    public int Right => X + Width;
    public int Bottom => Y + Height;
    public PxPoint Position => new(X, Y);
    public PxPoint TopLeft => new(X, Y);
    public PxSize Size => new(Width, Height);
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public long Area => IsEmpty ? 0 : (long)Width * Height;

    /// <summary>Centre pixel (rounded towards the top-left for even sizes).</summary>
    public PxPoint Center => new(X + Width / 2, Y + Height / 2);

    /// <summary>Rectangle from exclusive edges; empty if right &lt;= left or bottom &lt;= top.</summary>
    public static PxRect FromEdges(int left, int top, int right, int bottom) =>
        right <= left || bottom <= top ? Empty : new PxRect(left, top, right - left, bottom - top);

    /// <summary>
    /// The rectangle spanned by two pixels, inclusive of both (dragging from a to b selects both end pixels).
    /// </summary>
    public static PxRect FromCorners(PxPoint a, PxPoint b)
    {
        int x0 = Math.Min(a.X, b.X), y0 = Math.Min(a.Y, b.Y);
        int x1 = Math.Max(a.X, b.X), y1 = Math.Max(a.Y, b.Y);
        return new PxRect(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    public bool Contains(PxPoint p) => !IsEmpty && p.X >= X && p.X < Right && p.Y >= Y && p.Y < Bottom;

    public bool Contains(PxRect r) => !IsEmpty && !r.IsEmpty && r.X >= X && r.Y >= Y && r.Right <= Right && r.Bottom <= Bottom;

    public bool Intersects(PxRect r) => !IsEmpty && !r.IsEmpty && r.X < Right && X < r.Right && r.Y < Bottom && Y < r.Bottom;

    /// <summary>Overlap of the two rectangles, or <see cref="Empty"/>.</summary>
    public PxRect Intersect(PxRect r) =>
        Intersects(r) ? FromEdges(Math.Max(X, r.X), Math.Max(Y, r.Y), Math.Min(Right, r.Right), Math.Min(Bottom, r.Bottom)) : Empty;

    /// <summary>Smallest rectangle containing both. An empty operand is ignored.</summary>
    public PxRect Union(PxRect r)
    {
        if (IsEmpty) return r;
        if (r.IsEmpty) return this;
        return FromEdges(Math.Min(X, r.X), Math.Min(Y, r.Y), Math.Max(Right, r.Right), Math.Max(Bottom, r.Bottom));
    }

    public PxRect Offset(int dx, int dy) => this with { X = X + dx, Y = Y + dy };

    /// <summary>Splits into <paramref name="parts"/> full-width horizontal bands of nearly equal height that exactly cover the rectangle.</summary>
    public IReadOnlyList<PxRect> SplitIntoRows(int parts)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(parts, 1);
        parts = Math.Min(parts, Math.Max(1, Height));
        var bands = new PxRect[parts];
        for (int i = 0; i < parts; i++)
        {
            int y0 = Y + (int)((long)Height * i / parts), y1 = Y + (int)((long)Height * (i + 1) / parts);
            bands[i] = FromEdges(X, y0, Right, y1);
        }
        return bands;
    }

    /// <summary>Grows (or shrinks, for negative d) every side by d pixels.</summary>
    public PxRect Inflate(int d) => new(X - d, Y - d, Width + 2 * d, Height + 2 * d);

    /// <summary>The point clamped into the rectangle (onto its last row/column at the far edges).</summary>
    public PxPoint Clamp(PxPoint p) =>
        IsEmpty ? Position : new PxPoint(Math.Clamp(p.X, X, Right - 1), Math.Clamp(p.Y, Y, Bottom - 1));

    /// <summary>Squared distance from the point to the nearest pixel of the rectangle (0 inside).</summary>
    public long DistanceSquared(PxPoint p)
    {
        var c = Clamp(p);
        long dx = c.X - p.X, dy = c.Y - p.Y;
        return dx * dx + dy * dy;
    }

    public override string ToString() => $"{X},{Y} {Width}x{Height}";
}
