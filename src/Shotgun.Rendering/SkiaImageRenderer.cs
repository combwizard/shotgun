using System.Runtime.CompilerServices;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using SkiaSharp;

namespace Shotgun.Rendering;

/// <summary>
/// The one renderer for screen and export (V1.md 2.3), on Skia's CPU raster backend. The canvas is rendered in
/// fixed 256-pixel tiles: the source pixels (copied byte for byte; a non-opaque source is flattened on white), then
/// every annotation whose footprint touches the tile, in z-order, clipped to the tile. Each tile is drawn on a surface of
/// exactly that tile (translated by its whole-pixel origin), so re-rendering any set of tiles, or one tile on its own,
/// produces exactly the pixels of a full render (unit-tested). Each annotation is drawn by <see cref="AnnotationPainter"/> (one
/// method per kind, checked by the compiler); which tiles it touches comes from the kind's own
/// <see cref="Annotation.Footprint"/>, cached per instance.
/// </summary>
public sealed class SkiaImageRenderer : IImageRenderer, IDisposable
{
    private static readonly SKSamplingOptions Exact = new(SKFilterMode.Nearest, SKMipmapMode.None);
    private readonly ConditionalWeakTable<Annotation, Footprints> _footprints = [];

    public SkiaImageRenderer() : this(new TextEngine()) { }

    public SkiaImageRenderer(TextEngine text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
    }

    /// <summary>The text engine the renderer draws with (also the editor's <see cref="ITextMeasurer"/>).</summary>
    public TextEngine Text { get; }

    /// <summary>Tile edge in pixels. Tiles are aligned to the canvas origin.</summary>
    public const int Tile = 256;

    public int TileSize => Tile;

    /// <summary>The smallest union of whole tiles covering <paramref name="region"/> (clipped to the canvas).</summary>
    public static PxRect AlignToTiles(PxRect region, PxSize canvas)
    {
        var r = region.Intersect(new PxRect(PxPoint.Origin, canvas));
        if (r.IsEmpty) return PxRect.Empty;
        int x0 = r.X / Tile * Tile, y0 = r.Y / Tile * Tile;
        int x1 = Math.Min(canvas.Width, (r.Right + Tile - 1) / Tile * Tile), y1 = Math.Min(canvas.Height, (r.Bottom + Tile - 1) / Tile * Tile);
        return PxRect.FromEdges(x0, y0, x1, y1);
    }

