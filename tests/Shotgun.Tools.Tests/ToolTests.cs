using Shotgun.Core.Capture;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;
using Shotgun.Rendering;

namespace Shotgun.Tools.Tests;

/// <summary>An editor without UI: a synthetic capture, the real renderer, the real tools and controller.</summary>
internal sealed class Rig : IDisposable
{
    public static readonly SkiaImageRenderer Renderer = new();
    public static readonly Argb Accent = Argb.FromRgb(0, 120, 212);

    public Rig(int w = 400, int h = 300, double scale = 1.0, OutputStage? outputs = null)
    {
        var mon = new MonitorInfo(@"\\.\DISPLAY9", new PxRect(0, 0, 1920, 1080), new PxRect(0, 0, 1920, 1040), (int)Math.Round(96 * scale), true);
        var px = TestPattern.Create(new PxRect(0, 0, w, h));
        var capture = new CaptureResult(px, new PxRect(0, 0, w, h), mon, [mon], DateTimeOffset.Now, "test", new CaptureRequest("test", 0, Automated: true));
        Session = new EditorSession(capture, Renderer, new PngEncoder(), outputs ?? new OutputStage([]), new CaptureContext(capture.CapturedAt, capture.Selection, mon, 1, "test"));
        Session.ShowState(Session.Document);
        Tools = new EditorToolRegistry();
        foreach (var t in new IEditorTool[] { new SelectTool(), new RectangleTool(), new EllipseTool(), new LineTool(), new ArrowTool(), new PenTool(), new HighlighterTool(), new TextTool(), new StepTool(), new PixelateTool(), new CropTool() })
        {
            Tools.Register(t);
        }
        C = new EditorController(Session, Tools, Renderer.Text, () => Accent, "accent", StrokeSize.Medium);
    }

    public EditorSession Session { get; }

    public EditorToolRegistry Tools { get; }

    public EditorController C { get; }

    public DocumentState Doc => Session.Document;

    public T Use<T>(string id) where T : IEditorTool
    {
        Assert.True(C.SelectTool(id));
        return (T)C.ActiveTool;
    }

    public void Use(string id) => Assert.True(C.SelectTool(id));

    public void Drag(double x0, double y0, double x1, double y1, ToolModifiers m = ToolModifiers.None, int steps = 6)
    {
        C.PointerDown(new ToolPointer(x0, y0, m));
        for (int i = 1; i <= steps; i++) C.PointerMove(new ToolPointer(x0 + (x1 - x0) * i / steps, y0 + (y1 - y0) * i / steps, m));
        C.PointerUp(new ToolPointer(x1, y1, m));
    }

    public void Click(double x, double y, int clicks = 1, ToolModifiers m = ToolModifiers.None)
    {
        C.PointerDown(new ToolPointer(x, y, m, clicks));
        C.PointerUp(new ToolPointer(x, y, m, clicks));
    }

    /// <summary>The session canvas equals a from-scratch render of the shown state (the incremental path is exact).</summary>
    public void AssertCanvasIsExact()
    {
        using var full = ImageComposer.RenderFinal(Renderer, new RenderScene(Session.Capture.Pixels, C.Displayed.Annotations, Session.UnitScale), new PxRect(PxPoint.Origin, Session.ImageSize));
        Assert.Equal(0, Session.Canvas.CountDifferentPixels(full));
    }

    public void Dispose() => Session.Dispose();
}

public sealed class ToolTests
{
    [Theory]
    [InlineData("rectangle", typeof(RectangleAnnotation))]
    [InlineData("ellipse", typeof(EllipseAnnotation))]
    [InlineData("highlighter", typeof(HighlighterAnnotation))]
    [InlineData("pixelate", typeof(PixelateAnnotation))]
    [InlineData("line", typeof(LineAnnotation))]
    [InlineData("arrow", typeof(ArrowAnnotation))]
    [InlineData("pen", typeof(PenAnnotation))]
    public void Drawing_tools_create_their_annotation_select_it_and_one_undo_removes_it(string tool, Type kind)
    {
        using var rig = new Rig();
        rig.Use(tool);
        rig.Drag(40.4, 50.6, 200.2, 160.7);
        var a = Assert.Single(rig.Doc.Annotations);
        Assert.IsType(kind, a);
        Assert.Equal(a.Id, rig.C.Selection);
        Assert.Equal(Rig.Accent, a.Style.Color);
        Assert.Equal(StrokeSize.Medium, a.Style.Size);
        if (a is IRectAnnotation r) Assert.Equal(new RectD(40, 51, 160, 110), r.Rect); // whole pixels
        rig.AssertCanvasIsExact();
        Assert.True(rig.C.Undo());
        Assert.Empty(rig.Doc.Annotations);
        Assert.Null(rig.C.Selection);
        rig.AssertCanvasIsExact();
    }

