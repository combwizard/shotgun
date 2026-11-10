using System.Diagnostics;
using Shotgun.Core.Capture;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;

namespace Shotgun.Core.Editor;

/// <summary>Shows a capture to the user for editing. Implemented by the editor window in Shotgun.App.</summary>
public interface IEditorHost
{
    /// <summary>
    /// Opens the editor on the session and completes when it closes: <see cref="EditorOutcome.Done"/> means
    /// "run the output pipeline" (Enter / Done button). Copy and Save while open go through
    /// <see cref="EditorSession.DeliverAsync"/>. Cancelling the token closes the editor (outcome Closed).
    /// </summary>
    Task<EditorOutcome> EditAsync(EditorSession session, CancellationToken cancellationToken);
}

public enum EditorOutcome
{
    /// <summary>Closed without running the pipeline (Esc, Close button, a new capture).</summary>
    Closed,

    /// <summary>Done / Enter: deliver to every enabled destination.</summary>
    Done,
}

/// <summary>
/// One capture being edited: the source pixels, the document with its undo history, and the rendered canvas.
///
/// Single rendering path (V1.md 1.4 WYSIWYG): the canvas is a buffer the size of the capture holding the source
/// with every annotation drawn by <see cref="IImageRenderer"/> (Shotgun.Rendering, Skia CPU raster). The editor
/// displays the canvas (including previews of in-progress gestures, drawn by the same renderer), and the exported
/// image is a byte copy of the canvas' crop. When the shown state changes only the changed rectangles are
/// re-rendered (<see cref="ShowState"/>), which is bit-identical to a full render (unit-tested).
///
/// The current version is encoded once, so Copy, Save and Done hand the destinations the same bytes. Owns the
/// capture result.
/// </summary>
public sealed class EditorSession : IDisposable
{
    private readonly IImageRenderer _renderer;
    private readonly IImageEncoder _encoder;
    private readonly OutputStage _outputs;
    private readonly object _bufferLock = new();
    private readonly List<RenderedImage> _retired = [];
    private PixelBuffer? _canvas;
    private SparseCanvas? _sparse;
    private DocumentState? _canvasState;
    private bool _everAnnotated;
    private RenderedImage? _rendered;
    private int _renderedVersion = -1;
    private Task<EncodedImage>? _encoding;
    private int _encodedVersion = -1;
    private bool _disposed;

    public EditorSession(CaptureResult capture, IImageRenderer renderer, IImageEncoder encoder, OutputStage outputs, CaptureContext context)
    {
        ArgumentNullException.ThrowIfNull(capture);
        Capture = capture;
        _renderer = renderer;
        _encoder = encoder;
        _outputs = outputs;
        Context = context;
        UnitScale = capture.Monitor.Scale;
        History = new EditHistory(DocumentState.Empty(capture.Pixels.Size));
        History.Changed += () => Version++;
    }

    public CaptureResult Capture { get; }

    /// <summary>What the destinations are told about the capture (file name tokens). A whole-frame session sets it when
    /// it exports, from the region chosen by then.</summary>
    public CaptureContext Context { get; set; }

    public PxSize ImageSize => Capture.Pixels.Size;

    /// <summary>
    /// Annotation sizes are multiplied by the DPI scale of the monitor the capture came from. A whole-frame session
    /// (several monitors) may change it until the first annotation exists (<see cref="TrySetUnitScale"/>).
    /// </summary>
    public double UnitScale { get; private set; }

    /// <summary>
    /// The canvas covers the whole frozen frame and is sparse (<see cref="CaptureResult.IsWholeFrame"/>): only tiles
    /// that annotations touch are rendered and held (<see cref="Tiles"/>); <see cref="Canvas"/> is not available.
    /// </summary>
    public bool IsSparse => Capture.IsWholeFrame;

    /// <summary>The sparse canvas of a whole-frame session (see <see cref="IsSparse"/>).</summary>
    public SparseCanvas Tiles => _sparse ?? throw new InvalidOperationException(IsSparse ? "canvas not rendered yet: call ShowState first" : "not a whole-frame session");

