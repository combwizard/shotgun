using System.Collections.Immutable;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Settings;

namespace Shotgun.Core.Tests;

/// <summary>The editor model without UI or renderer: history, geometry, constraints, palette, pixelate maths, text editing.</summary>
public sealed class EditorModelTests
{
    private static readonly AnnotationStyle Red = new(new Argb(0xFFE81123), StrokeSize.Medium);

    // ------------------------------------------------------------------ undo / redo

    [Fact]
    public void History_undo_restores_exactly_and_redo_reapplies()
    {
        var s0 = DocumentState.Empty(new PxSize(100, 80));
        var h = new EditHistory(s0);
        var s1 = s0.Put(new RectangleAnnotation(1, Red, new RectD(1, 2, 30, 20)));
        var s2 = s1.Put(new LineAnnotation(2, Red, new PointD(0, 0), new PointD(10, 10)));
        var s3 = s2.WithCrop(new PxRect(5, 5, 50, 40));
        Assert.True(h.Push(s1, "Rectangle"));
        Assert.True(h.Push(s2, "Line"));
        Assert.True(h.Push(s3, "Crop"));
        Assert.Equal("Crop", h.UndoLabel);
        Assert.True(h.Undo());
        Assert.Same(s2, h.Current);
        Assert.True(h.Undo());
        Assert.Same(s1, h.Current);
        Assert.True(h.Redo());
        Assert.Same(s2, h.Current);
        Assert.Equal(1, h.RedoDepth);
        Assert.True(h.Undo());
        Assert.True(h.Undo());
        Assert.Same(s0, h.Current);
        Assert.False(h.Undo());
        Assert.Equal(3, h.RedoDepth);
    }

    [Fact]
    public void History_push_clears_redo_and_pushing_the_current_state_is_a_no_op()
    {
        var s0 = DocumentState.Empty(new PxSize(10, 10));
        var h = new EditHistory(s0);
        int changes = 0;
        h.Changed += () => changes++;
        var s1 = s0.Put(new StepAnnotation(1, Red, new PointD(5, 5)));
        h.Push(s1, "Step");
        h.Undo();
        Assert.True(h.CanRedo);
        var s2 = s0.Put(new StepAnnotation(2, Red, new PointD(6, 6)));
        h.Push(s2, "Step");
        Assert.False(h.CanRedo);
        Assert.False(h.Push(s2, "again"));
        Assert.False(h.Push(s2 with { }, "copy with the same list and crop"));
        Assert.Equal(3, changes);
    }

    [Fact]
    public void History_random_walk_keeps_every_state_reachable()
    {
        var rng = new Random(7);
        var states = new List<DocumentState> { DocumentState.Empty(new PxSize(200, 200)) };
        var h = new EditHistory(states[0]);
        for (int i = 1; i <= 50; i++)
        {
            var next = rng.Next(3) == 0 && !states[^1].Annotations.IsEmpty
                ? states[^1].Remove(states[^1].Annotations[0].Id)
                : states[^1].Put(new RectangleAnnotation(i, Red, new RectD(rng.Next(100), rng.Next(100), 10, 10)));
            h.Push(next, "edit");
            states.Add(next);
        }
        for (int i = states.Count - 2; i >= 0; i--)
        {
            Assert.True(h.Undo());
            Assert.Same(states[i], h.Current);
        }
        for (int i = 1; i < states.Count; i++)
        {
            Assert.True(h.Redo());
            Assert.Same(states[i], h.Current);
        }
    }