    [Theory]
    [InlineData("rectangle")]
    [InlineData("ellipse")]
    [InlineData("line")]
    [InlineData("arrow")]
    [InlineData("pixelate")]
    public void A_click_without_dragging_creates_nothing(string tool)
    {
        using var rig = new Rig();
        rig.Use(tool);
        rig.Click(100, 100);
        Assert.Empty(rig.Doc.Annotations);
        Assert.False(rig.Session.History.CanUndo);
        rig.AssertCanvasIsExact();
    }

    [Fact]
    public void Shift_makes_squares_circles_and_45_degree_lines()
    {
        using var rig = new Rig();
        rig.Use("rectangle");
        rig.Drag(10, 10, 110, 60, ToolModifiers.Shift);
        var rect = (RectangleAnnotation)rig.Doc.Annotations[^1];
        Assert.Equal(rect.Rect.Width, rect.Rect.Height);
        rig.Use("ellipse");
        rig.Drag(300, 200, 250, 120, ToolModifiers.Shift);
        var ell = (EllipseAnnotation)rig.Doc.Annotations[^1];
        Assert.Equal(ell.Rect.Width, ell.Rect.Height);
        Assert.Equal(new PointD(300, 200), ell.Rect.BottomRight);
        foreach (var tool in new[] { "line", "arrow", "arrow" })
        {
            // The same start point each time: a new arrow from the tail of the selected one is a new arrow.
            rig.Use(tool);
            rig.Drag(50, 250, 150, 170, ToolModifiers.Shift);
            var s = (ISegmentAnnotation)rig.Doc.Annotations[^1];
            var d = s.Tip - s.Tail;
            Assert.Equal(-45, Math.Atan2(d.Y, d.X) * 180 / Math.PI, 6);
        }
        Assert.Equal(5, rig.Doc.Annotations.Count);
    }

    [Fact]
    public void Select_clicks_the_topmost_moves_by_whole_pixels_and_undo_restores()
    {
        using var rig = new Rig();
        rig.Use("rectangle");
        rig.Drag(20, 20, 220, 150);
        rig.Use("ellipse");
        rig.Drag(60, 40, 160, 120);
        long ellipse = rig.Doc.Annotations[^1].Id, rect = rig.Doc.Annotations[0].Id;
        rig.Use("select");
        rig.Click(61, 80);                                // the ellipse's outline (left)
        Assert.Equal(ellipse, rig.C.Selection);
        rig.Click(218, 140);                              // the rectangle's outline (right)
        Assert.Equal(rect, rig.C.Selection);
        rig.Click(390, 290);
        Assert.Null(rig.C.Selection);
        rig.Click(110, 80);                               // inside both outlines: nothing (what is under them stays clickable)
        Assert.Null(rig.C.Selection);
        rig.Click(61, 80);

        var before = rig.Doc;
        rig.Drag(110, 80, 140.4, 90.6);                   // drag the selected ellipse from its inside
        var moved = (EllipseAnnotation)rig.Doc.Find(ellipse)!;
        Assert.Equal(new RectD(90, 51, 100, 80), moved.Rect);
        rig.AssertCanvasIsExact();
        Assert.True(rig.C.Undo());
        Assert.Same(before, rig.Doc);
        rig.AssertCanvasIsExact();

        rig.Drag(110, 80, 160, 95, ToolModifiers.Shift);   // Shift: horizontal only
        Assert.Equal(new RectD(110, 40, 100, 80), ((EllipseAnnotation)rig.Doc.Find(ellipse)!).Rect);
    }

    [Fact]
    public void Handles_resize_the_selected_annotation()
    {
        using var rig = new Rig();
        rig.Use("rectangle");
        rig.Drag(50, 50, 150, 100);
        long id = rig.Doc.Annotations[0].Id;
        rig.Use("select");
        rig.Click(100, 50);
        Assert.Equal(id, rig.C.Selection);
        rig.Drag(150, 100, 250, 180);                      // south-east handle
        Assert.Equal(new RectD(50, 50, 200, 130), ((RectangleAnnotation)rig.Doc.Find(id)!).Rect);
        Assert.Equal("Resize", rig.Session.History.UndoLabel);

        rig.Use("arrow");
        rig.Drag(300, 250, 350, 200);
        long arrow = rig.Doc.Annotations[^1].Id;
        Assert.Equal(arrow, rig.C.Selection);              // newly drawn shapes are selected...
        rig.Drag(350, 200, 390, 120);                      // ...and their handles work in the drawing tool too
        Assert.Equal(new PointD(390, 120), ((ArrowAnnotation)rig.Doc.Find(arrow)!).Tip);
        Assert.Equal(2, rig.Doc.Annotations.Count);
        rig.AssertCanvasIsExact();
    }

