using Shotgun.Core.Geometry;

namespace Shotgun.Core.Imaging;

/// <summary>
/// Pixelate (V1.md 1.4): the area is cut into blocks aligned to its top-left corner; every block becomes the mean of
/// the ORIGINAL source pixels it covers (partial blocks at the right / bottom edge average what they cover). Reading
/// only the source makes the redaction independent of anything drawn under it, and the exported image keeps nothing
/// but the means: irreversible.
/// </summary>
public static class PixelateMath
{
    /// <summary>The pixel area a pixelate rectangle covers: rounded to whole pixels and clipped to the image.</summary>
    public static PxRect Area(RectD rect, PxSize imageSize) =>
        PxRect.FromEdges((int)Math.Round(rect.X), (int)Math.Round(rect.Y), (int)Math.Round(rect.Right), (int)Math.Round(rect.Bottom))
            .Intersect(new PxRect(PxPoint.Origin, imageSize));

    /// <summary>Blocks of <paramref name="area"/> (row-major), each at most <paramref name="block"/> x <paramref name="block"/>.</summary>
    public static IEnumerable<PxRect> Blocks(PxRect area, int block)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(block, 1);
        for (int y = area.Y; y < area.Bottom; y += block)
        {
            for (int x = area.X; x < area.Right; x += block)
            {
                yield return PxRect.FromEdges(x, y, Math.Min(x + block, area.Right), Math.Min(y + block, area.Bottom));
            }
        }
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