    [Fact]
    public void Document_put_replaces_in_place_and_keeps_z_order()
    {
        var s = DocumentState.Empty(new PxSize(10, 10))
            .Put(new StepAnnotation(1, Red, new PointD(1, 1)))
            .Put(new StepAnnotation(2, Red, new PointD(2, 2)))
            .Put(new StepAnnotation(3, Red, new PointD(3, 3)));
        var moved = s.Put(new StepAnnotation(2, Red, new PointD(9, 9)));
        Assert.Equal([1L, 2L, 3L], moved.Annotations.Select(a => a.Id));
        Assert.Equal(new PointD(9, 9), ((StepAnnotation)moved.Find(2)!).Center);
        Assert.True(moved.HasEdits(new PxSize(10, 10)));
        Assert.False(DocumentState.Empty(new PxSize(10, 10)).HasEdits(new PxSize(10, 10)));
        Assert.True(DocumentState.Empty(new PxSize(10, 10)).WithCrop(new PxRect(0, 0, 5, 5)).HasEdits(new PxSize(10, 10)));
    }

    // ------------------------------------------------------------------ constraints and geometry

    [Theory]
    [InlineData(50, 20, 50, 50)]
    [InlineData(-30, 10, -30, 30)]
    [InlineData(5, -40, 40, -40)]
    public void Shift_square_uses_the_longer_side_and_keeps_the_direction(double dx, double dy, double ex, double ey)
    {
        var a = new PointD(100, 100);
        Assert.Equal(new PointD(100 + ex, 100 + ey), Constrain.Square(a, new PointD(100 + dx, 100 + dy)));
    }

    [Theory]
    [InlineData(100, 8, 0)]     // nearly horizontal -> 0 degrees
    [InlineData(100, 90, 45)]   // close to the diagonal -> 45
    [InlineData(-5, 100, 90)]   // nearly vertical (down) -> 90
    [InlineData(-100, -95, -135)]
    public void Shift_45_snaps_the_angle_and_keeps_the_length(double dx, double dy, double degrees)
    {
        var a = new PointD(10, 10);
        var p = Constrain.Angle45(a, new PointD(10 + dx, 10 + dy));
        var d = p - a;
        Assert.Equal(Math.Sqrt(dx * dx + dy * dy), d.Length, 6);
        Assert.Equal(degrees, Math.Atan2(d.Y, d.X) * 180 / Math.PI, 6);
    }

    private sealed class FixedText(double width, double height) : ITextMeasurer
    {
        public TextLayoutInfo Measure(string text, StrokeSize size, double unitScale) =>
            new([new TextLineInfo(0, text.Length, 0, height, width, [0, text.Length], [0, width])], width, height);
    }

    [Fact]
    public void Hit_testing_finds_the_topmost_annotation_within_tolerance()
    {
        var text = new FixedText(60, 20);
        Annotation[] list =
        [
            new RectangleAnnotation(1, Red, new RectD(10, 10, 100, 60)),
            new LineAnnotation(2, Red, new PointD(0, 100), new PointD(100, 100)),
            new TextAnnotation(3, Red, new PointD(150, 10), "hello"),
            new StepAnnotation(4, Red, new PointD(200, 100)),
            new EllipseAnnotation(5, Red, new RectD(20, 20, 40, 40)), // on top of the rectangle
        ];
        Assert.Equal(5, AnnotationGeometry.HitTop(list, new PointD(40, 40), 2, 1, text)?.Id);  // ellipse over rect
        Assert.Equal(1, AnnotationGeometry.HitTop(list, new PointD(100, 15), 2, 1, text)?.Id); // rect, outside the ellipse
        Assert.Equal(1, AnnotationGeometry.HitTop(list, new PointD(111, 40), 2, 1, text)?.Id); // rect edge + tolerance
        Assert.Equal(2, AnnotationGeometry.HitTop(list, new PointD(50, 103), 2, 1, text)?.Id); // half stroke (2) + 2
        Assert.Null(AnnotationGeometry.HitTop(list, new PointD(50, 106), 1, 1, text));
        Assert.Equal(3, AnnotationGeometry.HitTop(list, new PointD(180, 25), 2, 1, text)?.Id);
        Assert.Equal(4, AnnotationGeometry.HitTop(list, new PointD(214, 100), 1, 1, text)?.Id); // radius 15
        Assert.Null(AnnotationGeometry.HitTop(list, new PointD(130, 140), 2, 1, text));
    }