    [Fact]
    public void A_click_on_a_handle_does_not_resize_and_a_drag_keeps_the_grab_offset()
    {
        using var rig = new Rig();
        rig.Use("rectangle");
        rig.Drag(50, 50, 150, 100);
        long id = rig.Doc.Annotations[0].Id;
        var original = rig.Doc.Find(id);
        int undo = rig.Session.History.UndoDepth;
        rig.Use("select");
        rig.Click(100, 50);
        rig.Click(153, 103);                               // 3 px off the south-east handle: press and release
        Assert.Same(original, rig.Doc.Find(id));
        Assert.Equal(undo, rig.Session.History.UndoDepth); // no "Resize" for a click
        rig.C.PointerDown(new ToolPointer(153, 103, ToolModifiers.None));
        rig.C.PointerMove(new ToolPointer(154, 104, ToolModifiers.None)); // below the 3-DIP threshold: nothing yet
        Assert.Same(original, rig.C.Displayed.Find(id));
        rig.C.PointerMove(new ToolPointer(183, 123, ToolModifiers.None));
        rig.C.PointerUp(new ToolPointer(183, 123, ToolModifiers.None));
        // The corner moved by the pointer's travel (30, 20), not to the pointer (which was grabbed 3 px off the corner).
        Assert.Equal(new RectD(50, 50, 130, 70), ((RectangleAnnotation)rig.Doc.Find(id)!).Rect);
        Assert.Equal("Resize", rig.Session.History.UndoLabel);
        rig.AssertCanvasIsExact();
    }

    [Fact]
    public void A_resize_never_collapses_a_shape()
    {
        using var rig = new Rig();
        rig.Use("rectangle");
        rig.Drag(50, 50, 150, 100);
        long rect = rig.Doc.Annotations[^1].Id;
        rig.Drag(150, 100, 50.4, 50.4);                    // the south-east handle onto the north-west corner
        var r = ((RectangleAnnotation)rig.Doc.Find(rect)!).Rect;
        Assert.True(r.Width >= 2 && r.Height >= 2, $"collapsed to {r}");
        rig.Use("arrow");
        rig.Drag(200, 200, 300, 250);
        long arrow = rig.Doc.Annotations[^1].Id;
        rig.Drag(300, 250, 200.5, 200.5);                  // the tip onto the tail
        var a = (ArrowAnnotation)rig.Doc.Find(arrow)!;
        Assert.True(PointD.Distance(a.Tail, a.Tip) >= 3, $"arrow collapsed: {a.Tail} -> {a.Tip}");
        rig.AssertCanvasIsExact();
    }

    [Fact]
    public void Text_under_a_callout_box_is_edited_by_the_text_tool_and_by_double_click()
    {
        using var rig = new Rig();
        rig.Use("text");
        rig.Click(80, 100);
        rig.C.TextInput("label");
        rig.C.KeyDown(EditorKey.Enter, ToolModifiers.None);
        var text = (TextAnnotation)rig.Doc.Annotations[0];
        rig.Use("highlighter");
        rig.Drag(60, 70, 240, 140);                        // a marker over the label (filled, on top)
        rig.Use("rectangle");
        rig.Drag(50, 60, 250, 150);                        // and a box around both
        Assert.Equal(3, rig.Doc.Annotations.Count);
        var inside = new PointD(text.Origin.X + 10, text.Origin.Y + 8);
        rig.Use("text");
        rig.Click(inside.X, inside.Y);
        Assert.Equal(text.Id, rig.C.TextEdit?.Id);         // the existing label, not a new text on the box
        rig.C.KeyDown(EditorKey.Escape, ToolModifiers.None);
        rig.Use("select");
        rig.Click(inside.X, inside.Y);
        rig.Click(inside.X, inside.Y, clicks: 2);
        Assert.Equal(text.Id, rig.C.TextEdit?.Id);
        rig.C.KeyDown(EditorKey.Escape, ToolModifiers.None);
        Assert.Equal(3, rig.Doc.Annotations.Count);
    }

