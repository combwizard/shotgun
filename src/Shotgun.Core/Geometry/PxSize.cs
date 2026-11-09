namespace Shotgun.Core.Geometry;

/// <summary>A size in physical (device) pixels.</summary>
public readonly record struct PxSize(int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public long Area => IsEmpty ? 0 : (long)Width * Height;

    public override string ToString() => $"{Width}x{Height}";
}