    [Fact]
    public void Pen_hit_test_follows_the_stroke_not_its_bounding_box()
    {
        var pen = new PenAnnotation(1, Red, [new PointD(0, 0), new PointD(100, 100)]);
        var text = new FixedText(1, 1);
        Assert.True(AnnotationGeometry.HitTest(pen, new PointD(50, 52), 2, 1, text));
        Assert.False(AnnotationGeometry.HitTest(pen, new PointD(90, 10), 2, 1, text));
    }

    [Fact]
    public void Resizing_a_rectangle_keeps_the_opposite_corner_and_can_be_constrained()
    {
        var r = new RectD(10, 10, 40, 20);
        var se = AnnotationGeometry.ResizeRect(r, HandleKind.SouthEast, new PointD(80, 35), constrain: false);
        Assert.Equal(new RectD(10, 10, 70, 25), se);
        var square = AnnotationGeometry.ResizeRect(r, HandleKind.SouthEast, new PointD(80, 35), constrain: true);
        Assert.Equal(new RectD(10, 10, 70, 70), square);
        var flipped = AnnotationGeometry.ResizeRect(r, HandleKind.East, new PointD(0, 0), constrain: false);
        Assert.Equal(new RectD(0, 10, 10, 20), flipped); // dragged past the left edge: normalised
        var north = AnnotationGeometry.ResizeRect(r, HandleKind.North, new PointD(999, 0), constrain: false);
        Assert.Equal(new RectD(10, 0, 40, 30), north);   // an edge handle moves one edge only
    }

    [Fact]
    public void Resizing_segment_ends_and_pen_strokes()
    {
        var text = new FixedText(1, 1);
        var arrow = new ArrowAnnotation(1, Red, new PointD(0, 0), new PointD(100, 0));
        var a2 = (ArrowAnnotation)AnnotationGeometry.Resize(arrow, HandleKind.Tip, new PointD(100, 90), constrain: true, 1, text);
        Assert.Equal(0, a2.Tail.X);
        Assert.Equal(a2.Tip.X, a2.Tip.Y, 6); // 45 degrees
        var pen = new PenAnnotation(2, Red, [new PointD(0, 0), new PointD(10, 20), new PointD(20, 10)]);
        var bounds = RectD.Bounds(pen.Points);
        var scaled = (PenAnnotation)AnnotationGeometry.Resize(pen, HandleKind.SouthEast, new PointD(40, 40), false, 1, text);
        Assert.Equal(new RectD(0, 0, 40, 40), RectD.Bounds(scaled.Points));
        Assert.Equal(new RectD(0, 0, 20, 20), bounds);
    }

    [Fact]
    public void Handles_by_kind()
    {
        var text = new FixedText(10, 10);
        Assert.Equal(8, AnnotationGeometry.Handles(new RectangleAnnotation(1, Red, new RectD(0, 0, 10, 10)), 1, text).Count);
        Assert.Equal([HandleKind.Tail, HandleKind.Tip], AnnotationGeometry.Handles(new LineAnnotation(1, Red, default, new PointD(5, 5)), 1, text).Select(h => h.Kind));
        Assert.Empty(AnnotationGeometry.Handles(new TextAnnotation(1, Red, default, "x"), 1, text));
        Assert.Empty(AnnotationGeometry.Handles(new StepAnnotation(1, Red, default), 1, text));
        var handles = AnnotationGeometry.RectHandles(new RectD(0, 0, 100, 50));
        Assert.Equal(HandleKind.SouthEast, AnnotationGeometry.HandleAt(handles, new PointD(97, 48), 6));
        Assert.Equal(HandleKind.None, AnnotationGeometry.HandleAt(handles, new PointD(50, 25), 6));
    }

    [Fact]
    public void Step_numbering_is_by_z_order_and_renumbers_after_a_delete()
    {
        var s = DocumentState.Empty(new PxSize(10, 10))
            .Put(new StepAnnotation(10, Red, default))
            .Put(new RectangleAnnotation(11, Red, new RectD(0, 0, 2, 2)))
            .Put(new StepAnnotation(12, Red, default))
            .Put(new StepAnnotation(13, Red, default));
        Assert.Equal(new Dictionary<long, int> { [10] = 1, [12] = 2, [13] = 3 }, StepNumbering.Compute(s.Annotations));
        Assert.Equal(new Dictionary<long, int> { [12] = 1, [13] = 2 }, StepNumbering.Compute(s.Remove(10).Annotations));
    }