    [Fact]
    public void A_stroke_or_colour_pick_during_a_drag_applies_to_the_gesture_as_one_undo_step()
    {
        using var rig = new Rig();
        rig.Use("rectangle");
        rig.C.PointerDown(new ToolPointer(40, 40, ToolModifiers.None));
        rig.C.PointerMove(new ToolPointer(160, 120, ToolModifiers.None));
        rig.C.SetStroke(StrokeSize.Large);                 // key 3 while drawing
        Assert.Equal(StrokeSize.Large, rig.C.Displayed.Annotations[^1].Style.Size); // the preview shows it at once
        rig.C.PointerUp(new ToolPointer(160, 120, ToolModifiers.None));
        Assert.Equal(StrokeSize.Large, rig.Doc.Annotations[^1].Style.Size);
        Assert.Equal(1, rig.Session.History.UndoDepth);   // the drawing only, no separate "Stroke size"
        rig.AssertCanvasIsExact();

        // Moving the selected rectangle and picking a colour while it is held: one "Move" with the new colour.
        long id = rig.Doc.Annotations[^1].Id;
        rig.Use("select");
        rig.C.Selection = id;
        rig.C.PointerDown(new ToolPointer(100, 80, ToolModifiers.None));
        rig.C.PointerMove(new ToolPointer(120, 90, ToolModifiers.None));
        rig.C.SetColor("#16C60C");
        rig.C.PointerMove(new ToolPointer(130, 95, ToolModifiers.None));
        Assert.Equal(new Argb(0xFF16C60C), rig.C.Displayed.Find(id)!.Style.Color);
        rig.C.PointerUp(new ToolPointer(130, 95, ToolModifiers.None));
        var moved = (RectangleAnnotation)rig.Doc.Find(id)!;
        Assert.Equal(new Argb(0xFF16C60C), moved.Style.Color);
        Assert.Equal(new RectD(70, 55, 120, 80), moved.Rect);
        Assert.Equal(2, rig.Session.History.UndoDepth);
        Assert.Equal("Move", rig.Session.History.UndoLabel);
        rig.AssertCanvasIsExact();
    }

    [Fact]
    public void Style_picks_that_change_nothing_visible_record_no_undo_step()
    {
        using var rig = new Rig();
        rig.Use("highlighter");
        rig.Drag(40, 40, 200, 100);
        int depth = rig.Session.History.UndoDepth;
        rig.C.SetStroke(StrokeSize.Large);                 // a highlighter has no stroke
        Assert.Equal(depth, rig.Session.History.UndoDepth);
        Assert.Equal(StrokeSize.Medium, rig.Doc.Annotations[^1].Style.Size);
        rig.Use("pixelate");
        rig.Drag(220, 40, 380, 140);
        depth = rig.Session.History.UndoDepth;
        rig.C.SetColor("#E81123");                         // pixelate has no colour
        Assert.Equal(depth, rig.Session.History.UndoDepth);
        rig.C.SetStroke(StrokeSize.Small);                 // ... but its stroke size is its block size
        Assert.Equal(depth + 1, rig.Session.History.UndoDepth);
        Assert.Equal(StrokeSize.Small, rig.Doc.Annotations[^1].Style.Size);
    }

    [Fact]
    public void A_lost_pointer_capture_cancels_the_gesture()
    {
        using var rig = new Rig();
        rig.Use("rectangle");
        rig.C.PointerDown(new ToolPointer(40, 40, ToolModifiers.None));
        rig.C.PointerMove(new ToolPointer(160, 120, ToolModifiers.None));
        Assert.Single(rig.C.Displayed.Annotations);
        Assert.True(rig.C.CancelGesture());
        Assert.False(rig.C.IsDragging);
        Assert.Empty(rig.C.Displayed.Annotations);
        rig.C.PointerMove(new ToolPointer(200, 200, ToolModifiers.None)); // hovering afterwards draws nothing
        rig.C.PointerUp(new ToolPointer(200, 200, ToolModifiers.None));
        Assert.Empty(rig.Doc.Annotations);
        Assert.False(rig.C.CancelGesture());
        rig.AssertCanvasIsExact();
    }