    /// <summary>
    /// Sets the unit scale while no annotation has ever been shown (a whole-frame session picks the DPI of the monitor
    /// where annotating starts). False once anything was drawn: sizes must not change under existing annotations.
    /// </summary>
    public bool TrySetUnitScale(double scale)
    {
        if (_everAnnotated || scale <= 0 || double.IsNaN(scale)) return false;
        UnitScale = scale;
        return true;
    }

    public IImageRenderer Renderer => _renderer;

    /// <summary>Undo / redo over document snapshots. <see cref="EditHistory.Current"/> is what Copy / Save / Done export.</summary>
    public EditHistory History { get; }

    public DocumentState Document => History.Current;

    /// <summary>Final image bounds inside the capture (the Crop tool changes it; applied on export).</summary>
    public PxRect Crop => Document.Crop;

    /// <summary>Increments whenever the document changes; render and encode caches are keyed by it.</summary>
    public int Version { get; private set; }

    /// <summary>Number of encodes performed (diagnostics and tests: "encode once").</summary>
    public int EncodeCount { get; private set; }

    /// <summary>The canvas (capture-sized, fully annotated) for <see cref="CanvasState"/>; what the editor shows. Owned by the session.</summary>
    public PixelBuffer Canvas => _canvas ?? throw new InvalidOperationException(IsSparse ? "a whole-frame session has a sparse canvas (Tiles)" : "canvas not rendered yet: call ShowState first");

    /// <summary>The state the canvas currently shows (the committed document, or a preview).</summary>
    public DocumentState? CanvasState => _canvasState;

    /// <summary>Last <see cref="ShowState"/>: time spent rendering and pixels re-rendered.</summary>
    public (double Ms, long Pixels, int Rects) LastUpdate { get; private set; }

    /// <summary>
    /// What the pipeline delivers after Done (every enabled destination). An editor that closes on Copy or Save (the
    /// on-screen editor cannot stay over the desktop, V1.md 1.4.1) sets it to that destination and ends with Done.
    /// </summary>
    public OutputSelection FinalOutputs { get; set; } = OutputSelection.AllEnabled;

    /// <summary>Raised after every delivery made through this session.</summary>
    public event Action<OutputSelection, OutputReport>? Delivered;

    /// <summary>Bytes held by final images: the current version's plus older ones still borrowed by an encode or a delivery.</summary>
    public long RetainedRenderBytes
    {
        get
        {
            lock (_bufferLock) return (_rendered?.Bytes ?? 0) + _retired.Sum(r => r.Bytes);
        }
    }

    /// <summary>Older final images kept only because an encode or a delivery still borrows them (diagnostics, tests).</summary>
    public int RetiredRenderBuffers
    {
        get
        {
            lock (_bufferLock) return _retired.Count;
        }
    }

    /// <summary>
    /// Brings the canvas to <paramref name="state"/>, re-rendering only what differs from what it showed before.
    /// Returns the rectangles that changed (the whole image the first time), for the UI to copy.
    /// </summary>
    public IReadOnlyList<PxRect> ShowState(DocumentState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        ObjectDisposedException.ThrowIf(_disposed, this);
        long t0 = Stopwatch.GetTimestamp();
        var full = new PxRect(PxPoint.Origin, ImageSize);
        if (state.Annotations.Count > 0) _everAnnotated = true;
        if (IsSparse) return ShowStateSparse(state, full, t0);
        IReadOnlyList<PxRect> dirty;
        if (_canvas == null || _canvasState == null)
        {
            // No GC memory pressure for the canvas: the session disposes it deterministically, and reporting it made
            // the GC run a blocking gen-2 collection right here, on the confirm -> editor path (+4 ms, FRICTION P2-17).
            _canvas ??= PixelBuffer.Allocate(ImageSize, clear: false, trackGcPressure: false);
            dirty = [full];
        }
        else
        {
            // Whole tiles (the renderer's unit of rasterisation), each rendered once.
            var changed = SceneDiff.Dirty(_renderer, _canvasState.Annotations, state.Annotations, UnitScale, full);
            dirty = SceneDiff.ToTileRuns(changed, _renderer.TileSize, ImageSize);
        }
        var scene = new RenderScene(Capture.Pixels, state.Annotations, UnitScale);
        long px = 0;
        foreach (var r in dirty)
        {
            _renderer.RenderRegion(scene, _canvas, r);
            px += r.Area;
        }
        _canvas.IsOpaque = true;
        _canvasState = state;
        LastUpdate = (Stopwatch.GetElapsedTime(t0).TotalMilliseconds, px, dirty.Count);
        return dirty;
    }