    // ------------------------------------------------------------------ style

    [Theory]
    [InlineData(StrokeSize.Small, 1.0, 2)]
    [InlineData(StrokeSize.Medium, 1.0, 4)]
    [InlineData(StrokeSize.Large, 1.0, 8)]
    [InlineData(StrokeSize.Small, 1.5, 3)]
    [InlineData(StrokeSize.Medium, 1.5, 6)]
    [InlineData(StrokeSize.Large, 1.5, 12)]
    public void Stroke_widths_are_whole_pixels_scaled_by_dpi(StrokeSize size, double scale, int expected) =>
        Assert.Equal(expected, StyleMetrics.StrokeWidth(size, scale));

    [Fact]
    public void Pixelate_block_is_never_below_10_px()
    {
        foreach (var size in Enum.GetValues<StrokeSize>())
        {
            foreach (var scale in new[] { 0.25, 0.5, 1, 1.25, 1.5, 2, 3 }) Assert.True(StyleMetrics.PixelateBlock(size, scale) >= 10);
        }
    }

    [Fact]
    public void Palette_has_eight_swatches_with_the_accent_first()
    {
        Assert.Equal(8, EditorPalette.Keys.Count);
        Assert.Equal(EditorPalette.Keys.Count, EditorPalette.Names.Count);
        Assert.Equal("accent", EditorPalette.Keys[0]);
        var accent = Argb.FromRgb(1, 2, 3);
        Assert.Equal(accent, EditorPalette.Resolve("accent", accent));
        Assert.Equal(new Argb(0xFFE81123), EditorPalette.Resolve("#E81123", accent));
        Assert.Equal(accent, EditorPalette.Resolve("not a colour", accent));
        Assert.Equal("#E81123", EditorPalette.Normalize("#e81123"));
        Assert.Equal("#123456", EditorPalette.Normalize("#123456"));
        Assert.Equal("accent", EditorPalette.Normalize("#80123456")); // translucent colours are not offered
        Assert.Equal("accent", EditorPalette.Normalize(null));
        Assert.True(Argb.TryParse("#0078D4", out var c) && c.ToString() == "#0078D4");
    }

    [Fact]
    public void Editor_style_survives_a_settings_round_trip()
    {
        var fs = new FakeFileSystem();
        var store = new SettingsStore(@"C:\p\settings.json", fs, new FakeClock(DateTimeOffset.Now));
        var s = new AppSettings { Editor = new EditorSettings { DefaultColor = "#16C60C", DefaultStroke = StrokeSize.Large } };
        store.Save(s);
        var loaded = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, loaded.Status);
        Assert.Equal("#16C60C", loaded.Settings.Editor.DefaultColor);
        Assert.Equal(StrokeSize.Large, loaded.Settings.Editor.DefaultStroke);
        Assert.Contains("\"defaultStroke\": \"Large\"", fs.Text(@"C:\p\settings.json"), StringComparison.Ordinal);

