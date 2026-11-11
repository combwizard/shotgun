using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Shotgun.App;

/// <summary>
/// Draws the app icon procedurally (no binary art in the repo): a rounded square in the Shotgun accent (the dark
/// theme's, like the overlay frame: the icon does not change with the app theme; docs/SETTINGS.md 5.1) with a capture
/// frame (corner brackets) and a crosshair in TextOnAccent. Anti-aliased by coverage; rendered at 32 px for the tray.
/// </summary>
internal static class TrayIconRenderer
{
    private static WindowIcon? s_icon;
    private static Bitmap? s_bitmap;

    /// <summary>Shared tray / window / taskbar icon.</summary>
    public static WindowIcon AppIcon => s_icon ??= new WindowIcon(Create(32));

    /// <summary>The same icon as a bitmap (32 px, shown at 16 DIP in toasts and the Settings header: crisp up to 200 %).</summary>
    public static Bitmap AppIconBitmap => s_bitmap ??= Create(32);

    public static Bitmap Create(int n) => Create(n, App.Theme.FixedAccent, App.Theme.DarkPalette.TextOnAccent);

    public static unsafe Bitmap Create(int n, Color fill, Color glyph)
    {
        var wb = new WriteableBitmap(new PixelSize(n, n), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var fb = wb.Lock();
        var p = (uint*)fb.Address;
        int stride = fb.RowBytes / 4;
        double u = n / 32.0; // design grid is 32 x 32
        const int ss = 4;    // 4x4 supersampling for smooth edges
        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x < n; x++)
            {
                int bg = 0, fg = 0;
                for (int sy = 0; sy < ss; sy++)
                {
                    for (int sx = 0; sx < ss; sx++)
                    {
                        double gx = (x + (sx + 0.5) / ss) / u, gy = (y + (sy + 0.5) / ss) / u; // design coordinates
                        if (!InRoundedSquare(gx, gy)) continue;
                        bg++;
                        if (IsGlyph(gx, gy)) fg++;
                    }
                }
                double a = bg / (double)(ss * ss), w = bg == 0 ? 0 : fg / (double)bg;
                // Blend the glyph over the fill, then premultiply by coverage.
                double r = (fill.R * (1 - w) + glyph.R * w) * a, g = (fill.G * (1 - w) + glyph.G * w) * a, b = (fill.B * (1 - w) + glyph.B * w) * a;
                p[y * stride + x] = ((uint)Math.Round(a * 255) << 24) | ((uint)Math.Round(r) << 16) | ((uint)Math.Round(g) << 8) | (uint)Math.Round(b);
            }
        }
        return wb;
    }

    private static bool InRoundedSquare(double x, double y)
    {
        const double inset = 1, radius = 7;
        double l = inset, t = inset, r = 32 - inset, btm = 32 - inset;
        if (x < l || x > r || y < t || y > btm) return false;
        double cx = Math.Clamp(x, l + radius, r - radius), cy = Math.Clamp(y, t + radius, btm - radius);
        return (x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius;
    }

    private static bool IsGlyph(double x, double y)
    {
        // Corner brackets of a capture frame (8..24), 2 units thick, 6 units long.
        bool Bracket(double cx, double cy, int dx, int dy)
        {
            double fx = dx > 0 ? x - cx : cx - x, fy = dy > 0 ? y - cy : cy - y;
            return (fx is >= 0 and < 6 && fy is >= 0 and < 2) || (fy is >= 0 and < 6 && fx is >= 0 and < 2);
        }
        if (Bracket(8, 8, 1, 1) || Bracket(24, 8, -1, 1) || Bracket(8, 24, 1, -1) || Bracket(24, 24, -1, -1)) return true;
        // Crosshair in the middle.
        bool h = y is >= 15 and < 17 && x is >= 12 and < 20;
        bool v = x is >= 15 and < 17 && y is >= 12 and < 20;
        return h || v;
    }
}
