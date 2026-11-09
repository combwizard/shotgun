using Shotgun.Core.Geometry;

namespace Shotgun.Core.Imaging;

/// <summary>
/// A deterministic, desktop-like synthetic image (V1.md 3: test evidence must never show the real desktop): a soft
/// gradient background tiled with light "windows" that have title bars, lines of dark "text", a one-pixel
/// checkerboard (catches any resampling) and saturated swatches. The colour of a pixel depends only on its
/// virtual-screen position, so every monitor's slice of a synthetic frame is consistent, and runs are reproducible.
/// </summary>
public static class TestPattern
{
    private const int CellW = 640, CellH = 420;

    /// <summary>The pattern colour (0xFFRRGGBB) at virtual-screen pixel (x, y).</summary>
    public static uint At(int x, int y)
    {
        int cx = Mod(x, CellW), cy = Mod(y, CellH);
        int cellX = FloorDiv(x, CellW), cellY = FloorDiv(y, CellH);
        uint hash = Hash(cellX, cellY);

        // Background gradient.
        uint r = (uint)(32 + Mod(x, 1024) / 8), g = (uint)(64 + Mod(y, 768) / 6), b = (uint)(150 + (hash & 0x3F));

        // A "window" card per cell.
        if (cx is >= 36 and < 596 && cy is >= 30 and < 380)
        {
            int wx = cx - 36, wy = cy - 30;
            if (wy < 30)
            {
                (r, g, b) = (232u, 234u, 238u); // title bar
                if (wx is >= 12 and < 120 && wy is >= 11 and < 19) (r, g, b) = (60u, 60u, 70u);
                if (wx >= 520 && wy is >= 10 and < 20 && Mod(wx, 14) < 10) (r, g, b) = (120u, 120u, 130u);
            }
            else
            {
                (r, g, b) = (250u, 250u, 250u);
                int line = (wy - 44) / 18, inLine = (wy - 44) % 18;
                int lineLen = 120 + (int)((Hash(cellX * 31 + line, cellY) >> 3) % 360);
                if (wy >= 44 && line < 12 && inLine < 9 && wx is >= 20 && wx < 20 + lineLen && Mod(wx, 37) < 31)
                {
                    (r, g, b) = line == 0 ? (16u, 110u, 190u) : (40u, 40u, 48u); // a link-blue heading, then dark text
                }
                if (wx is >= 380 and < 540 && wy is >= 200 and < 320)
                {
                    // One-pixel checkerboard and three swatches.
                    if (wy < 260) (r, g, b) = ((wx + wy) & 1) == 0 ? (0u, 0u, 0u) : (255u, 255u, 255u);
                    else if (wx < 433) (r, g, b) = (232u, 17u, 35u);
                    else if (wx < 486) (r, g, b) = (22u, 198u, 12u);
                    else (r, g, b) = (255u, 185u, 0u);
                }
            }
        }
        return 0xFF000000u | (r << 16) | (g << 8) | b;
    }

    /// <summary>Fills <paramref name="buffer"/> (whose pixel (0,0) is virtual-screen <paramref name="origin"/>) with the pattern.</summary>
    public static void Fill(PixelBuffer buffer, PxPoint origin)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        int w = buffer.Width;
        Parallel.For(0, buffer.Height, y =>
        {
            var row = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(buffer.Row(y));
            for (int x = 0; x < w; x++) row[x] = At(origin.X + x, origin.Y + y);
        });
        buffer.IsOpaque = true;
    }

    /// <summary>A new opaque buffer of the pattern at <paramref name="region"/> (virtual-screen coordinates).</summary>
    public static PixelBuffer Create(PxRect region)
    {
        var b = PixelBuffer.Allocate(region.Size, clear: false);
        Fill(b, region.TopLeft);
        return b;
    }

    private static int Mod(int v, int m) => ((v % m) + m) % m;

    private static int FloorDiv(int v, int m) => v >= 0 ? v / m : -((-v + m - 1) / m);

    private static uint Hash(int a, int b)
    {
        unchecked
        {
            uint h = (uint)a * 0x9E3779B1u ^ (uint)b * 0x85EBCA77u;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            return h;
        }
    }
}
