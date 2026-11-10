using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Settings;

namespace Shotgun.Core.Imaging;

/// <summary>
/// What to render: the original capture pixels and the annotations in z-order. Coordinates are capture pixels; the
/// crop is not part of the scene (it is applied by copying the crop out of the rendered canvas, so the exported
/// image is byte-for-byte the part of the canvas the editor shows).
/// </summary>
/// <param name="Source">Original captured pixels (never modified by rendering; pixelate reads only these).</param>
/// <param name="Annotations">Bottom first.</param>
/// <param name="UnitScale">DPI scale of the capture's monitor; annotation sizes are multiplied by it.</param>
public sealed record RenderScene(PixelBuffer Source, IReadOnlyList<Annotation> Annotations, double UnitScale);

/// <summary>
/// The one renderer for screen and export (V1.md 2.3), implemented by Shotgun.Rendering (SkiaSharp CPU raster).
/// The "canvas" is a buffer the size of the source holding the fully annotated image.
/// </summary>
public interface IImageRenderer
{
    /// <summary>
    /// Re-renders every tile of the canvas that intersects <paramref name="region"/> from scratch (source pixels
    /// flattened on white, then every annotation in z-order). Tiles are the unit of rasterisation: a tile's pixels
    /// depend only on the scene and the tile, so re-rendering some tiles is bit-identical to the same pixels of a
    /// full render (unit-tested), and the editor can update only what changed.
    /// </summary>
    void RenderRegion(RenderScene scene, PixelBuffer canvas, PxRect region);

    /// <summary>Edge of the square tiles (aligned to the canvas origin) the renderer rasterises in.</summary>
    int TileSize { get; }

    /// <summary>
    /// Renders one tile of the grid (<paramref name="tile"/> = a whole tile clipped to the source, see
    /// <see cref="TileSize"/>) into <paramref name="target"/>, a buffer of exactly the tile's size whose pixel (0, 0) is
    /// the tile's top-left: the sparse canvas of an editor session over a whole frozen frame (V1.md 1.4.1), which
    /// holds only the tiles that annotations touch. The pixels equal the same tile of <see cref="RenderRegion"/>
    /// (unit-tested). The default goes through a full-size canvas; renderers override it.
    /// </summary>
    void RenderTile(RenderScene scene, PixelBuffer target, PxRect tile)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(target);
        using var canvas = PixelBuffer.Allocate(scene.Source.Size, clear: false, trackGcPressure: false);
        RenderRegion(scene, canvas, tile);
        canvas.CopyTo(tile, target, PxPoint.Origin);
        target.IsOpaque = true;
    }

    /// <summary>Conservative pixel rectangles that drawing <paramref name="annotation"/> can touch (bounding box, or a
    /// few tighter rectangles such as the four sides of an outline rectangle).</summary>
    IReadOnlyList<PxRect> Footprint(Annotation annotation, double unitScale);

    /// <summary>
    /// Optional finer region for an edit of one annotation (e.g. a pen stroke that only grew at its tail); null means
    /// "both footprints". Must cover every pixel whose value can differ between the two versions.
    /// </summary>
    IReadOnlyList<PxRect>? ChangeFootprint(Annotation before, Annotation after, double unitScale);
}

/// <summary>Text layout as the renderer draws it, for caret placement and hit testing (no UI framework involved).</summary>
public interface ITextMeasurer
{
    /// <summary>Lays out <paramref name="text"/> ('\n' separates lines) at the style's size; origin = top-left of line 1.</summary>
    TextLayoutInfo Measure(string text, StrokeSize size, double unitScale);
}

/// <summary>One laid-out line: where carets can go (text-element boundaries) and at which x.</summary>
/// <param name="Start">Index of the line's first char in the whole text.</param>
/// <param name="Length">Chars in the line, without the '\n'.</param>
/// <param name="CaretIndices">Valid caret positions (whole-text indices, ascending, Start..Start+Length).</param>
/// <param name="CaretX">x of each caret position, relative to the layout origin.</param>
public sealed record TextLineInfo(int Start, int Length, double Top, double Height, double Width, IReadOnlyList<int> CaretIndices, IReadOnlyList<double> CaretX);

/// <summary>A text layout: line boxes and caret stops. Width / Height are the advance box (not ink bounds).</summary>
public sealed record TextLayoutInfo(IReadOnlyList<TextLineInfo> Lines, double Width, double Height)
{
    /// <summary>Edges of the drawn glyphs relative to the layout origin (accents and descenders can leave the line
    /// boxes), or null when nothing is drawn. Footprints include it.</summary>
    public (double Left, double Top, double Right, double Bottom)? Ink { get; init; }

    /// <summary>Line containing a caret index (a caret at a '\n' belongs to the line it ends).</summary>
    public int LineOf(int index)
    {
        for (int i = 0; i < Lines.Count; i++)
        {
            if (index <= Lines[i].Start + Lines[i].Length) return i;
        }
        return Lines.Count - 1;
    }

    /// <summary>Caret rectangle (x, top, height) for a caret index, relative to the layout origin.</summary>
    public (double X, double Top, double Height) Caret(int index)
    {
        var line = Lines[LineOf(index)];
        double x = 0;
        for (int k = 0; k < line.CaretIndices.Count; k++)
        {
            if (line.CaretIndices[k] <= index) x = line.CaretX[k];
            else break;
        }
        return (x, line.Top, line.Height);
    }

    /// <summary>Nearest caret index to a point relative to the layout origin.</summary>
    public int HitTest(PointD p)
    {
        int li = 0;
        for (int i = 0; i < Lines.Count; i++)
        {
            if (p.Y >= Lines[i].Top) li = i;
        }
        var line = Lines[li];
        int best = line.Start;
        double bestD = double.MaxValue;
        for (int k = 0; k < line.CaretIndices.Count; k++)
        {
            double d = Math.Abs(line.CaretX[k] - p.X);
            if (d < bestD)
            {
                bestD = d;
                best = line.CaretIndices[k];
            }
        }
        return best;
    }
}

/// <summary>Produces final images through an <see cref="IImageRenderer"/>.</summary>
public static class ImageComposer
{
    /// <summary>
    /// Renders the scene and returns the crop (a new opaque buffer the caller owns). Renders into a canvas of the source
    /// size with the same (identity) transform the editor uses, so the result equals the editor's canvas pixels.
    /// </summary>
    public static PixelBuffer RenderFinal(IImageRenderer renderer, RenderScene scene, PxRect crop)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(scene);
        var bounds = new PxRect(PxPoint.Origin, scene.Source.Size);
        if (crop.IsEmpty || !bounds.Contains(crop)) throw new ArgumentException($"crop {crop} outside source {scene.Source.Size}", nameof(crop));
        using var canvas = PixelBuffer.Allocate(scene.Source.Size, clear: false);
        renderer.RenderRegion(scene, canvas, crop);
        var result = canvas.Copy(crop);
        result.IsOpaque = true;
        return result;
    }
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
