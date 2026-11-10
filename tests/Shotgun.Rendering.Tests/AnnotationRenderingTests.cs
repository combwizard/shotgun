using System.Collections.Immutable;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Settings;

namespace Shotgun.Rendering.Tests;

/// <summary>
/// Golden images for every annotation type on synthetic input (the deterministic <see cref="TestPattern"/>, never a
/// desktop capture), plus the properties the editor relies on: region rendering is bit-identical to a full render,
/// footprints cover every pixel an annotation changes, pixelate reads only the original pixels.
/// </summary>
public sealed class AnnotationRenderingTests
{
    private static SkiaImageRenderer R => RendererGoldenTests.Renderer;

    /// <summary>A 320 x 220 synthetic "desktop" with a window, text lines, a checkerboard and swatches.</summary>
    internal static PixelBuffer Source() => TestPattern.Create(new PxRect(20, 10, 320, 220));

    private static AnnotationStyle Style(uint rgb, StrokeSize size = StrokeSize.Medium) => new(new Argb(0xFF000000u | rgb), size);

    internal static readonly string[] KindNames = ["rectangle", "ellipse", "line", "arrow", "pen", "highlighter", "text", "step", "pixelate"];

    public static TheoryData<string> Kinds => new(KindNames);

    internal static Annotation Make(string kind, long id = 1, StrokeSize size = StrokeSize.Medium) => kind switch
    {
        "rectangle" => new RectangleAnnotation(id, Style(0xE81123, size), new RectD(30, 40, 150, 90)),
        "ellipse" => new EllipseAnnotation(id, Style(0x0078D4, size), new RectD(60, 30, 180, 120)),
        "line" => new LineAnnotation(id, Style(0x16C60C, size), new PointD(20.5, 190.25), new PointD(290, 25)),
        "arrow" => new ArrowAnnotation(id, Style(0xE81123, size), new PointD(270, 190), new PointD(110, 70)),
        "pen" => new PenAnnotation(id, Style(0xB146C2, size), Squiggle()),
        "highlighter" => new HighlighterAnnotation(id, Style(0xFFB900, size), new RectD(40, 60, 220, 40)),
        "text" => new TextAnnotation(id, Style(0xE81123, size), new PointD(24, 120), "Shotgun ÆØÅ fi\n漢字 \U0001F600 Wave"),
        "step" => new StepAnnotation(id, Style(0x0078D4, size), new PointD(160, 110)),
        "pixelate" => new PixelateAnnotation(id, Style(0x000000, size), new RectD(50, 50, 133, 77)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static ImmutableArray<PointD> Squiggle()
    {
        var b = ImmutableArray.CreateBuilder<PointD>();
        for (int i = 0; i <= 60; i++)
        {
            double t = i / 60.0;
            b.Add(new PointD(30 + 250 * t, 110 + 50 * Math.Sin(t * Math.PI * 3) * (1 - t * 0.5)));
        }
        return b.ToImmutable();
    }

    private static PixelBuffer Render(PixelBuffer source, IReadOnlyList<Annotation> annotations, double scale = 1) =>
        ImageComposer.RenderFinal(R, new RenderScene(source, annotations, scale), new PxRect(PxPoint.Origin, source.Size));

    // ------------------------------------------------------------------ goldens

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Every_annotation_type_matches_its_golden_image(string kind)
    {
        using var source = Source();
        using var rendered = Render(source, [Make(kind)]);
        AssertGolden(rendered, $"annotation_{kind}.png");
        using var plain = Render(source, []);
        Assert.True(rendered.CountDifferentPixels(plain) > 50, $"{kind} drew (almost) nothing");
    }

    [Fact]
    public void All_annotation_types_together_at_150_percent_match_the_golden_image()
    {
        using var source = Source();
        var list = KindNames.Select((k, i) => Make(k, i + 1)).ToList();
        list.Add(new StepAnnotation(99, Style(0xFFB900), new PointD(250, 40))); // a second step: "2", dark text on yellow
        using var rendered = Render(source, list, 1.5);
        AssertGolden(rendered, "annotations_all_150.png");
    }

    private static void AssertGolden(PixelBuffer rendered, string name)
    {
        var golden = RendererGoldenTests.GoldenPath(name);
        if (Environment.GetEnvironmentVariable("SHOTGUN_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllBytes(golden, PngEncoder.EncodeBytes(rendered, PngEncoder.DefaultOptions));
        }
        Assert.True(File.Exists(golden), $"golden image missing: {golden} (run the tests once with SHOTGUN_UPDATE_GOLDEN=1, then review it)");
        using var expected = PngDecoder.Decode(golden);
        Assert.Equal(expected.Size, rendered.Size);
        long diff = rendered.CountDifferentPixels(expected);
        if (diff != 0)
        {
            var actual = Path.Combine(Path.GetTempPath(), Path.GetFileNameWithoutExtension(name) + ".actual.png");
            File.WriteAllBytes(actual, PngEncoder.EncodeBytes(rendered, PngEncoder.DefaultOptions));
            Assert.Fail($"{diff} pixels differ from {golden}; actual written to {actual}");
        }
    }

    // ------------------------------------------------------------------ incremental == full

    [Theory]
    [InlineData(1.0, 11)]
    [InlineData(1.5, 23)]
    public void Region_updates_are_bit_identical_to_a_full_render_after_every_edit(double scale, int seed)
    {
        using var source = Source();
        var bounds = new PxRect(PxPoint.Origin, source.Size);
        var rng = new Random(seed);
        var list = ImmutableList<Annotation>.Empty;
        using var canvas = PixelBuffer.Allocate(source.Size, clear: false);
        R.RenderRegion(new RenderScene(source, list, scale), canvas, bounds);
        long nextId = 1;
        int regionRenders = 0;
        for (int step = 0; step < 160; step++)
        {
            var before = list;
            list = RandomEdit(rng, list, ref nextId);
            var scene = new RenderScene(source, list, scale);
            var dirty = SceneDiff.Dirty(R, before, list, scale, bounds);
            foreach (var r in dirty)
            {
                R.RenderRegion(scene, canvas, r);
                regionRenders++;
            }
            using var full = Render(source, list, scale);
            long diff = canvas.CountDifferentPixels(full);
            Assert.True(diff == 0, $"step {step}: {diff} pixels differ after {Describe(before, list)}; dirty [{string.Join("; ", dirty)}]; at {Diffs(canvas, full)}");
        }
        Assert.True(regionRenders > 100);
    }

    private static string Diffs(PixelBuffer a, PixelBuffer b)
    {
        var list = new List<string>();
        for (int y = 0; y < a.Height && list.Count < 12; y++)
        {
            for (int x = 0; x < a.Width && list.Count < 12; x++)
            {
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) list.Add($"({x},{y}) {a.GetPixel(x, y):X8} vs {b.GetPixel(x, y):X8}");
            }
        }
        return string.Join(" ", list);
    }

    private static string Describe(ImmutableList<Annotation> a, ImmutableList<Annotation> b) =>
        $"[{string.Join(",", a.Select(x => x.Kind + x.Id))}] -> [{string.Join(",", b.Select(x => x.Kind + x.Id))}]";

    /// <summary>Add, remove, move, restyle, grow a pen stroke, edit text or reorder: what the editor does, at random.</summary>
    internal static ImmutableList<Annotation> RandomEdit(Random rng, ImmutableList<Annotation> list, ref long nextId)
    {
        int op = list.Count == 0 ? 0 : rng.Next(8);
        switch (op)
        {
            case 0 or 1:
            {
                var kind = KindNames[rng.Next(KindNames.Length)];
                var a = Make(kind, nextId++, (StrokeSize)rng.Next(3)).Translate(rng.Next(-60, 60), rng.Next(-50, 50));
                return list.Add(a);
            }
            case 2:
                return list.RemoveAt(rng.Next(list.Count));
            case 3:
            {
                int i = rng.Next(list.Count);
                return list.SetItem(i, list[i].Translate(rng.Next(-40, 41), rng.Next(-40, 41)));
            }
            case 4:
            {
                int i = rng.Next(list.Count);
                var a = list[i];
                return list.SetItem(i, a with { Style = new AnnotationStyle(new Argb(0xFF000000u | (uint)rng.Next(0x1000000)), (StrokeSize)rng.Next(3)) });
            }
            case 5:
            {
                // Grow (or start) a pen stroke the way the pen tool does: same prefix, a new raw tail.
                int i = list.FindIndex(x => x is PenAnnotation);
                if (i < 0) return list.Add(new PenAnnotation(nextId++, Style(0x16C60C), [new PointD(100, 100)]));
                var p = (PenAnnotation)list[i];
                var last = p.Points[^1];
                var pts = p.Points.Length > 2 ? p.Points.RemoveAt(p.Points.Length - 1) : p.Points;
                pts = pts.Add(PointD.Mid(last, pts[^1])).Add(last + new PointD(rng.Next(-15, 16), rng.Next(-15, 16)));
                return list.SetItem(i, p with { Points = pts });
            }
            case 6:
            {
                int i = list.FindIndex(x => x is TextAnnotation);
                if (i < 0) return list.Add(new TextAnnotation(nextId++, Style(0x000000), new PointD(rng.Next(0, 200), rng.Next(0, 150)), "A"));
                var t = (TextAnnotation)list[i];
                return list.SetItem(i, t with { Text = t.Text.Length > 12 ? t.Text[..3] : t.Text + "xy漢"[rng.Next(3)] });
            }
            default:
            {
                // Z-order change: move one annotation to the top.
                int i = rng.Next(list.Count);
                return list.RemoveAt(i).Add(list[i]);
            }
        }
    }

    // ------------------------------------------------------------------ footprints

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Footprint_covers_every_pixel_the_annotation_changes(string kind)
    {
        using var source = Source();
        foreach (var scale in new[] { 1.0, 1.5 })
        {
            foreach (StrokeSize size in Enum.GetValues<StrokeSize>())
            {
                var a = Make(kind, 1, size);
                using var with = Render(source, [a], scale);
                using var without = Render(source, [], scale);
                var rects = R.Footprint(a, scale);
                int outside = 0;
                for (int y = 0; y < source.Height; y++)
                {
                    for (int x = 0; x < source.Width; x++)
                    {
                        if (with.GetPixel(x, y) == without.GetPixel(x, y)) continue;
                        var p = new PxPoint(x, y);
                        if (!rects.Any(r => r.Contains(p))) outside++;
                    }
                }
                Assert.True(outside == 0, $"{kind} {size} @ {scale}: {outside} changed pixels outside the footprint");
            }
        }
    }

    // ------------------------------------------------------------------ pixelate

    [Fact]
    public void Pixelate_ignores_annotations_underneath_and_reads_only_original_pixels()
    {
        using var source = Source();
        var pix = new PixelateAnnotation(9, Style(0, StrokeSize.Medium), new RectD(40, 40, 160, 100));
        Annotation[] under =
        [
            new RectangleAnnotation(1, Style(0xE81123, StrokeSize.Large), new RectD(30, 30, 200, 130)),
            new HighlighterAnnotation(2, Style(0x16C60C), new RectD(50, 50, 100, 60)),
            new TextAnnotation(3, Style(0x0078D4, StrokeSize.Large), new PointD(60, 60), "SECRET"),
        ];
        using var covered = Render(source, [.. under, pix]);
        using var alone = Render(source, [pix]);
        var area = PixelateMath.Area(pix.Rect, source.Size);
        for (int y = area.Y; y < area.Bottom; y++)
        {
            for (int x = area.X; x < area.Right; x++)
            {
                Assert.Equal(alone.GetPixel(x, y), covered.GetPixel(x, y));
            }
        }
    }

    /// <summary>The block grid of one axis, computed independently of PixelateMath: as many blocks of at least
    /// <paramref name="block"/> as fit, the remainder spread one pixel each from the start.</summary>
    private static List<(int Start, int End)> ExpectedRuns(int start, int length, int block)
    {
        int n = Math.Max(1, length / block);
        var runs = new List<(int, int)>();
        int at = start;
        for (int i = 0; i < n; i++)
        {
            int len = length / n + (i < length % n ? 1 : 0);
            runs.Add((at, at + len));
            at += len;
        }
        return runs;
    }

    [Theory]
    [InlineData(StrokeSize.Small, 1.0, 37, 23, 151, 109)]
    [InlineData(StrokeSize.Medium, 1.0, 37, 23, 151, 109)]
    [InlineData(StrokeSize.Large, 1.5, 37, 23, 151, 109)]
    [InlineData(StrokeSize.Small, 0.5, 37, 23, 151, 109)]
    [InlineData(StrokeSize.Medium, 1.0, 20, 30, 161, 33)]  // the review's case: 161 = 10 x 16 + 1 left a 1 px column of originals
    [InlineData(StrokeSize.Large, 1.0, 5, 5, 30, 7)]      // shorter than a block in both axes: one block
    public void Pixelate_blocks_are_uniform_means_of_the_source_and_never_thinner_than_a_block(StrokeSize size, double scale, int left, int top, int width, int height)
    {
        using var source = Source();
        var pix = new PixelateAnnotation(1, Style(0, size), new RectD(left, top, width, height));
        using var r = Render(source, [pix], scale);
        int block = StyleMetrics.PixelateBlock(size, scale);
        Assert.True(block >= 10, $"block {block}");
        var area = PixelateMath.Area(pix.Rect, source.Size);
        var cols = ExpectedRuns(area.X, area.Width, block);
        var rows = ExpectedRuns(area.Y, area.Height, block);
        Assert.All(cols, c => Assert.True(c.End - c.Start >= Math.Min(block, area.Width), $"column {c} thinner than {block}"));
        Assert.All(rows, c => Assert.True(c.End - c.Start >= Math.Min(block, area.Height), $"row {c} thinner than {block}"));
        foreach (var (by, y1) in rows)
        {
            foreach (var (bx, x1) in cols)
            {
                // Independent mean (not through PixelateMath).
                long sr = 0, sg = 0, sb = 0, n = 0;
                for (int y = by; y < y1; y++)
                {
                    for (int x = bx; x < x1; x++)
                    {
                        uint p = source.GetPixel(x, y);
                        sr += (p >> 16) & 255;
                        sg += (p >> 8) & 255;
                        sb += p & 255;
                        n++;
                    }
                }
                uint mean = 0xFF000000u | (uint)((sr + n / 2) / n) << 16 | (uint)((sg + n / 2) / n) << 8 | (uint)((sb + n / 2) / n);
                for (int y = by; y < y1; y++)
                {
                    for (int x = bx; x < x1; x++) Assert.Equal(mean, r.GetPixel(x, y));
                }
            }
        }
        // Outside the area the image is untouched.
        Assert.Equal(source.GetPixel(area.X - 1, area.Y + 5), r.GetPixel(area.X - 1, area.Y + 5));
        Assert.Equal(source.GetPixel(area.Right, area.Bottom), r.GetPixel(area.Right, area.Bottom));
    }

    [Fact]
    public void White_and_black_highlighters_draw_a_yellow_and_a_light_grey_marker()
    {
        using var white = PixelBuffer.Allocate(new PxSize(40, 20));
        white.Fill(new PxRect(0, 0, 40, 20), 0xFFFFFFFFu);
        white.IsOpaque = true;
        var area = new RectD(0, 0, 40, 20);
        using var yellow = Render(white, [new HighlighterAnnotation(1, Style(0xFFFFFF), area)]);
        // Multiplying white paper by white changed nothing before: now it is the classic yellow marker.
        Assert.Equal(0xFFFFFF59u, yellow.GetPixel(10, 10));
        using var grey = Render(white, [new HighlighterAnnotation(1, Style(0x000000), area)]);
        uint g = grey.GetPixel(10, 10);
        byte r = (byte)(g >> 16), gg = (byte)(g >> 8), b = (byte)g;
        Assert.True(r == gg && gg == b && r is > 150 and < 230, $"black should be a light neutral grey marker, not a dark wash: {g:X8}");
    }

    // ------------------------------------------------------------------ geometry details

    [Fact]
    public void Rectangles_are_crisp_on_whole_pixels()
    {
        using var source = PixelBuffer.Allocate(new PxSize(60, 40));
        source.Fill(new PxRect(0, 0, 60, 40), 0xFFFFFFFF);
        source.IsOpaque = true;
        foreach (var scale in new[] { 1.0, 1.5 })
        {
            var a = new RectangleAnnotation(1, Style(0x102030), new RectD(10, 8, 40, 24));
            int w = StyleMetrics.StrokeWidth(StrokeSize.Medium, scale);
            using var r = Render(source, [a], scale);
            for (int i = 0; i < w; i++)
            {
                Assert.Equal(0xFF102030u, r.GetPixel(30, 8 + i));   // top band, full colour
                Assert.Equal(0xFF102030u, r.GetPixel(10 + i, 20));  // left band
                Assert.Equal(0xFF102030u, r.GetPixel(49 - i, 20));  // right band
            }
            Assert.Equal(0xFFFFFFFFu, r.GetPixel(30, 7));           // outside: untouched
            Assert.Equal(0xFFFFFFFFu, r.GetPixel(30, 8 + w));       // inside: untouched
            Assert.Equal(0xFFFFFFFFu, r.GetPixel(9, 20));
        }
    }

    [Fact]
    public void Highlighter_multiplies_so_dark_text_stays_dark()
    {
        using var source = PixelBuffer.Allocate(new PxSize(20, 10));
        source.Fill(new PxRect(0, 0, 20, 10), 0xFFFFFFFF);
        source.Fill(new PxRect(0, 4, 20, 2), 0xFF000000); // a line of "text"
        source.IsOpaque = true;
        using var r = Render(source, [new HighlighterAnnotation(1, Style(0xFFB900), new RectD(0, 0, 20, 10))]);
        Assert.Equal(0xFFFFD159u, r.GetPixel(5, 1)); // white paper takes the (lightened) marker colour: FF B9 00 + 35 % to white
        Assert.Equal(0xFF000000u, r.GetPixel(5, 4)); // black text stays black
    }

    [Fact]
    public void Step_numbers_follow_z_order_and_renumber_on_delete()
    {
        using var source = Source();
        var s1 = new StepAnnotation(1, Style(0x0078D4), new PointD(60, 60));
        var s2 = new StepAnnotation(2, Style(0x0078D4), new PointD(160, 60));
        var s3 = new StepAnnotation(3, Style(0x0078D4), new PointD(260, 60));
        // After deleting step 1, the step at 160 shows "1": the same pixels as a lone first step there.
        using var renumbered = Render(source, [s2, s3]);
        using var lone = Render(source, [s2]);
        using var asSecond = Render(source, [s1, s2]);
        var area = new PxRect(140, 40, 40, 40);
        long same = 0, differs = 0;
        for (int y = area.Y; y < area.Bottom; y++)
        {
            for (int x = area.X; x < area.Right; x++)
            {
                if (renumbered.GetPixel(x, y) == lone.GetPixel(x, y)) same++;
                if (asSecond.GetPixel(x, y) != lone.GetPixel(x, y)) differs++;
            }
        }
        Assert.Equal(area.Area, same);
        Assert.True(differs > 10, "a '2' should differ from a '1'");
        Assert.Equal(new Dictionary<long, int> { [2] = 1, [3] = 2 }, StepNumbering.Compute([s2, s3]));
    }

    // ------------------------------------------------------------------ text

    [Fact]
    public void Text_shapes_with_fallback_fonts_for_CJK_and_emoji()
    {
        var layout = R.Text.Layout("Ab 漢字 \U0001F468\u200D\U0001F469\u200D\U0001F467 ok", 24);
        var families = layout.Runs.Select(r => r.Typeface.FamilyName).Distinct().ToList();
        Assert.Contains(families, f => f.StartsWith("Segoe UI", StringComparison.Ordinal) && !f.Contains("Emoji", StringComparison.Ordinal));
        Assert.Contains(families, f => f.Contains("Emoji", StringComparison.Ordinal));
        Assert.True(families.Count >= 3, "expected a CJK fallback family too: " + string.Join(", ", families));
        Assert.True(layout.Runs.All(r => r.Glyphs.All(g => g != 0)), "a glyph is missing (.notdef)");
    }

    [Fact]
    public void Caret_stops_are_one_per_text_element_and_increase_left_to_right()
    {
        const string text = "a\U0001F44D\U0001F3FDbé\n漢x";
        var info = R.Text.Measure(text, StrokeSize.Medium, 1);
        Assert.Equal(2, info.Lines.Count);
        var line0 = info.Lines[0];
        // a, thumbs-up + skin tone (one element), b, e-acute: 5 stops on line 1.
        Assert.Equal([0, 1, 5, 6, 7], line0.CaretIndices);
        Assert.True(line0.CaretX.Zip(line0.CaretX.Skip(1)).All(p => p.Second > p.First));
        Assert.Equal(info.Lines[0].Height, info.Lines[1].Top);
        Assert.Equal(1, info.LineOf(8));
        Assert.Equal(0, info.Caret(9).X > 0 ? 0 : 1);
    }
}