    [Fact]
    public void A_click_elsewhere_keeps_an_open_ime_composition()
    {
        using var rig = new Rig();
        rig.Use("text");
        rig.Click(50, 60);
        rig.C.TextInput("ab");
        rig.C.SetPreedit("\u306B\u307B\u3093", 3);
        rig.Click(300, 250);                               // commits the edit (and starts a new one there)
        var t = Assert.IsType<TextAnnotation>(Assert.Single(rig.Doc.Annotations));
        Assert.Equal("ab\u306B\u307B\u3093", t.Text);
        rig.C.EndInteraction();
        rig.AssertCanvasIsExact();
    }

    [Fact]
    public void Redo_while_typing_does_nothing_and_keeps_the_redo_stack()
    {
        using var rig = new Rig();
        rig.Use("rectangle");
        rig.Drag(20, 20, 120, 80);
        rig.C.Undo();
        Assert.True(rig.Session.History.CanRedo);
        rig.Use("text");
        rig.Click(200, 150);
        rig.C.TextInput("typing");
        Assert.False(rig.C.Redo());
        Assert.NotNull(rig.C.TextEdit);                    // still typing
        Assert.True(rig.Session.History.CanRedo);
        rig.C.KeyDown(EditorKey.Escape, ToolModifiers.None); // commits the text: that is a new edit
        Assert.Single(rig.Doc.Annotations);
    }

    [Fact]
    public void A_crop_dragged_back_to_its_start_is_no_crop()
    {
        using var rig = new Rig();
        rig.Use("crop");
        rig.C.PointerDown(new ToolPointer(100, 100, ToolModifiers.None));
        rig.C.PointerMove(new ToolPointer(160, 150, ToolModifiers.None));
        Assert.Equal(new PxRect(100, 100, 60, 50), rig.C.Displayed.Crop);
        rig.C.PointerMove(new ToolPointer(103, 102, ToolModifiers.None)); // back to (almost) where it started
        Assert.Equal(new PxRect(0, 0, 400, 300), rig.C.Displayed.Crop);
        rig.C.PointerUp(new ToolPointer(102, 102, ToolModifiers.None));
        Assert.Equal(new PxRect(0, 0, 400, 300), rig.Doc.Crop);
        Assert.False(rig.Session.History.CanUndo);
        rig.Drag(100, 100, 110, 110);                      // 10 x 10: above the 8-DIP minimum, a real (small) crop
        Assert.Equal(new PxRect(100, 100, 10, 10), rig.Doc.Crop);
    }

    [Fact]
    public async Task Ten_copy_cycles_after_edits_release_every_retired_render_buffer()
    {
        using var rig = new Rig();
        long baseline = -1;
        for (int i = 0; i < 10; i++)
        {
            rig.Use("rectangle");
            rig.Drag(10 + i * 5, 10, 100 + i * 5, 90);
            var report = await rig.Session.DeliverAsync(OutputSelection.AllEnabled, TestContext.Current.CancellationToken);
            Assert.NotNull(report);
            if (baseline < 0) baseline = rig.Session.RetainedRenderBytes;
            Assert.Equal(baseline, rig.Session.RetainedRenderBytes);
        }
        Assert.Equal((long)400 * 300 * 4, baseline); // exactly one final image: the current version's
        Assert.Equal(0, rig.Session.RetiredRenderBuffers);
    }

    [Fact]
    public async Task A_buffer_still_borrowed_by_a_delivery_is_freed_when_that_delivery_ends()
    {
        var gate = new TaskCompletionSource();
        var slow = new GatedDestination(gate.Task);
        using var rig = new Rig(outputs: new OutputStage([slow]));
        rig.Use("rectangle");
        rig.Drag(10, 10, 100, 90);
        var first = rig.Session.DeliverAsync(OutputSelection.AllEnabled, TestContext.Current.CancellationToken);
        Assert.True(slow.Started.Wait(5000, TestContext.Current.CancellationToken));
        rig.Drag(150, 150, 250, 250);                      // a new version while the first one is being delivered
        var second = rig.Session.Render();
        Assert.Equal(1, rig.Session.RetiredRenderBuffers); // the first image is still borrowed
        Assert.False(slow.Pixels!.IsDisposed);
        gate.SetResult();
        await first;
        Assert.Equal(0, rig.Session.RetiredRenderBuffers);
        Assert.True(slow.Pixels!.IsDisposed);
        Assert.False(second.IsDisposed);
    }

    private sealed class GatedDestination(Task gate) : IOutputDestination
    {
        public ManualResetEventSlim Started { get; } = new();

        public PixelBuffer? Pixels { get; private set; }

        public string Id => "gated";

        public DeliveryStage Stage => DeliveryStage.Background;

        public bool IsEnabled => true;

