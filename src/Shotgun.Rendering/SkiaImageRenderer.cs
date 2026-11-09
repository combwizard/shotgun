using Shotgun.Core.Imaging;
using SkiaSharp;

namespace Shotgun.Rendering;

/// <summary>
/// Renders the final image with Skia's CPU raster backend: white background, the cropped source drawn 1:1 with
/// nearest-neighbour sampling (so source pixels pass through bit-exact), then (phase 2) the annotations. The
/// editor displays exactly this output, and export encodes exactly this output.
/// </summary>
public sealed class SkiaImageRenderer : IImageRenderer
{
    private static readonly SKSamplingOptions Exact = new(SKFilterMode.Nearest, SKMipmapMode.None);

    public PixelBuffer Render(RenderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var src = request.Source;
        var crop = request.Crop;
        if (crop.IsEmpty) throw new ArgumentException("empty crop", nameof(request));
        if (!new Core.Geometry.PxRect(0, 0, src.Width, src.Height).Contains(crop))
            throw new ArgumentException($"crop {crop} outside source {src.Size}", nameof(request));

        var dst = PixelBuffer.Allocate(crop.Size, clear: false);
        try
        {
            // Captures are opaque; declaring the source Opaque makes Skia ignore its alpha bytes entirely.
            var srcInfo = new SKImageInfo(src.Width, src.Height, SKColorType.Bgra8888, src.IsOpaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
            using var srcPixmap = new SKPixmap(srcInfo, src.Address, src.Stride);
            using var srcImage = SKImage.FromPixels(srcPixmap); // wraps, no copy

            var dstInfo = new SKImageInfo(crop.Width, crop.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var surface = SKSurface.Create(dstInfo, dst.Address, dst.Stride) ?? throw new InvalidOperationException("SKSurface.Create failed"))
            {
                var canvas = surface.Canvas;
                canvas.Clear(SKColors.White); // flattened on white
                canvas.DrawImage(srcImage, SKRect.Create(crop.X, crop.Y, crop.Width, crop.Height),
                    SKRect.Create(0, 0, crop.Width, crop.Height), Exact, paint: null);
                canvas.Flush();
            }
            dst.IsOpaque = true;
            return dst;
        }
        catch
        {
            dst.Dispose();
            throw;
        }
    }
}
