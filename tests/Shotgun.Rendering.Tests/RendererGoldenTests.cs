using System.Runtime.CompilerServices;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;

namespace Shotgun.Rendering.Tests;

/// <summary>
/// Golden-image tests on synthetic images (never live-desktop captures). A golden file is compared pixel for pixel;
/// set SHOTGUN_UPDATE_GOLDEN=1 to (re)write it after an intended rendering change, then review the PNG.
/// </summary>
public sealed class RendererGoldenTests
{
    /// <summary>
    /// A deterministic, opaque test card: colour gradients, a 1-px checkerboard (catches any resampling), hard
    /// diagonal edges and single-pixel dots at the borders (catches off-by-one crops). Odd size on purpose.
    /// </summary>
    internal static PixelBuffer SyntheticCard(int w = 257, int h = 193)
    {
        var px = PixelBuffer.Allocate(new PxSize(w, h));
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                uint r = (uint)(x * 255 / (w - 1)), g = (uint)(y * 255 / (h - 1)), b = (uint)((x ^ y) & 0xFF);
                if (x is >= 40 and < 120 && y is >= 30 and < 90 && ((x + y) & 1) == 0) (r, g, b) = (255, 255, 255);  // checkerboard
                if (Math.Abs(x - 2 * y + 60) < 2) (r, g, b) = (0, 0, 0);                                                // diagonal
                if ((x % 50 == 0) && (y % 50 == 0)) (r, g, b) = (255, 0, 255);                                          // dots
                px.SetPixel(x, y, 0xFF000000u | (r << 16) | (g << 8) | b);
            }
        }
        px.IsOpaque = true;
        return px;
    }

    private static readonly PxRect GoldenCrop = new(31, 17, 160, 120);

    /// <summary>One renderer (and text engine) for the whole test class run.</summary>
    internal static SkiaImageRenderer Renderer { get; } = new();

    [Fact]
    public void Crop_render_matches_the_golden_image()
    {
        using var source = SyntheticCard();
        using var rendered = ImageComposer.RenderFinal(Renderer, new RenderScene(source, [], 1), GoldenCrop);

        // 1. Independent of any file: an un-annotated render is the source crop, bit for bit.
        using (var expected = source.Copy(GoldenCrop))
        {
            Assert.Equal(0, rendered.CountDifferentPixels(expected));
        }
        Assert.True(rendered.IsOpaque);

        // 2. Against the checked-in golden image.
        var golden = GoldenPath("render_crop_synthetic.png");
        if (Environment.GetEnvironmentVariable("SHOTGUN_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllBytes(golden, PngEncoder.EncodeBytes(rendered, PngEncoder.DefaultOptions));
        }
        Assert.True(File.Exists(golden), $"golden image missing: {golden} (run the tests once with SHOTGUN_UPDATE_GOLDEN=1, then review it)");
        using var goldenPixels = PngDecoder.Decode(golden);
        Assert.Equal(rendered.Size, goldenPixels.Size);
        long diff = rendered.CountDifferentPixels(goldenPixels);
        if (diff != 0)
        {
            var actualPath = Path.Combine(Path.GetTempPath(), "render_crop_synthetic.actual.png");
            File.WriteAllBytes(actualPath, PngEncoder.EncodeBytes(rendered, PngEncoder.DefaultOptions));
            Assert.Fail($"{diff} pixels differ from {golden}; actual written to {actualPath}");
        }
    }

    [Fact]
    public void Png_round_trip_is_lossless_and_opaque_images_are_written_as_rgb()
    {
        using var source = SyntheticCard();
        var png = PngEncoder.EncodeBytes(source, PngEncoder.DefaultOptions);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A], png[..8]);
        Assert.Equal(2, png[25]); // IHDR colour type 2 = truecolour without alpha
        using var decoded = PngDecoder.Decode(png);
        Assert.True(decoded.ContentEquals(source));
    }

    [Fact]
    public void Encoder_keeps_the_pixels_it_was_given()
    {
        using var source = SyntheticCard(16, 16);
        var encoded = new PngEncoder().Encode(source);
        Assert.Same(source, encoded.Pixels);
        Assert.Equal(".png", encoded.FileExtension);
        Assert.Equal(new PxSize(16, 16), encoded.Size);
    }

    [Fact]
    public void Transparent_source_pixels_are_flattened_on_white()
    {
        using var source = PixelBuffer.Allocate(new PxSize(4, 4)); // all zero = transparent premultiplied
        source.SetPixel(1, 1, 0xFF102030);
        source.SetPixel(2, 2, 0x80000000); // 50 % black, premultiplied
        source.IsOpaque = false;
        using var r = ImageComposer.RenderFinal(Renderer, new RenderScene(source, [], 1), new PxRect(0, 0, 4, 4));
        Assert.Equal(0xFFFFFFFFu, r.GetPixel(0, 0));
        Assert.Equal(0xFF102030u, r.GetPixel(1, 1));
        uint mid = r.GetPixel(2, 2);
        Assert.Equal(0xFFu, mid >> 24);
        Assert.InRange(mid & 0xFF, 0x7Eu, 0x81u); // ~half grey
    }

    [Fact]
    public void Crop_outside_the_source_is_rejected()
    {
        using var source = SyntheticCard(10, 10);
        var scene = new RenderScene(source, [], 1);
        Assert.Throws<ArgumentException>(() => ImageComposer.RenderFinal(Renderer, scene, new PxRect(5, 5, 6, 5)));
        Assert.Throws<ArgumentException>(() => ImageComposer.RenderFinal(Renderer, scene, PxRect.Empty));
    }

    internal static string GoldenPath(string name, [CallerFilePath] string thisFile = "") =>
        Path.Combine(Path.GetDirectoryName(thisFile)!, "Golden", name);
}