        public async Task<OutputResult> DeliverAsync(EncodedImage image, CaptureContext context, CancellationToken cancellationToken)
        {
            Pixels = image.Pixels;
            Started.Set();
            await gate.ConfigureAwait(false);
            return OutputResult.Ok(Id);
        }
    }

    [Fact]
    public void Delete_removes_the_selection_and_steps_renumber()
    {
        using var rig = new Rig();
        rig.Use("step");
        rig.Click(50, 50);
        rig.Click(100, 50);
        rig.Click(150, 50);
        Assert.Equal(3, rig.Doc.Annotations.Count);
        Assert.Null(rig.C.Selection); // placing steps does not select them
        rig.Use("select");
        rig.Click(50, 50);
        Assert.True(rig.C.KeyDown(EditorKey.Delete, ToolModifiers.None));
        var numbers = StepNumbering.Compute(rig.Doc.Annotations);
        Assert.Equal([1, 2], numbers.Values.Order());
        Assert.Equal(1, numbers[rig.Doc.Annotations[0].Id]);
        rig.AssertCanvasIsExact();
        rig.C.Undo();
        Assert.Equal(3, rig.Doc.Annotations.Count);
        rig.AssertCanvasIsExact();
    }

    [Fact]
    public void Arrow_keys_nudge_the_selection()
    {
        using var rig = new Rig();
        rig.Use("rectangle");
        rig.Drag(10, 10, 60, 60);
        rig.C.KeyDown(EditorKey.Right, ToolModifiers.None);
        rig.C.KeyDown(EditorKey.Down, ToolModifiers.Shift);
        Assert.Equal(new RectD(11, 20, 50, 50), ((RectangleAnnotation)rig.Doc.Annotations[0]).Rect);
    }

    [Fact]
    public void Text_tool_types_with_newlines_commits_on_enter_and_edits_on_double_click()
    {
        using var rig = new Rig();
        rig.Use("text");
        rig.Click(60, 100);
        Assert.NotNull(rig.C.TextEdit);
        Assert.True(rig.C.TextInput("Hello"));
        rig.C.KeyDown(EditorKey.Enter, ToolModifiers.Shift);
        rig.C.TextInput("W\u00F6rld \u6F22\u5B57");
        rig.AssertCanvasIsExact();                        // the text being typed is rendered by the renderer
        Assert.Empty(rig.Doc.Annotations);                // ... but not committed yet
        Assert.True(rig.C.KeyDown(EditorKey.Enter, ToolModifiers.None));
        Assert.Null(rig.C.TextEdit);
        var t = Assert.IsType<TextAnnotation>(Assert.Single(rig.Doc.Annotations));
        Assert.Equal("Hello\nW\u00F6rld \u6F22\u5B57", t.Text);
        Assert.Equal("Text", rig.Session.History.UndoLabel);

        rig.Use("select");
        rig.Click(t.Origin.X + 5, t.Origin.Y + 5, clicks: 1);
        rig.Click(t.Origin.X + 5, t.Origin.Y + 5, clicks: 2);
        Assert.NotNull(rig.C.TextEdit);
        rig.C.KeyDown(EditorKey.End, ToolModifiers.None);
        rig.C.TextInput("!");
        rig.C.KeyDown(EditorKey.Escape, ToolModifiers.None); // Esc also commits
        Assert.StartsWith("Hello!", ((TextAnnotation)rig.Doc.Annotations[0]).Text, StringComparison.Ordinal);
        Assert.Equal("Edit text", rig.Session.History.UndoLabel);
        rig.AssertCanvasIsExact();
    }

    [Fact]
    public void Empty_text_is_discarded_and_clearing_existing_text_deletes_it()
    {
        using var rig = new Rig();
        rig.Use("text");
        rig.Click(60, 100);
        rig.C.TextInput("   ");
        rig.Click(200, 200); // click elsewhere commits (nothing) and starts a new edit there
        Assert.Empty(rig.Doc.Annotations);
        rig.C.TextInput("x");
        rig.C.KeyDown(EditorKey.Enter, ToolModifiers.None);
        Assert.Single(rig.Doc.Annotations);
        rig.Click(201, 201);                               // edit it again
        Assert.NotNull(rig.C.TextEdit);
        rig.C.KeyDown(EditorKey.End, ToolModifiers.None);
        rig.C.KeyDown(EditorKey.Backspace, ToolModifiers.None);
        rig.C.KeyDown(EditorKey.Enter, ToolModifiers.None);
        Assert.Empty(rig.Doc.Annotations);
        Assert.Equal("Delete text", rig.Session.History.UndoLabel);
    }

