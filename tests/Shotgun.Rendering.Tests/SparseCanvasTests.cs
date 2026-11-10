using System.Collections.Immutable;
using Shotgun.Core.Capture;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;

namespace Shotgun.Rendering.Tests;

/// <summary>
/// The sparse canvas of a whole-frame editor session (annotating on the screen, V1.md 1.4.1): tiles rendered on their
/// own (translated by their origin) are bit-identical to the same pixels of a full render, the session holds only
/// tiles an annotation touches, and the exported crop equals the full render's crop after every edit.
/// </summary>
public sealed class SparseCanvasTests
{
    private static SkiaImageRenderer R => RendererGoldenTests.Renderer;

    /// <summary>A synthetic frame of several tiles in each direction, with a ragged right and bottom edge.</summary>
    private static PixelBuffer Frame() => TestPattern.Create(new PxRect(-1200, 40, 1100, 700));

    private static ImmutableList<Annotation> Scatter(Random rng, int count, ref long nextId)
    {
        var list = ImmutableList<Annotation>.Empty;
        for (int i = 0; i < count; i++)
        {
            var kind = AnnotationRenderingTests.KindNames[rng.Next(AnnotationRenderingTests.KindNames.Length)];
            list = list.Add(AnnotationRenderingTests.Make(kind, nextId++, (Core.Settings.StrokeSize)rng.Next(3)).Translate(rng.Next(-40, 840), rng.Next(-30, 520)));
        }
        return list;
    }

    [Theory]
    [InlineData(1.0, 3)]
    [InlineData(1.5, 5)]
    [InlineData(1.25, 9)]
    public void A_tile_rendered_on_its_own_equals_the_same_tile_of_a_full_render(double scale, int seed)
    {
        using var source = Frame();
        var rng = new Random(seed);
        long id = 1;
        for (int round = 0; round < 6; round++)
        {
            var scene = new RenderScene(source, Scatter(rng, 3 + round * 2, ref id), scale);
            using var full = ImageComposer.RenderFinal(R, scene, new PxRect(PxPoint.Origin, source.Size));
            var grid = new SparseCanvas(source.Size, R.TileSize);
            foreach (var (col, row) in grid.TilesIn(new PxRect(PxPoint.Origin, source.Size)))
            {
                var rect = grid.TileRect(col, row);
                using var tile = PixelBuffer.Allocate(rect.Size, clear: false);
                R.RenderTile(scene, tile, rect);
                using var expected = full.Copy(rect);
                long diff = tile.CountDifferentPixels(expected);
                Assert.True(diff == 0, $"round {round}, tile ({col},{row}) {rect}: {diff} pixels differ");
            }
        }
    }

