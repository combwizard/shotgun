namespace Shotgun.Core.Geometry;

/// <summary>
/// A point in physical (device) pixels. In virtual-screen space the origin is the primary monitor's top-left,
/// so coordinates can be negative. Physical pixels are the only unit Core knows; UI code converts to logical
/// units exactly once, at its render boundary.
/// </summary>
public readonly record struct PxPoint(int X, int Y)
{
    public static PxPoint Origin => default;

    public PxPoint Offset(int dx, int dy) => new(X + dx, Y + dy);

    public override string ToString() => $"{X},{Y}";
}