    [Fact]
    public void Ime_composition_previews_through_the_renderer_and_commits_as_text()
    {
        using var rig = new Rig();
        rig.Use("text");
        rig.Click(50, 60);
        rig.C.SetPreedit("\u306B\u307B\u3093", 3);
        Assert.Equal("\u306B\u307B\u3093", ((TextAnnotation)rig.C.Displayed.Annotations[0]).Text);
        rig.AssertCanvasIsExact();
        rig.C.SetPreedit(null, null);
        rig.C.TextInput("\u65E5\u672C");
        rig.C.KeyDown(EditorKey.Enter, ToolModifiers.None);
        Assert.Equal("\u65E5\u672C", ((TextAnnotation)rig.Doc.Annotations[0]).Text);
    }

    [Fact]
    public void Undo_while_typing_discards_the_typing()
    {
        using var rig = new Rig();
        rig.Use("text");
        rig.Click(50, 60);
        rig.C.TextInput("abc");
        Assert.True(rig.C.Undo());
        Assert.Null(rig.C.TextEdit);
        Assert.Empty(rig.C.Displayed.Annotations);
        rig.AssertCanvasIsExact();
    }

    [Fact]
    public void Picking_a_colour_or_size_restyles_the_selection_as_one_undo_step_and_is_reported_for_persistence()
    {
        using var rig = new Rig();
        var reported = new List<(string, StrokeSize)>();
        rig.C.StyleChanged += (c, s) => reported.Add((c, s));
        rig.Use("arrow");
        rig.Drag(20, 20, 200, 120);
        var id = rig.C.Selection!.Value;
        rig.C.SetColor("#E81123");
        Assert.Equal(new Argb(0xFFE81123), rig.Doc.Find(id)!.Style.Color);
        Assert.Equal("Colour", rig.Session.History.UndoLabel);
        rig.C.SetStroke(StrokeSize.Large);
        Assert.Equal(StrokeSize.Large, rig.Doc.Find(id)!.Style.Size);
        rig.AssertCanvasIsExact();
        rig.C.Undo();
        Assert.Equal(StrokeSize.Medium, rig.Doc.Find(id)!.Style.Size);
        Assert.Equal(new Argb(0xFFE81123), rig.Doc.Find(id)!.Style.Color);
        Assert.Equal([("#E81123", StrokeSize.Medium), ("#E81123", StrokeSize.Large)], reported);
        // New annotations use the picked style.
        rig.C.ClearSelection();
        rig.Use("rectangle");
        rig.Drag(250, 150, 350, 250);
        Assert.Equal(new AnnotationStyle(new Argb(0xFFE81123), StrokeSize.Large), rig.Doc.Annotations[^1].Style);
    }

    [Fact]
    public void Crop_drags_moves_resets_and_is_what_the_export_contains()
    {
        using var rig = new Rig(400, 300);
        rig.Use("pen");
        rig.Drag(10, 10, 390, 290);
        rig.Use("crop");
        Assert.Null(rig.C.Selection);
        rig.Drag(50.4, 40.4, 250.6, 200.6);
        Assert.Equal(new PxRect(50, 40, 201, 161), rig.Doc.Crop);
        rig.Drag(100, 100, 400, 100); // move right: clamped to the image
        Assert.Equal(new PxRect(199, 40, 201, 161), rig.Doc.Crop);
        var final = rig.Session.Render();
        Assert.Equal(rig.Doc.Crop.Size, final.Size);
        using (var expected = rig.Session.Canvas.Copy(rig.Doc.Crop)) Assert.True(final.ContentEquals(expected)); // export == what is shown
        rig.Click(300, 100, clicks: 2);                   // double-click inside: reset
        Assert.Equal(new PxRect(0, 0, 400, 300), rig.Doc.Crop);
        rig.C.Undo();
        Assert.Equal(new PxRect(199, 40, 201, 161), rig.Doc.Crop);
        rig.C.Undo();
        rig.C.Undo();
        Assert.Equal(new PxRect(0, 0, 400, 300), rig.Doc.Crop);
        Assert.Single(rig.Doc.Annotations);
    }

