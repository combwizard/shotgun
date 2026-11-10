using Shotgun.Core.Geometry;

namespace Shotgun.Core.Imaging;

/// <summary>
/// Pixelate (V1.md 1.4): the area is cut into a grid of blocks; every block becomes the mean of the ORIGINAL source
/// pixels it covers. Reading only the source makes the redaction independent of anything drawn under it, and the
/// exported image keeps nothing but the means: irreversible.
/// </summary>
public static class PixelateMath
{
    /// <summary>The pixel area a pixelate rectangle covers: rounded to whole pixels and clipped to the image.</summary>
    public static PxRect Area(RectD rect, PxSize imageSize) =>
        PxRect.FromEdges((int)Math.Round(rect.X), (int)Math.Round(rect.Y), (int)Math.Round(rect.Right), (int)Math.Round(rect.Bottom))
            .Intersect(new PxRect(PxPoint.Origin, imageSize));

    /// <summary>
    /// Blocks of <paramref name="area"/> (row-major) that tile it exactly. Each axis gets as many blocks of at least
    /// <paramref name="block"/> pixels as fit, and the remainder is spread over them one pixel each (from the
    /// top-left), so no block is ever narrower than <paramref name="block"/>: a thin leftover column of 1-15 pixels
    /// would be a mean of so few source pixels that it barely redacts anything (a 161 px wide area at 16 px blocks
    /// left a 1 px column, i.e. the original pixels). Only an axis shorter than <paramref name="block"/> has a
    /// shorter block: the whole axis, one block.
    /// </summary>
    public static IEnumerable<PxRect> Blocks(PxRect area, int block)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(block, 1);
        if (area.IsEmpty) yield break;
        var cols = Split(area.X, area.Width, block);
        var rows = Split(area.Y, area.Height, block);
        foreach (var (y, h) in rows)
        {
            foreach (var (x, w) in cols) yield return new PxRect(x, y, w, h);
        }
    }

    /// <summary>One axis: floor(length / block) blocks (at least one), the remainder spread one pixel each from the start.</summary>
    internal static IReadOnlyList<(int Start, int Length)> Split(int start, int length, int block)
    {
        int n = Math.Max(1, length / block);
        int size = length / n, extra = length % n;
        var parts = new (int, int)[n];
        int at = start;
        for (int i = 0; i < n; i++)
        {
            int len = size + (i < extra ? 1 : 0);
            parts[i] = (at, len);
            at += len;
        }
        return parts;
    }

    /// <summary>
    /// Mean colour (0xFFRRGGBB, opaque) of <paramref name="block"/> in <paramref name="source"/>, rounded to nearest. A
    /// non-opaque source is first flattened on white (premultiplied: c + (255 - a)), like the rest of the render.
    /// </summary>
    public static uint MeanColor(PixelBuffer source, PxRect block)
    {
        ArgumentNullException.ThrowIfNull(source);
        long sb = 0, sg = 0, sr = 0;
        long n = (long)block.Width * block.Height;
        if (n <= 0) return 0xFFFFFFFFu;
        bool opaque = source.IsOpaque;
        for (int y = block.Y; y < block.Bottom; y++)
        {
            var row = source.Row(y).Slice(block.X * 4, block.Width * 4);
            for (int i = 0; i < row.Length; i += 4)
            {
                int pad = opaque ? 0 : 255 - row[i + 3];
                sb += row[i] + pad;
                sg += row[i + 1] + pad;
                sr += row[i + 2] + pad;
            }
        }
        uint b = (uint)((sb + n / 2) / n), g = (uint)((sg + n / 2) / n), r = (uint)((sr + n / 2) / n);
        return 0xFF000000u | (r << 16) | (g << 8) | b;
    }
}