    public static TheoryData<string> Kinds => new(AnnotationRenderingTests.KindNames);

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Each_kind_across_tile_borders_renders_the_same_on_its_own(string kind)
    {
        using var source = Frame();
        var grid = new SparseCanvas(source.Size, R.TileSize);
        var bad = new List<string>();
        foreach (double scale in new[] { 1.0, 1.5 })
        {
            foreach (var (dx, dy) in new[] { (100, 0), (230, 120), (480, 200), (700, 380), (612, 77) })
            {
                var scene = new RenderScene(source, [AnnotationRenderingTests.Make(kind).Translate(dx, dy)], scale);
                using var full = ImageComposer.RenderFinal(R, scene, new PxRect(PxPoint.Origin, source.Size));
                foreach (var (col, row) in grid.TilesIn(new PxRect(PxPoint.Origin, source.Size)))
                {
                    var rect = grid.TileRect(col, row);
                    using var tile = PixelBuffer.Allocate(rect.Size, clear: false);
                    R.RenderTile(scene, tile, rect);
                    using var expected = full.Copy(rect);
                    long diff = tile.CountDifferentPixels(expected);
                    if (diff != 0) bad.Add($"scale {scale} at ({dx},{dy}) tile {rect}: {diff}");
                }
            }
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    [Fact]
    public void Render_tile_rejects_anything_but_one_grid_tile()
    {
        using var source = Frame();
        var scene = new RenderScene(source, [], 1);
        using var tile = PixelBuffer.Allocate(new PxSize(256, 256));
        Assert.Throws<ArgumentException>(() => R.RenderTile(scene, tile, new PxRect(10, 0, 256, 256)));
        Assert.Throws<ArgumentException>(() => R.RenderTile(scene, tile, new PxRect(0, 0, 512, 256)));
        using var small = PixelBuffer.Allocate(new PxSize(100, 100));
        Assert.Throws<ArgumentException>(() => R.RenderTile(scene, small, new PxRect(0, 0, 256, 256)));
    }

    private static EditorSession WholeFrameSession(PixelBuffer frame, double scale)
    {
        var mon = new MonitorInfo(@"\\.\DISPLAY9", new PxRect(0, 0, frame.Width, frame.Height), new PxRect(0, 0, frame.Width, frame.Height - 40), (int)Math.Round(96 * scale), true);
        var bounds = new PxRect(new PxPoint(-1200, 40), frame.Size);
        var capture = new CaptureResult(frame, bounds, mon, [mon], DateTimeOffset.Now, "test", new CaptureRequest("test", 0, Automated: true) { RegionInEditor = true })
        {
            IsWholeFrame = true,
        };
        return new EditorSession(capture, R, new PngEncoder(), new OutputStage([]), new CaptureContext(capture.CapturedAt, bounds, mon, 1, "test"));
    }

    [Theory]
    [InlineData(1.0, 17)]
    [InlineData(1.5, 29)]
    public void A_whole_frame_session_exports_the_full_render_of_its_crop_after_every_edit(double scale, int seed)
    {
        using var session = WholeFrameSession(Frame(), scale);
        Assert.True(session.IsSparse);
        Assert.Throws<InvalidOperationException>(() => session.Canvas);
        var full = new PxRect(PxPoint.Origin, session.ImageSize);
        session.ShowState(session.Document);
        Assert.Equal(0, session.Tiles.Count); // nothing drawn: nothing rendered, nothing held

        var rng = new Random(seed);
        long nextId = 1;
        var list = ImmutableList<Annotation>.Empty;
        for (int step = 0; step < 70; step++)
        {
            list = rng.Next(3) == 0 ? Scatter(rng, 1, ref nextId).Aggregate(list, (l, a) => l.Add(a)) : AnnotationRenderingTests.RandomEdit(rng, list, ref nextId);
            var crop = PxRect.FromCorners(new PxPoint(rng.Next(0, 900), rng.Next(0, 500)), new PxPoint(rng.Next(0, 1100), rng.Next(0, 700))).Intersect(full);
            if (crop.Width < 2 || crop.Height < 2) crop = new PxRect(300, 200, 500, 300);
            session.History.Push(new DocumentState(list, crop), "edit");
            session.ShowState(session.Document);

            // Only tiles an annotation's footprint touches are held.
            var touched = new HashSet<(int, int)>();
            foreach (var a in list)
            {
                foreach (var f in R.Footprint(a, scale)) foreach (var t in session.Tiles.TilesIn(f)) touched.Add(t);
            }
            Assert.Equal(touched.Count, session.Tiles.Count);

            using var expected = ImageComposer.RenderFinal(R, new RenderScene(session.Capture.Pixels, list, scale), crop);
            var exported = session.Render();
            Assert.Equal(crop.Size, exported.Size);
            long diff = exported.CountDifferentPixels(expected);
            Assert.True(diff == 0, $"step {step}: export of {crop} differs from a full render in {diff} pixels");
        }

        // A preview (gesture in progress) on the canvas: the export is still the committed state.
        var committed = session.Document;
        var preview = committed.Put(AnnotationRenderingTests.Make("rectangle", 999).Translate(300, 200));
        session.ShowState(preview);
        session.History.Push(committed with { Crop = committed.Crop.Inflate(-1) }, "nudge the crop so the version changes");
        using var expected2 = ImageComposer.RenderFinal(R, new RenderScene(session.Capture.Pixels, committed.Annotations, scale), committed.Crop.Inflate(-1));
        Assert.Equal(0, session.Render().CountDifferentPixels(expected2));

        // Everything removed: every tile is dropped again.
        session.History.Push(new DocumentState(ImmutableList<Annotation>.Empty, full), "clear");
        session.ShowState(session.Document);
        Assert.Equal(0, session.Tiles.Count);
    }

    [Fact]
    public void The_unit_scale_of_a_whole_frame_session_can_change_only_before_the_first_annotation()
    {
        using var session = WholeFrameSession(Frame(), 1.0);
        session.ShowState(session.Document);
        Assert.True(session.TrySetUnitScale(1.5));
        Assert.Equal(1.5, session.UnitScale);
        session.History.Push(session.Document.Put(AnnotationRenderingTests.Make("step", 1)), "step");
        session.ShowState(session.Document);
        Assert.False(session.TrySetUnitScale(1.0));
        Assert.Equal(1.5, session.UnitScale);
    }
}
