using Shotgun.Core.Geometry;

namespace Shotgun.Core.Imaging;

/// <summary>
/// What to render: source pixels and the final image bounds inside them. Phase 2 adds the annotation list here;
/// the editor and the export both go through the same <see cref="IImageRenderer"/> (WYSIWYG, V1.md 1.4).
/// </summary>
/// <param name="Source">Original captured pixels (never modified by rendering).</param>
/// <param name="Crop">Final image bounds in <paramref name="Source"/> coordinates.</param>
public sealed record RenderRequest(PixelBuffer Source, PxRect Crop);

/// <summary>Produces the final image pixels (opaque, flattened on white). Implemented by Shotgun.Rendering.</summary>
public interface IImageRenderer
{
    /// <returns>A new buffer of size <c>request.Crop.Size</c>; the caller owns it.</returns>
    PixelBuffer Render(RenderRequest request);
}

/// <summary>Encodes final pixels once; every destination receives the same bytes (V1.md 1.5).</summary>
public interface IImageEncoder
{
    /// <summary>File extension including the dot, e.g. ".png".</summary>
    string FileExtension { get; }

    EncodedImage Encode(PixelBuffer pixels);
}

/// <summary>
/// The encoded output plus the pixels it was encoded from (the clipboard also needs raw pixels for CF_DIBV5).
/// <see cref="Pixels"/> is borrowed from the editor session and is valid until the pipeline run completes.
/// </summary>
public sealed class EncodedImage
{
    public EncodedImage(ReadOnlyMemory<byte> bytes, PixelBuffer pixels, string fileExtension)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        Bytes = bytes;
        Pixels = pixels;
        FileExtension = fileExtension;
    }

    /// <summary>The encoded file (PNG).</summary>
    public ReadOnlyMemory<byte> Bytes { get; }

    public PixelBuffer Pixels { get; }

    public string FileExtension { get; }

    public PxSize Size => Pixels.Size;
}
