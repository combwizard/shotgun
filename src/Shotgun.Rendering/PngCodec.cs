using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using SkiaSharp;

namespace Shotgun.Rendering;

/// <summary>
/// PNG encoding through Skia (libpng + zlib). Opaque images are written as 8-bit RGB (colour type 2), which is
/// lossless for our pixels and a quarter smaller than RGBA.
/// </summary>
public sealed class PngEncoder : IImageEncoder
{
    /// <summary>zlib level 6 (the libpng default) with all row filters: good ratio for screenshots.</summary>
    public static SKPngEncoderOptions DefaultOptions { get; } = new(SKPngEncoderFilterFlags.AllFilters, 6);

    private readonly SKPngEncoderOptions _options;

    public PngEncoder() : this(DefaultOptions) { }

    public PngEncoder(SKPngEncoderOptions options) => _options = options;

    public string FileExtension => ".png";

    public EncodedImage Encode(PixelBuffer pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        return new EncodedImage(EncodeBytes(pixels, _options), pixels, FileExtension);
    }

    public static byte[] EncodeBytes(PixelBuffer pixels, SKPngEncoderOptions options)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        var info = new SKImageInfo(pixels.Width, pixels.Height, SKColorType.Bgra8888, pixels.IsOpaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
        using var pixmap = new SKPixmap(info, pixels.Address, pixels.Stride);
        using var data = pixmap.Encode(options) ?? throw new InvalidOperationException("PNG encode failed");
        return data.ToArray();
    }
}

/// <summary>PNG decoding to <see cref="PixelBuffer"/> (tests and the self-test's byte-for-byte checks).</summary>
public static class PngDecoder
{
    public static PixelBuffer Decode(ReadOnlySpan<byte> png)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(png.ToArray())) ?? throw new InvalidDataException("not a decodable image");
        var size = new PxSize(codec.Info.Width, codec.Info.Height);
        var opaque = codec.Info.AlphaType == SKAlphaType.Opaque;
        var buffer = PixelBuffer.Allocate(size, clear: false);
        try
        {
            var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, opaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
            var result = codec.GetPixels(info, buffer.Address) /* row bytes = info.RowBytes = Stride */;
            if (result != SKCodecResult.Success) throw new InvalidDataException($"PNG decode failed: {result}");
            buffer.IsOpaque = opaque;
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    public static PixelBuffer Decode(string path) => Decode(File.ReadAllBytes(path));
}