        fs.Put(@"C:\p\settings.json", """{ "editor": { "defaultColor": "pink", "defaultStroke": "Small" } }""");
        var fixedUp = store.Load();
        Assert.Equal("accent", fixedUp.Settings.Editor.DefaultColor);
        Assert.Equal(StrokeSize.Small, fixedUp.Settings.Editor.DefaultStroke);
        Assert.Contains(fixedUp.Issues, i => i.Contains("pink", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ pixelate maths

    [Fact]
    public void Pixelate_blocks_tile_the_area_exactly()
    {
        var area = new PxRect(3, 4, 25, 21);
        var blocks = PixelateMath.Blocks(area, 10).ToList();
        Assert.Equal(9, blocks.Count); // 3 x 3: 10, 10, 5 by 10, 10, 1
        Assert.Equal(area.Area, blocks.Sum(b => b.Area));
        Assert.Equal(new PxRect(23, 24, 5, 1), blocks[^1]);
        Assert.Equal(new PxRect(0, 0, 50, 40), PixelateMath.Area(new RectD(-10.2, -3, 70, 80), new PxSize(50, 40)));
    }

    [Fact]
    public void Pixelate_mean_rounds_to_nearest_and_flattens_transparency_on_white()
    {
        using var px = PixelBuffer.Allocate(new PxSize(2, 1));
        px.SetPixel(0, 0, 0xFF000000);
        px.SetPixel(1, 0, 0xFF0000FF);
        px.IsOpaque = true;
        Assert.Equal(0xFF000080u, PixelateMath.MeanColor(px, new PxRect(0, 0, 2, 1))); // (0 + 255) / 2 = 127.5 -> 128
        using var clear = PixelBuffer.Allocate(new PxSize(1, 1)); // transparent premultiplied black
        Assert.Equal(0xFFFFFFFFu, PixelateMath.MeanColor(clear, new PxRect(0, 0, 1, 1)));
    }

    // ------------------------------------------------------------------ text editing

    [Fact]
    public void Text_editing_moves_and_deletes_whole_grapheme_clusters()
    {
        var t = new TextEditSession(1, default, Red, null);
        t.Insert("a\U0001F44D\U0001F3FDb");          // thumbs up + skin tone = one element (4 chars)
        Assert.Equal(6, t.Caret);
        t.MoveLeft();                                // before b
        t.MoveLeft();                                // before the emoji
        Assert.Equal(1, t.Caret);
        t.Delete();                                  // deletes the whole emoji
        Assert.Equal("ab", t.Text);
        t.End();
        t.Insert("c\u0301");                          // c + combining acute
        t.Backspace();                               // removes both
        Assert.Equal("ab", t.Text);
    }

    [Fact]
    public void Text_editing_newlines_words_home_end_and_control_characters()
    {
        var t = new TextEditSession(1, default, Red, null);
        t.Insert("hello world");
        t.NewLine();
        t.Insert("second\tline\r\nthird");
        Assert.Equal("hello world\nsecondline\nthird", t.Text); // tab dropped, CRLF normalised
        t.Home();
        Assert.Equal(t.Text.LastIndexOf('\n') + 1, t.Caret);
        t.MoveLeft(word: true);                       // to the start of the previous line's last word... or the newline
        t.End();
        Assert.Equal(t.Text.IndexOf("\nthird", StringComparison.Ordinal), t.Caret);
        t.Backspace(word: true);
        Assert.Equal("hello world\n\nthird", t.Text);
    }

    [Fact]
    public void Ime_composition_is_shown_but_not_committed_until_inserted()
    {
        var t = new TextEditSession(1, new PointD(5, 5), Red, null);
        t.Insert("x");
        t.SetPreedit("\u306B\u307B", 1);
        Assert.Equal("x\u306B\u307B", t.DisplayText);
        Assert.Equal("x", t.Text);
        Assert.Equal(2, t.DisplayCaret);
        Assert.Equal("x\u306B\u307B", t.ToAnnotation().Text);
        t.Insert("\u65E5\u672C");                       // the IME commits
        Assert.Equal("x\u65E5\u672C", t.Text);
        Assert.Equal("", t.Preedit);
    }

    [Fact]
    public void Editing_existing_text_starts_with_its_content()
    {
        var original = new TextAnnotation(7, Red, new PointD(3, 4), "abc");
        var t = new TextEditSession(7, original.Origin, Red, original);
        Assert.Equal("abc", t.Text);
        Assert.Equal(3, t.Caret);
        Assert.Same(original, t.Original);
    }

    [Fact]
    public void Synthetic_pattern_is_deterministic_and_position_based()
    {
        using var a = TestPattern.Create(new PxRect(-100, -50, 64, 48));
        using var b = TestPattern.Create(new PxRect(-100, -50, 64, 48));
        Assert.True(a.ContentEquals(b));
        Assert.Equal(TestPattern.At(-80, -40), a.GetPixel(20, 10));
        var colours = new HashSet<uint>();
        for (int y = 0; y < 840; y += 11)
        {
            for (int x = 0; x < 1280; x += 13) colours.Add(TestPattern.At(x, y));
        }
        Assert.True(colours.Count > 50, $"{colours.Count} colours");
    }

    [Fact]
    public void Scene_diff_finds_added_removed_changed_and_renumbered_annotations()
    {
        var r = new BoxRenderer();
        var s1 = new StepAnnotation(1, Red, new PointD(10, 10));
        var s2 = new StepAnnotation(2, Red, new PointD(50, 10));
        var rect = new RectangleAnnotation(3, Red, new RectD(100, 100, 10, 10));
        var before = ImmutableList.Create<Annotation>(s1, s2, rect);
        var bounds = new PxRect(0, 0, 300, 300);
        Assert.Empty(SceneDiff.Dirty(r, before, before, 1, bounds));
        // Deleting step 1 dirties it and step 2 (renumbered); the rectangle is untouched.
        var dirty = SceneDiff.Dirty(r, before, before.RemoveAt(0), 1, bounds);
        Assert.Contains(dirty, d => d.Contains(new PxPoint(10, 10)));
        Assert.Contains(dirty, d => d.Contains(new PxPoint(50, 10)));
        Assert.DoesNotContain(dirty, d => d.Contains(new PxPoint(105, 105)));
        // Moving the rectangle dirties old and new places.
        var moved = before.SetItem(2, rect.Translate(100, 0));
        var d2 = SceneDiff.Dirty(r, before, moved, 1, bounds);
        Assert.Contains(d2, d => d.Contains(new PxPoint(105, 105)));
        Assert.Contains(d2, d => d.Contains(new PxPoint(205, 105)));
    }

    [Fact]
    public void Tile_runs_cover_each_touched_tile_exactly_once()
    {
        // The four sides of a big outline: overlapping corners, an empty middle.
        var canvas = new PxSize(1000, 700);
        PxRect[] sides = [new(100, 100, 800, 10), new(100, 590, 800, 10), new(100, 100, 10, 500), new(890, 100, 10, 500)];
        var runs = SceneDiff.ToTileRuns(sides, 100, canvas);
        var tiles = new HashSet<(int, int)>();
        foreach (var r in runs)
        {
            Assert.Equal(0, r.X % 100);
            Assert.Equal(0, r.Y % 100);
            for (int y = r.Y; y < r.Bottom; y += 100)
            {
                for (int x = r.X; x < r.Right; x += 100) Assert.True(tiles.Add((x, y)), $"tile {x},{y} twice");
            }
        }
        // Rows 1 and 5 fully (cols 1..8), rows 2..4 only the two side columns: 8 + 8 + 3 * 2 = 22 tiles, not the 40 of the box.
        Assert.Equal(22, tiles.Count);
        Assert.DoesNotContain((400, 300), tiles);
        // Normalize keeps such sides apart instead of merging them into their (mostly empty) bounding box.
        Assert.Equal(4, SceneDiff.Normalize([.. sides], new PxRect(PxPoint.Origin, canvas)).Count);
    }

    /// <summary>Footprint = rounded bounds + 2, enough for diff tests without Skia.</summary>
    private sealed class BoxRenderer : IImageRenderer
    {
        public void RenderRegion(RenderScene scene, PixelBuffer canvas, PxRect region) { }

        public IReadOnlyList<PxRect> Footprint(Annotation annotation, double unitScale) =>
            [AnnotationGeometry.Bounds(annotation, unitScale, new FixedText(10, 10)).Inflate(2).ToPxRectOutside()];

        public IReadOnlyList<PxRect>? ChangeFootprint(Annotation before, Annotation after, double unitScale) => null;

        public int TileSize => 64;
    }
}