    /// <summary>
    /// <see cref="ShowState"/> for a sparse canvas: the same dirty tiles, each rendered into its own tile buffer if an
    /// annotation touches it, else dropped (the source shows there). The first call costs nothing without annotations.
    /// </summary>
    private IReadOnlyList<PxRect> ShowStateSparse(DocumentState state, PxRect full, long t0)
    {
        IReadOnlyList<PxRect> dirty;
        if (_sparse == null || _canvasState == null)
        {
            _sparse ??= new SparseCanvas(ImageSize, _renderer.TileSize);
            dirty = [full];
        }
        else
        {
            var changed = SceneDiff.Dirty(_renderer, _canvasState.Annotations, state.Annotations, UnitScale, full);
            dirty = SceneDiff.ToTileRuns(changed, _renderer.TileSize, ImageSize);
        }
        var scene = new RenderScene(Capture.Pixels, state.Annotations, UnitScale);
        foreach (var r in dirty) _sparse.Update(_renderer, scene, r);
        _canvasState = state;
        LastUpdate = (Stopwatch.GetElapsedTime(t0).TotalMilliseconds, (long)_sparse.Count * _renderer.TileSize * _renderer.TileSize, dirty.Count);
        return dirty;
    }

    /// <summary>
    /// The final image for the current version: a byte copy of the canvas' crop, so exactly what the editor shows.
    /// Owned by the session. If the canvas shows a preview (a gesture in progress), the committed state is rendered
    /// separately instead and the canvas is left alone.
    /// </summary>
    public PixelBuffer Render() => CurrentImage().Pixels;

