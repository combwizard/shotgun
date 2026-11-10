using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Shotgun.Core.Imaging;

namespace Shotgun.App;

/// <summary>Small previews for toasts: an area-averaged downscale (up to 4x4 samples per pixel), never an upscale.</summary>
internal static class Thumbnail
{
    /// <summary>
    /// A bitmap of the image fitted into <paramref name="maxWidth"/> x <paramref name="maxHeight"/> physical px. A 4K
    /// capture costs well under a millisecond (only the sampled pixels are read). Caller owns the bitmap.
    /// </summary>
    public static unsafe WriteableBitmap Create(PixelBuffer source, int maxWidth, int maxHeight)
    {
        ArgumentNullException.ThrowIfNull(source);
        double k = Math.Min(1.0, Math.Min((double)maxWidth / source.Width, (double)maxHeight / source.Height));
        int w = Math.Max(1, (int)Math.Round(source.Width * k)), h = Math.Max(1, (int)Math.Round(source.Height * k));
        var bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var fb = bmp.Lock();
        var src = (byte*)source.Address;
        double sx = (double)source.Width / w, sy = (double)source.Height / h;
        int nx = Math.Clamp((int)Math.Ceiling(sx), 1, 4), ny = Math.Clamp((int)Math.Ceiling(sy), 1, 4);
        for (int y = 0; y < h; y++)
        {
            var row = (uint*)((byte*)fb.Address + (long)y * fb.RowBytes);
            for (int x = 0; x < w; x++)
            {
                uint b = 0, g = 0, r = 0, a = 0;
                for (int j = 0; j < ny; j++)
                {
                    int py = Math.Min(source.Height - 1, (int)((y + (j + 0.5) / ny) * sy));
                    var srow = src + (long)py * source.Stride;
                    for (int i = 0; i < nx; i++)
                    {
                        int px = Math.Min(source.Width - 1, (int)((x + (i + 0.5) / nx) * sx));
                        var p = srow + px * 4;
                        b += p[0];
                        g += p[1];
                        r += p[2];
                        a += p[3];
                    }
                }
                uint n = (uint)(nx * ny);
                row[x] = (b / n) | (g / n) << 8 | (r / n) << 16 | (a / n) << 24;
            }
        }
        return bmp;
    }
}