    [Fact]
    public void Committing_a_gesture_changes_no_pixel_on_screen()
    {
        using var rig = new Rig();
        foreach (var tool in new[] { "rectangle", "ellipse", "line", "arrow", "pen", "highlighter", "pixelate", "step" })
        {
            rig.Use(tool);
            rig.C.PointerDown(new ToolPointer(30, 30, ToolModifiers.None));
            rig.C.PointerMove(new ToolPointer(120, 60, ToolModifiers.None));
            rig.C.PointerMove(new ToolPointer(220, 140, ToolModifiers.None));
            using var preview = rig.Session.Canvas.Copy(new PxRect(PxPoint.Origin, rig.Session.ImageSize));
            int changes = 0;
            rig.C.CanvasChanged += Count;
            rig.C.PointerUp(new ToolPointer(220, 140, ToolModifiers.None));
            rig.C.CanvasChanged -= Count;
            Assert.True(preview.ContentEquals(rig.Session.Canvas), $"{tool}: the canvas changed on commit");
            Assert.True(changes == 0, $"{tool}: {changes} canvas updates on commit");
            void Count(IReadOnlyList<PxRect> r) => changes++;
        }
    }

    [Fact]
    public void Random_editing_keeps_the_canvas_exact_and_undo_redo_walks_every_state()
    {
        using var rig = new Rig(360, 240, 1.5);
        var rng = new Random(42);
        var states = new List<DocumentState> { rig.Doc };
        string[] tools = ["rectangle", "ellipse", "line", "arrow", "pen", "highlighter", "step", "pixelate"];
        for (int i = 0; i < 60; i++)
        {
            int op = rng.Next(10);
            if (op < 6)
            {
                rig.Use(tools[rng.Next(tools.Length)]);
                rig.Drag(rng.Next(360), rng.Next(240), rng.Next(360), rng.Next(240), rng.Next(4) == 0 ? ToolModifiers.Shift : ToolModifiers.None);
            }
            else if (op < 8 && !rig.Doc.Annotations.IsEmpty)
            {
                rig.Use("select");
                var a = rig.Doc.Annotations[rng.Next(rig.Doc.Annotations.Count)];
                rig.C.Selection = a.Id;
                if (rng.Next(2) == 0) rig.C.DeleteSelection();
                else rig.C.SetColor(EditorPalette.Keys[rng.Next(8)]);
            }
            else
            {
                rig.Use("text");
                rig.Click(rng.Next(300), rng.Next(200));
                rig.C.TextInput("t" + i);
                rig.C.KeyDown(EditorKey.Enter, ToolModifiers.None);
            }
            if (!ReferenceEquals(states[^1], rig.Doc)) states.Add(rig.Doc);
            rig.AssertCanvasIsExact();
        }
        Assert.True(states.Count > 30);
        for (int i = states.Count - 2; i >= 0; i--)
        {
            Assert.True(rig.C.Undo());
            Assert.Same(states[i], rig.Doc);
        }
        rig.AssertCanvasIsExact();
        for (int i = 1; i < states.Count; i++)
        {
            Assert.True(rig.C.Redo());
            Assert.Same(states[i], rig.Doc);
        }
        rig.AssertCanvasIsExact();
    }

    [Fact]
    public void Pen_smoothing_thins_input_and_ends_at_the_pointer()
    {
        var s = new PenTool.Smoother(new PointD(0, 0));
        Assert.False(s.Add(new PointD(0.3, 0.2)));        // jitter below 0.75 px is ignored
        for (int i = 1; i <= 20; i++) s.Add(new PointD(i * 5, (i % 2) * 6));  // zig-zag
        var pts = s.Stroke();
        Assert.Equal(new PointD(100, 0), pts[^1]);          // ends exactly where the pointer is
        // The smoothed interior wiggles less than the raw +-6 zig-zag.
        Assert.True(pts.Skip(3).SkipLast(1).All(p => p.Y > 0.5 && p.Y < 5.5));
        Assert.Single(new PenTool.Smoother(new PointD(3, 4)).Stroke());
    }

    [Fact]
    public void Tools_have_unique_single_letter_shortcuts_matching_the_spec()
    {
        using var rig = new Rig();
        var map = rig.Tools.Tools.ToDictionary(t => t.Id, t => t.Shortcut);
        Assert.Equal(new Dictionary<string, char>
        {
            ["select"] = 'V', ["rectangle"] = 'R', ["ellipse"] = 'E', ["line"] = 'L', ["arrow"] = 'A', ["pen"] = 'P',
            ["highlighter"] = 'H', ["text"] = 'T', ["step"] = 'N', ["pixelate"] = 'X', ["crop"] = 'C',
        }, map);
        Assert.All(rig.Tools.Tools, t => Assert.True(t.Glyph.Length > 0 || t.Badge != null));
    }
}