    private RenderedImage CurrentImage()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_rendered == null || _renderedVersion != Version)
        {
            var doc = Document;
            if (_canvas == null && _sparse == null) ShowState(doc);
            PixelBuffer pixels;
            bool showsDocument = ReferenceEquals(_canvasState, doc) || (_canvasState != null && ReferenceEquals(_canvasState.Annotations, doc.Annotations));
            if (_sparse != null)
            {
                if (showsDocument)
                {
                    pixels = _sparse.Compose(Capture.Pixels, doc.Crop);
                }
                else
                {
                    // A gesture is in progress: the committed state's tiles inside the crop, rendered on their own.
                    using var committed = new SparseCanvas(ImageSize, _renderer.TileSize);
                    committed.Update(_renderer, new RenderScene(Capture.Pixels, doc.Annotations, UnitScale), doc.Crop);
                    pixels = committed.Compose(Capture.Pixels, doc.Crop);
                }
            }
            else if (showsDocument)
            {
                pixels = _canvas!.Copy(doc.Crop);
                pixels.IsOpaque = true;
            }
            else
            {
                pixels = ImageComposer.RenderFinal(_renderer, new RenderScene(Capture.Pixels, doc.Annotations, UnitScale), doc.Crop);
            }
            var previous = _rendered;
            _rendered = new RenderedImage(pixels);
            _renderedVersion = Version;
            if (previous != null) Retire(previous);
        }
        return _rendered;
    }

    /// <summary>
    /// An older version's image: freed now unless an encode or a delivery still borrows it, then when the last one
    /// ends. Every Copy or Save after an edit used to keep a whole image (up to ~33 MB at 4K) until the editor closed.
    /// </summary>
    private void Retire(RenderedImage image)
    {
        lock (_bufferLock)
        {
            if (image.Leases > 0)
            {
                image.Retired = true;
                _retired.Add(image);
                return;
            }
        }
        image.Pixels.Dispose();
    }

    private RenderedImage Borrow(RenderedImage image)
    {
        lock (_bufferLock) image.Leases++;
        return image;
    }

    private void GiveBack(RenderedImage image)
    {
        lock (_bufferLock)
        {
            if (--image.Leases > 0 || !image.Retired) return;
            _retired.Remove(image);
        }
        image.Pixels.Dispose();
    }

    /// <summary>Encodes the current version once (on the thread pool); concurrent callers share the task.</summary>
    public Task<EncodedImage> EncodeAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_encoding == null || _encodedVersion != Version || _encoding.IsFaulted)
        {
            var image = Borrow(CurrentImage()); // until the encoder has read it
            EncodeCount++;
            _encodedVersion = Version;
            var pixels = image.Pixels;
            _encoding = Task.Run(() =>
            {
                try
                {
                    return _encoder.Encode(pixels);
                }
                finally
                {
                    GiveBack(image);
                }
            });
        }
        return _encoding;
    }

    /// <summary>Encodes (once per version) and delivers to the selected destinations, clipboard before folder.</summary>
    public async Task<OutputReport> DeliverAsync(OutputSelection selection, CancellationToken cancellationToken)
    {
        // The image is borrowed for the whole delivery (the clipboard reads its pixels for CF_DIBV5), so an edit made
        // meanwhile cannot free it underneath; it is freed when this delivery ends, not when the editor closes.
        var image = Borrow(CurrentImage());
        try
        {
            // Resume on the caller's context: immediate destinations (clipboard) need the UI thread.
            var encoded = await EncodeAsync();
            var report = await _outputs.DeliverAsync(encoded, Context, selection, cancellationToken);
            Delivered?.Invoke(selection, report);
            return report;
        }
        finally
        {
            GiveBack(image);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _canvas?.Dispose();
        _sparse?.Dispose();
        List<RenderedImage> images;
        lock (_bufferLock)
        {
            images = [.. _retired];
            if (_rendered != null) images.Add(_rendered);
            _retired.Clear();
            _rendered = null;
            foreach (var i in images) i.Retired = false; // disposed here; a late give-back must not dispose again
        }
        foreach (var i in images) i.Pixels.Dispose();
        Capture.Dispose();
    }

    /// <summary>One version's final image and who still borrows it (guarded by the buffer lock).</summary>
    private sealed class RenderedImage(PixelBuffer pixels)
    {
        public PixelBuffer Pixels { get; } = pixels;

        public long Bytes => (long)Pixels.Stride * Pixels.Height;

        public int Leases { get; set; }

        public bool Retired { get; set; }
    }
}

/// <summary>
/// Which pixels differ between two annotation lists: the footprints of annotations added, removed or replaced
/// (by reference, matched by id), of annotations whose z-order changed, and of steps whose number changed.
/// </summary>
public static class SceneDiff
{
    /// <summary>Above this many rectangles they are merged into their bounding box.</summary>
    private const int MaxRects = 48;

    public static IReadOnlyList<PxRect> Dirty(IImageRenderer renderer, IReadOnlyList<Annotation> before, IReadOnlyList<Annotation> after, double unitScale, PxRect bounds)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (ReferenceEquals(before, after)) return [];
        var rects = new List<PxRect>();
        var old = new Dictionary<long, Annotation>(before.Count);
        foreach (var a in before) old[a.Id] = a;
        var seen = new HashSet<long>();
        foreach (var a in after)
        {
            seen.Add(a.Id);
            if (!old.TryGetValue(a.Id, out var b))
            {
                rects.AddRange(renderer.Footprint(a, unitScale));
            }
            else if (!ReferenceEquals(a, b) && !a.Equals(b))
            {
                var fine = renderer.ChangeFootprint(b, a, unitScale);
                if (fine != null) rects.AddRange(fine);
                else
                {
                    rects.AddRange(renderer.Footprint(b, unitScale));
                    rects.AddRange(renderer.Footprint(a, unitScale));
                }
            }
        }
        foreach (var b in before)
        {
            if (!seen.Contains(b.Id)) rects.AddRange(renderer.Footprint(b, unitScale));
        }

