using Shotgun.Core.Geometry;

namespace Shotgun.Core.Imaging;

/// <summary>
/// The canvas of an editor session over a whole frozen frame (annotating on the screen, V1.md 1.4.1): the renderer's
/// tile grid over the image, holding a rendered tile only where an annotation touches it. Every other pixel of the
/// canvas is the source pixel unchanged (the overlay already shows those), so a frame of four monitors costs nothing
/// until something is drawn, and then 256 KB per touched tile. Tiles are rendered by
/// <see cref="IImageRenderer.RenderTile"/>, bit-identical to the same pixels of a full render. Owned by the session.
/// </summary>
public sealed class SparseCanvas : IDisposable
{
    private readonly PixelBuffer?[] _tiles;

    public SparseCanvas(PxSize imageSize, int tileSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tileSize, 1);
        ImageSize = imageSize;
        TileSize = tileSize;
        Columns = (imageSize.Width + tileSize - 1) / tileSize;
        Rows = (imageSize.Height + tileSize - 1) / tileSize;
        _tiles = new PixelBuffer?[Columns * Rows];
    }

    public PxSize ImageSize { get; }

    public int TileSize { get; }

    public int Columns { get; }

    public int Rows { get; }

    /// <summary>Tiles held right now (rendered because an annotation touches them).</summary>
    public int Count { get; private set; }

    /// <summary>Bytes the held tiles occupy.</summary>
    public long Bytes
    {
        get
        {
            long b = 0;
            foreach (var t in _tiles) b += t == null ? 0 : (long)t.Stride * t.Height;
            return b;
        }
    }

    /// <summary>The rendered tile at a grid position, or null where the canvas is the source unchanged.</summary>
    public PixelBuffer? Tile(int column, int row) => _tiles[row * Columns + column];

    /// <summary>A grid position's pixels in image coordinates (edge tiles are clipped to the image).</summary>
    public PxRect TileRect(int column, int row) =>
        PxRect.FromEdges(column * TileSize, row * TileSize, Math.Min((column + 1) * TileSize, ImageSize.Width), Math.Min((row + 1) * TileSize, ImageSize.Height));

    /// <summary>Grid positions whose tiles intersect <paramref name="region"/> (image coordinates), row by row.</summary>
    public IEnumerable<(int Column, int Row)> TilesIn(PxRect region)
    {
        var r = region.Intersect(new PxRect(PxPoint.Origin, ImageSize));
        if (r.IsEmpty) yield break;
        for (int row = r.Y / TileSize; row <= (r.Bottom - 1) / TileSize; row++)
        {
            for (int col = r.X / TileSize; col <= (r.Right - 1) / TileSize; col++) yield return (col, row);
        }
    }

    /// <summary>
    /// Brings the tiles inside <paramref name="region"/> to <paramref name="scene"/>: a tile that an annotation touches
    /// is rendered (allocated if needed), any other is dropped (its pixels are the source's).
    /// </summary>
    public void Update(IImageRenderer renderer, RenderScene scene, PxRect region)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.Source.Size != ImageSize) throw new ArgumentException($"source {scene.Source.Size} != canvas {ImageSize}", nameof(scene));
        var touched = Touched(renderer, scene, region);
        foreach (var (col, row) in TilesIn(region))
        {
            int i = row * Columns + col;
            if (!touched.Contains(i))
            {
                Free(i);
                continue;
            }
            var rect = TileRect(col, row);
            var t = _tiles[i];
            if (t == null)
            {
                // Deterministically disposed by the session: no GC memory pressure (FRICTION P2-17).
                t = _tiles[i] = PixelBuffer.Allocate(rect.Size, clear: false, trackGcPressure: false);
                Count++;
            }
            renderer.RenderTile(scene, t, rect);
        }
    }

    /// <summary>
    /// The final image for <paramref name="crop"/>: the source's pixels with the held tiles over them. A byte copy of
    /// what the overlay shows inside the region (the overlay draws the frozen frame and these tiles 1:1).
    /// </summary>
    public PixelBuffer Compose(PixelBuffer source, PxRect crop)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Size != ImageSize) throw new ArgumentException($"source {source.Size} != canvas {ImageSize}", nameof(source));
        if (crop.IsEmpty || !new PxRect(PxPoint.Origin, ImageSize).Contains(crop)) throw new ArgumentException($"crop {crop} outside {ImageSize}", nameof(crop));
        var result = source.Copy(crop, trackGcPressure: false);
        foreach (var (col, row) in TilesIn(crop))
        {
            var t = Tile(col, row);
            if (t == null) continue;
            var rect = TileRect(col, row);
            var part = rect.Intersect(crop);
            t.CopyTo(part.Offset(-rect.X, -rect.Y), result, new PxPoint(part.X - crop.X, part.Y - crop.Y));
        }
        result.IsOpaque = true;
        return result;
    }

    /// <summary>Grid indices (inside <paramref name="region"/>) that some annotation's footprint touches. A source that
    /// is not opaque is flattened on white by the renderer, so then every tile is a rendered one.</summary>
    private HashSet<int> Touched(IImageRenderer renderer, RenderScene scene, PxRect region)
    {
        var set = new HashSet<int>();
        if (!scene.Source.IsOpaque)
        {
            foreach (var (col, row) in TilesIn(region)) set.Add(row * Columns + col);
            return set;
        }
        foreach (var a in scene.Annotations)
        {
            foreach (var f in renderer.Footprint(a, scene.UnitScale))
            {
                var r = f.Intersect(region);
                if (r.IsEmpty) continue;
                foreach (var (col, row) in TilesIn(r)) set.Add(row * Columns + col);
            }
        }
        return set;
    }

    private void Free(int i)
    {
        var t = _tiles[i];
        if (t == null) return;
        _tiles[i] = null;
        Count--;
        t.Dispose();
    }

    public void Dispose()
    {
        for (int i = 0; i < _tiles.Length; i++) Free(i);
    }
}