    public void RenderRegion(RenderScene scene, PixelBuffer canvas, PxRect region)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(canvas);
        var src = scene.Source;
        if (canvas.Size != src.Size) throw new ArgumentException($"canvas {canvas.Size} != source {src.Size}", nameof(canvas));
        region = AlignToTiles(region, src.Size);
        if (region.IsEmpty) return;
        for (int ty = region.Y; ty < region.Bottom; ty += Tile)
        {
            for (int tx = region.X; tx < region.Right; tx += Tile)
            {
                var tile = PxRect.FromEdges(tx, ty, Math.Min(tx + Tile, region.Right), Math.Min(ty + Tile, region.Bottom));
                // A surface over just this tile's pixels inside the canvas (the canvas' stride, no copy).
                RenderTileAt(scene, canvas.Address + (nint)((long)ty * canvas.Stride + (long)tx * 4), canvas.Stride, tile);
            }
        }
    }

    /// <summary>
    /// One tile into a buffer of exactly the tile's size (the sparse canvas of a whole-frame session, V1.md 1.4.1):
    /// the same procedure <see cref="RenderRegion"/> uses for each of its tiles, so the pixels are identical.
    /// </summary>
    public void RenderTile(RenderScene scene, PixelBuffer target, PxRect tile)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(target);
        if (tile.X % Tile != 0 || tile.Y % Tile != 0 || tile.Width > Tile || tile.Height > Tile || tile != AlignToTiles(tile, scene.Source.Size))
            throw new ArgumentException($"{tile} is not one tile of the {Tile}-px grid inside {scene.Source.Size}", nameof(tile));
        if (target.Size != tile.Size) throw new ArgumentException($"target {target.Size} != tile {tile.Size}", nameof(target));
        RenderTileAt(scene, target.Address, target.Stride, tile);
        target.IsOpaque = true;
    }

    /// <summary>
    /// The one rasterisation procedure. Skia's anti-aliased scan conversion depends on the clip rectangle (FRICTION
    /// P2-8) and on where the path lies on the device (the same path at another device offset can differ by a few
    /// levels at some pixels; FRICTION P7-3), so every tile is drawn on a surface of exactly that tile, with its
    /// top-left at the tile's origin: a tile's pixels are a pure function of the scene and the tile, wherever they are
    /// stored (a full canvas, or a sparse canvas holding single tiles).
    /// </summary>
    private void RenderTileAt(RenderScene scene, nint address, int stride, PxRect tile)
    {
        var src = scene.Source;
        var info = new SKImageInfo(tile.Width, tile.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info, address, stride) ?? throw new InvalidOperationException("SKSurface.Create failed");
        var c = surface.Canvas;

        // 1. Base: the source, flattened on white (byte copy for opaque captures).
        if (src.IsOpaque)
        {
            unsafe
            {
                byte* s = (byte*)src.Address + (long)tile.Y * src.Stride + (long)tile.X * 4;
                byte* d = (byte*)address;
                long bytes = (long)tile.Width * 4;
                for (int y = 0; y < tile.Height; y++) Buffer.MemoryCopy(s + (long)y * src.Stride, d + (long)y * stride, bytes, bytes);
            }
        }
        else
        {
            c.Clear(SKColors.White);
            var srcInfo = new SKImageInfo(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var pixmap = new SKPixmap(srcInfo, src.Address, src.Stride);
            using var image = SKImage.FromPixels(pixmap);
            c.DrawImage(image, SKRect.Create(tile.X, tile.Y, tile.Width, tile.Height), SKRect.Create(0, 0, tile.Width, tile.Height), Exact, paint: null);
        }
        if (scene.Annotations.Count == 0)
        {
            c.Flush();
            return;
        }

        // 2. Annotations in z-order, in capture coordinates (translated by the tile's origin), clipped to the tile. Step
        //    numbers count every step, drawn or not.
        c.Translate(-tile.X, -tile.Y);
        var painter = new AnnotationPainter(c, scene, Text);
        bool clipped = false;
        int step = 0;
        foreach (var a in scene.Annotations)
        {
            if (a is StepAnnotation) step++;
            if (!Touches(a, scene.UnitScale, tile)) continue;
            if (!clipped)
            {
                c.Save();
                c.ClipRect(SKRect.Create(tile.X, tile.Y, tile.Width, tile.Height), SKClipOperation.Intersect, antialias: false);
                clipped = true;
            }
            painter.StepNumber = step;
            a.Accept(painter);
        }
        if (clipped) c.Restore();
        c.Flush();
    }

    public IReadOnlyList<PxRect> Footprint(Annotation annotation, double unitScale)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        var f = _footprints.GetValue(annotation, _ => new Footprints());
        if (f.Rects == null || f.Scale != unitScale)
        {
            f.Rects = annotation.Footprint(unitScale, Text);
            f.Scale = unitScale;
            var b = PxRect.Empty;
            foreach (var r in f.Rects) b = b.Union(r);
            f.Bounds = b;
        }
        return f.Rects;
    }

    public IReadOnlyList<PxRect>? ChangeFootprint(Annotation before, Annotation after, double unitScale)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return after.ChangeFootprint(before, unitScale);
    }

    private bool Touches(Annotation a, double unitScale, PxRect region)
    {
        Footprint(a, unitScale);
        var f = _footprints.GetValue(a, _ => new Footprints());
        if (!f.Bounds.Intersects(region)) return false;
        foreach (var r in f.Rects!)
        {
            if (r.Intersects(region)) return true;
        }
        return false;
    }

    private sealed class Footprints
    {
        public IReadOnlyList<PxRect>? Rects;
        public double Scale;
        public PxRect Bounds;
    }

    public void Dispose() => Text.Dispose();
}
