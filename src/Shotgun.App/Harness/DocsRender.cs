using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Shotgun.App.Theme;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Rendering;

namespace Shotgun.App.Harness;

/// <summary>
/// Off-screen rendering for the documentation pictures (<c>--docs-shots</c>): a visual into pixels with
/// <see cref="RenderTargetBitmap"/> (never a screen grab), and the stage the window pictures sit on, with the rounded
/// corners, the 1 px border and the soft shadow DWM would add on screen (DWM is not part of an off-screen render).
/// </summary>
internal static class DocsRender
{
    /// <summary>
    /// Lays out a control that is in no window and has no children (it draws everything in its own Render) at
    /// <paramref name="size"/> (DIP) and renders it. Rendered into a 96 DPI bitmap under an explicit scale transform:
    /// <see cref="RenderTargetBitmap.Render"/> at another DPI places the fills and images of a visual that is in no
    /// window right but draws its text and pen strokes scaled twice (FRICTION DS-1).
    /// </summary>
    public static PixelBuffer Rasterize(Control control, Size size, double scale)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.Measure(size);
        control.Arrange(new Rect(size));
        var px = new PixelSize((int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale));
        using var rtb = new RenderTargetBitmap(px, new Vector(96, 96));
        using (var ctx = rtb.CreateDrawingContext())
        using (ctx.PushTransform(Matrix.CreateScale(scale, scale)))
        using (ctx.PushClip(new Rect(size)))
        {
            control.Render(ctx);
        }
        return CopyOut(rtb, px);
    }

    /// <summary>Renders <paramref name="visual"/> (in a window or not) at <paramref name="scale"/> device pixels per DIP.</summary>
    public static PixelBuffer Capture(Visual visual, Size size, double scale)
    {
        ArgumentNullException.ThrowIfNull(visual);
        var px = new PixelSize((int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale));
        using var rtb = new RenderTargetBitmap(px, new Vector(96 * scale, 96 * scale));
        rtb.Render(visual);
        return CopyOut(rtb, px);
    }

    private static PixelBuffer CopyOut(RenderTargetBitmap rtb, PixelSize px)
    {
        var buffer = PixelBuffer.Allocate(new PxSize(px.Width, px.Height), clear: false);
        rtb.CopyPixels(new PixelRect(px), buffer.Address, buffer.Stride * buffer.Height, buffer.Stride);
        buffer.IsOpaque = AllOpaque(buffer);
        return buffer;
    }

    /// <summary>A bitmap of the buffer's pixels, 1:1 (caller owns it).</summary>
    public static WriteableBitmap ToBitmap(PixelBuffer pixels) => Thumbnail.Create(pixels, pixels.Width, pixels.Height);

    public static bool AllOpaque(PixelBuffer b)
    {
        ArgumentNullException.ThrowIfNull(b);
        for (int y = 0; y < b.Height; y++)
        {
            var row = b.Row(y);
            for (int i = 3; i < row.Length; i += 4)
            {
                if (row[i] != 255) return false;
            }
        }
        return true;
    }

    /// <summary>Writes an opaque picture as an RGB PNG (the app's own encoder). Returns the full path.</summary>
    public static string WritePng(PixelBuffer pixels, string dir, string name)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (!AllOpaque(pixels)) throw new HarnessException($"{name}: the picture is not opaque");
        pixels.IsOpaque = true;
        var path = Path.GetFullPath(Path.Combine(dir, name));
        File.WriteAllBytes(path, PngEncoder.EncodeBytes(pixels, PngEncoder.DefaultOptions));
        Log.Info($"docs-shots: wrote {name} ({pixels.Width} x {pixels.Height})");
        return path;
    }
}

/// <summary>One window (or the screen) placed on a picture, in DIPs of the picture.</summary>
/// <param name="Image">Its pixels at the picture's scale (not owned).</param>
/// <param name="Rect">Where its client area goes (DIP).</param>
/// <param name="Frame">Null: drawn as it is (the screen). Otherwise DWM's frame: rounded corners, the 1 px border
/// outside the client area in this colour, and a soft shadow.</param>
internal sealed record StageLayer(Bitmap Image, Rect Rect, Color? Frame);

/// <summary>
/// A picture: a flat stage colour (or the screen as its first layer) and window layers on it. Rendered off screen at the
/// pictures' scale; the window images are drawn 1:1 (one image pixel per device pixel, no filtering).
/// </summary>
internal sealed class StageScene : Control
{
    /// <summary>Windows 11 rounds top-level windows by 8 DIP.</summary>
    public const double CornerRadius = 8;

    private readonly Color _stage;
    private readonly IReadOnlyList<StageLayer> _layers;
    private readonly bool _darkStage;

    public StageScene(Color stage, IReadOnlyList<StageLayer> layers)
    {
        _stage = stage;
        _layers = layers;
        _darkStage = Palette.Luminance(stage) < 0.2;
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.DrawRectangle(new ImmutableSolidColorBrush(_stage), null, new Rect(Bounds.Size));
        foreach (var layer in _layers)
        {
            var src = new Rect(0, 0, layer.Image.PixelSize.Width, layer.Image.PixelSize.Height);
            if (layer.Frame is not { } border)
            {
                using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
                {
                    context.DrawImage(layer.Image, src, layer.Rect);
                }
                continue;
            }
            // DWM's frame is the client area plus a 1 px border (half a DIP at 2x): shadow and rounding go with it.
            double hair = 1 / DocsDesktop.Scale;
            var frame = new RoundedRect(layer.Rect.Inflate(hair), CornerRadius);
            var shadows = _darkStage
                ? new BoxShadows(new BoxShadow { OffsetY = 12, Blur = 40, Color = Color.FromArgb(0xA0, 0, 0, 0) }, [new BoxShadow { OffsetY = 2, Blur = 6, Color = Color.FromArgb(0x60, 0, 0, 0) }])
                : new BoxShadows(new BoxShadow { OffsetY = 12, Blur = 40, Color = Color.FromArgb(0x48, 0x1A, 0x22, 0x33) }, [new BoxShadow { OffsetY = 2, Blur = 6, Color = Color.FromArgb(0x2A, 0x1A, 0x22, 0x33) }]);
            context.DrawRectangle(new ImmutableSolidColorBrush(border), null, frame, shadows);
            using (context.PushClip(new RoundedRect(layer.Rect, CornerRadius - hair)))
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            {
                context.DrawImage(layer.Image, src, layer.Rect);
            }
        }
    }

    /// <summary>Renders a stage of <paramref name="size"/> DIP at the pictures' scale.</summary>
    public static PixelBuffer Render(Color stage, Size size, params StageLayer[] layers) =>
        DocsRender.Rasterize(new StageScene(stage, layers), size, DocsDesktop.Scale);
}