        // Z-order: the common annotations must keep their relative order, else everything common is dirty.
        var orderBefore = before.Where(a => seen.Contains(a.Id)).Select(a => a.Id);
        var newIds = new HashSet<long>(old.Keys);
        var orderAfter = after.Where(a => newIds.Contains(a.Id)).Select(a => a.Id);
        if (!orderBefore.SequenceEqual(orderAfter))
        {
            foreach (var a in after.Where(a => newIds.Contains(a.Id))) rects.AddRange(renderer.Footprint(a, unitScale));
        }

        // Step numbers depend on the other steps (renumber on delete).
        var nb = StepNumbering.Compute(before);
        var na = StepNumbering.Compute(after);
        foreach (var a in after)
        {
            if (a is StepAnnotation && nb.TryGetValue(a.Id, out int n0) && na[a.Id] != n0) rects.AddRange(renderer.Footprint(a, unitScale));
        }
        return Normalize(rects, bounds);
    }

    /// <summary>
    /// The tiles touched by <paramref name="rects"/>, as horizontal runs of whole tiles (one rectangle per run of
    /// adjacent tiles in a tile row; identical runs in consecutive rows are joined). No tile appears twice.
    /// </summary>
    public static IReadOnlyList<PxRect> ToTileRuns(IReadOnlyList<PxRect> rects, int tile, PxSize canvas)
    {
        ArgumentNullException.ThrowIfNull(rects);
        ArgumentOutOfRangeException.ThrowIfLessThan(tile, 1);
        var bounds = new PxRect(PxPoint.Origin, canvas);
        int cols = (canvas.Width + tile - 1) / tile, rows = (canvas.Height + tile - 1) / tile;
        var set = new bool[cols * rows];
        foreach (var raw in rects)
        {
            var r = raw.Intersect(bounds);
            if (r.IsEmpty) continue;
            for (int ty = r.Y / tile; ty <= (r.Bottom - 1) / tile; ty++)
            {
                for (int tx = r.X / tile; tx <= (r.Right - 1) / tile; tx++) set[ty * cols + tx] = true;
            }
        }
        var runs = new List<(int X0, int X1, int Y0, int Y1)>(); // in tiles, exclusive ends
        for (int ty = 0; ty < rows; ty++)
        {
            int tx = 0;
            while (tx < cols)
            {
                if (!set[ty * cols + tx])
                {
                    tx++;
                    continue;
                }
                int start = tx;
                while (tx < cols && set[ty * cols + tx]) tx++;
                int i = runs.FindIndex(r => r.X0 == start && r.X1 == tx && r.Y1 == ty);
                if (i >= 0) runs[i] = runs[i] with { Y1 = ty + 1 };
                else runs.Add((start, tx, ty, ty + 1));
            }
        }
        return runs.Select(r => PxRect.FromEdges(r.X0 * tile, r.Y0 * tile, r.X1 * tile, r.Y1 * tile).Intersect(bounds)).ToList();
    }

    /// <summary>
    /// Clips to <paramref name="bounds"/>, drops empties, and merges two rectangles when their bounding box wastes
    /// little (at most a quarter more than the area they cover). Overlapping rectangles whose union would be mostly
    /// empty (the top and left sides of a large outline) stay separate.
    /// </summary>
    public static IReadOnlyList<PxRect> Normalize(List<PxRect> rects, PxRect bounds)
    {
        ArgumentNullException.ThrowIfNull(rects);
        var list = rects.Select(r => r.Intersect(bounds)).Where(r => !r.IsEmpty).ToList();
        bool merged = true;
        while (merged && list.Count > 1)
        {
            merged = false;
            for (int i = 0; i < list.Count && !merged; i++)
            {
                for (int j = i + 1; j < list.Count; j++)
                {
                    var u = list[i].Union(list[j]);
                    long covered = list[i].Area + list[j].Area - list[i].Intersect(list[j]).Area;
                    if (list[i].Contains(list[j]) || list[j].Contains(list[i]) || u.Area <= covered * 5 / 4)
                    {
                        list[i] = u;
                        list.RemoveAt(j);
                        merged = true;
                        break;
                    }
                }
            }
        }
        if (list.Count > MaxRects)
        {
            var u = list[0];
            foreach (var r in list) u = u.Union(r);
            return [u];
        }
        return list;
    }
}
