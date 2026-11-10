using System.Runtime.Intrinsics;
using Shotgun.Core.Geometry;

namespace Shotgun.Core.Imaging;

/// <summary>
/// Copies a mapped BGRA8 capture surface (any row pitch, any <see cref="SurfaceRotation"/>) upright into its place in
/// the frozen frame, with alpha forced to 255, exactly as the GDI path leaves its tiles.
/// </summary>
public static class SurfaceCopy
{
    /// <summary>Rows per parallel band: large enough that scheduling is noise, small enough to spread a 4K surface.</summary>
    public const int BandRows = 96;

    /// <summary>Copies rows <paramref name="y0"/>..<paramref name="y1"/> (desktop orientation).</summary>
    public static unsafe void CopyBgra8Rows(nint surface, int pitch, PxSize desktop, SurfaceRotation rotation, PixelBuffer dst, PxPoint at, int y0, int y1)
    {
        ArgumentNullException.ThrowIfNull(dst);
        CheckTarget(dst, at, desktop, y0, y1);
        byte* sBase = (byte*)surface;
        byte* dBase = (byte*)dst.Address;
        for (int y = y0; y < y1; y++)
        {
            uint* d = (uint*)(dBase + (long)(at.Y + y) * dst.Stride + (long)at.X * 4);
            if (rotation == SurfaceRotation.Identity)
            {
                CopyOpaque((uint*)(sBase + (long)y * pitch), d, desktop.Width);
                continue;
            }
            var (start, step) = RotationMapping.RowWalk(rotation, desktop, y, pitch, 4);
            byte* s = sBase + start;
            for (int x = 0; x < desktop.Width; x++, s += step) d[x] = *(uint*)s | 0xFF000000u;
        }
    }

    /// <summary><see cref="CopyBgra8Rows"/> for the whole surface, split into row bands over the thread pool.</summary>
    public static void CopyBgra8(nint surface, int pitch, PxSize desktop, SurfaceRotation rotation, PixelBuffer dst, PxPoint at, int maxParallelism = -1) =>
        ForEachBand(desktop.Height, maxParallelism, (y0, y1) => CopyBgra8Rows(surface, pitch, desktop, rotation, dst, at, y0, y1));

    /// <summary>Runs <paramref name="rows"/> over bands of <see cref="BandRows"/> rows; inline when only one band or parallelism 1.</summary>
    public static void ForEachBand(int height, int maxParallelism, Action<int, int> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int bands = (height + BandRows - 1) / BandRows;
        if (bands <= 1 || maxParallelism == 1)
        {
            rows(0, height);
            return;
        }
        Parallel.For(0, bands, new ParallelOptions { MaxDegreeOfParallelism = maxParallelism }, i => rows(i * BandRows, Math.Min(height, (i + 1) * BandRows)));
    }

    internal static void CheckTarget(PixelBuffer dst, PxPoint at, PxSize desktop, int y0, int y1)
    {
        if (!new PxRect(PxPoint.Origin, dst.Size).Contains(new PxRect(at, desktop)))
            throw new ArgumentOutOfRangeException(nameof(at), at, $"a {desktop} surface does not fit {dst.Size} at {at}");
        if (y0 < 0 || y1 > desktop.Height || y0 > y1) throw new ArgumentOutOfRangeException(nameof(y0), $"rows {y0}..{y1} outside 0..{desktop.Height}");
    }

    /// <summary>Copies a row and forces alpha to 255 (8 pixels per op with AVX2).</summary>
    private static unsafe void CopyOpaque(uint* src, uint* dst, int count)
    {
        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            var alpha = Vector256.Create(0xFF000000u);
            for (; i <= count - 8; i += 8) Vector256.Store(Vector256.Load(src + i) | alpha, dst + i);
        }
        for (; i < count; i++) dst[i] = src[i] | 0xFF000000u;
    }
}
