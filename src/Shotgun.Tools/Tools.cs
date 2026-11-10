using System.Collections.Immutable;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;

namespace Shotgun.Tools;

/// <summary>Segoe Fluent Icons code points (the system icon font, no icon package).</summary>
internal static class Glyphs
{
    public static readonly string Select = char.ConvertFromUtf32(0xE8B0);
    public static readonly string Rectangle = char.ConvertFromUtf32(0xE739);
    public static readonly string Ellipse = char.ConvertFromUtf32(0xEA3A);
    public static readonly string Line = char.ConvertFromUtf32(0xE738);
    public static readonly string Arrow = char.ConvertFromUtf32(0xE72A);
    public static readonly string Pen = char.ConvertFromUtf32(0xEE56);
    public static readonly string Highlighter = char.ConvertFromUtf32(0xE7E6);
    public static readonly string Text = char.ConvertFromUtf32(0xE8D2);
    public static readonly string Pixelate = char.ConvertFromUtf32(0xE80A);
    public static readonly string Crop = char.ConvertFromUtf32(0xE7A8);
}

/// <summary>
/// V (Select): click selects the topmost annotation (outline shapes are picked on their outline, and anywhere inside
/// once selected), drag moves it, handles resize it, double-click edits the text under the pointer even if something
/// lies above it.
/// </summary>
public sealed class SelectTool : IEditorTool
{
    public string Id => "select";
    public string DisplayName => "Select";
    public char Shortcut => 'V';
    public string Glyph => Glyphs.Select;
    public string Hint => "Drag to move, handles to resize, Delete to remove. Double-click text to edit it.";
    public ToolStyleUse StyleUse => ToolStyleUse.None;

    public ToolCursor CursorAt(IToolContext context, PointD p)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.HandleCursorAt(p) is { } h) return h;
        return Hit(context, p) != null ? ToolCursor.Move : ToolCursor.Arrow;
    }

    public IToolGesture? BeginGesture(IToolContext context, ToolPointer sample)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TryBeginHandleGesture(sample) is { } resize) return resize;
        if (sample.ClickCount >= 2 && AnnotationGeometry.HitTopText(context.Document.Annotations, sample.Point, context.HitContext) is { } text)
        {
            context.BeginTextEdit(text, text.Origin, sample.Point);
            return null;
        }
        var hit = Hit(context, sample.Point);
        if (hit != null) return context.BeginMoveGesture(hit, sample);
        context.Selection = null;
        return null;
    }

    private static Annotation? Hit(IToolContext c, PointD p) => AnnotationGeometry.HitTop(c.Document.Annotations, p, c.HitContext);
}

/// <summary>Tools that drag out a rectangle (Rectangle, Ellipse, Highlighter, Pixelate). Shift keeps it square.</summary>
public abstract class DragRectTool : IEditorTool
{
    public abstract string Id { get; }
    public abstract string DisplayName { get; }
    public abstract char Shortcut { get; }
    public abstract string Glyph { get; }
    public abstract string Hint { get; }
    public abstract ToolStyleUse StyleUse { get; }

    /// <summary>Smallest width and height that creates an annotation (a click alone creates nothing).</summary>
    protected virtual int MinSize => 2;

    protected abstract Annotation Create(long id, AnnotationStyle style, RectD rect);

    public ToolCursor CursorAt(IToolContext context, PointD p)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.HandleCursorAt(p, drawing: true) ?? ToolCursor.Crosshair;
    }

    public IToolGesture? BeginGesture(IToolContext context, ToolPointer sample)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TryBeginHandleGesture(sample, drawing: true) is { } resize) return resize;
        context.Selection = null;
        return new Gesture(this, context, sample.Point.Round());
    }

    private sealed class Gesture(DragRectTool tool, IToolContext c, PointD start) : IToolGesture
    {
        private readonly long _id = c.NewId();
        private Annotation? _shape;

        public void Update(ToolPointer sample)
        {
            var end = sample.Shift ? Constrain.Square(start, sample.Point) : sample.Point;
            var rect = RectD.FromPoints(start, end.Round());
            if (rect.Width < tool.MinSize || rect.Height < tool.MinSize)
            {
                if (_shape != null) c.Preview(null);
                _shape = null;
                return;
            }
            _shape = tool.Create(_id, c.Style, rect);
            c.Preview(c.Document.Put(_shape));
        }

        public void Complete(ToolPointer sample)
        {
            Update(sample);
            if (_shape == null)
            {
                c.Preview(null);
                return;
            }
            c.Commit(c.Document.Put(_shape), tool.DisplayName);
            c.Selection = _id;
        }

        public void Cancel() => c.Preview(null);

        public void Restyle(Func<Annotation, Annotation> restyle)
        {
            if (_shape == null) return;
            _shape = restyle(_shape);
            c.Preview(c.Document.Put(_shape));
        }
    }
}

public sealed class RectangleTool : DragRectTool
{
    public override string Id => "rectangle";
    public override string DisplayName => "Rectangle";
    public override char Shortcut => 'R';
    public override string Glyph => Glyphs.Rectangle;
    public override string Hint => "Shift: square";
    public override ToolStyleUse StyleUse => ToolStyleUse.Both;

    protected override Annotation Create(long id, AnnotationStyle style, RectD rect) => new RectangleAnnotation(id, style, rect);
}

public sealed class EllipseTool : DragRectTool
{
    public override string Id => "ellipse";
    public override string DisplayName => "Ellipse";
    public override char Shortcut => 'E';
    public override string Glyph => Glyphs.Ellipse;
    public override string Hint => "Shift: circle";
    public override ToolStyleUse StyleUse => ToolStyleUse.Both;

    protected override Annotation Create(long id, AnnotationStyle style, RectD rect) => new EllipseAnnotation(id, style, rect);
}

public sealed class HighlighterTool : DragRectTool
{
    public override string Id => "highlighter";
    public override string DisplayName => "Highlighter";
    public override char Shortcut => 'H';
    public override string Glyph => Glyphs.Highlighter;
    public override string Hint => "Marks an area; text under it stays readable";
    public override ToolStyleUse StyleUse => ToolStyleUse.Color;

    protected override Annotation Create(long id, AnnotationStyle style, RectD rect) => new HighlighterAnnotation(id, style, rect);
}

public sealed class PixelateTool : DragRectTool
{
    public override string Id => "pixelate";
    public override string DisplayName => "Pixelate";
    public override char Shortcut => 'X';
    public override string Glyph => Glyphs.Pixelate;
    public override string Hint => "Redacts for good in the saved image. Stroke size sets the block size";
    public override ToolStyleUse StyleUse => ToolStyleUse.Stroke;

    protected override int MinSize => 4;

    protected override Annotation Create(long id, AnnotationStyle style, RectD rect) => new PixelateAnnotation(id, style, rect);
}

/// <summary>Tools that drag out a segment (Line, Arrow). Shift snaps to 45 degrees.</summary>
public abstract class DragSegmentTool : IEditorTool
{
    public abstract string Id { get; }
    public abstract string DisplayName { get; }
    public abstract char Shortcut { get; }
    public abstract string Glyph { get; }
    public string Hint => "Shift: 45° steps";
    public double GlyphRotation => -45;
    public ToolStyleUse StyleUse => ToolStyleUse.Both;

    protected abstract Annotation Create(long id, AnnotationStyle style, PointD tail, PointD tip);

    public ToolCursor CursorAt(IToolContext context, PointD p)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.HandleCursorAt(p, drawing: true) ?? ToolCursor.Crosshair;
    }

    public IToolGesture? BeginGesture(IToolContext context, ToolPointer sample)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TryBeginHandleGesture(sample, drawing: true) is { } resize) return resize;
        context.Selection = null;
        return new Gesture(this, context, sample.Point);
    }

    private sealed class Gesture(DragSegmentTool tool, IToolContext c, PointD tail) : IToolGesture
    {
        private readonly long _id = c.NewId();
        private Annotation? _shape;

        public void Update(ToolPointer sample)
        {
            var tip = sample.Shift ? Constrain.Angle45(tail, sample.Point) : sample.Point;
            if (PointD.Distance(tail, tip) < 3)
            {
                if (_shape != null) c.Preview(null);
                _shape = null;
                return;
            }
            _shape = tool.Create(_id, c.Style, tail, tip);
            c.Preview(c.Document.Put(_shape));
        }

        public void Complete(ToolPointer sample)
        {
            Update(sample);
            if (_shape == null)
            {
                c.Preview(null);
                return;
            }
            c.Commit(c.Document.Put(_shape), tool.DisplayName);
            c.Selection = _id;
        }

        public void Cancel() => c.Preview(null);

        public void Restyle(Func<Annotation, Annotation> restyle)
        {
            if (_shape == null) return;
            _shape = restyle(_shape);
            c.Preview(c.Document.Put(_shape));
        }
    }
}

public sealed class LineTool : DragSegmentTool
{
    public override string Id => "line";
    public override string DisplayName => "Line";
    public override char Shortcut => 'L';
    public override string Glyph => Glyphs.Line;

    protected override Annotation Create(long id, AnnotationStyle style, PointD tail, PointD tip) => new LineAnnotation(id, style, tail, tip);
}

public sealed class ArrowTool : DragSegmentTool
{
    public override string Id => "arrow";
    public override string DisplayName => "Arrow";
    public override char Shortcut => 'A';
    public override string Glyph => Glyphs.Arrow;

    protected override Annotation Create(long id, AnnotationStyle style, PointD tail, PointD tip) => new ArrowAnnotation(id, style, tail, tip);
}

/// <summary>
/// P (Pen): freehand. Input is smoothed with an exponential moving average and thinned; the stroke is drawn as
/// quadratic curves through the midpoints. The raw pointer position is always the last point, so the stroke ends
/// exactly under the cursor and the committed stroke is the last preview (no jump on release).
/// </summary>
public sealed class PenTool : IEditorTool
{
    /// <summary>Weight of the new sample in the moving average (lower = smoother, laggier).</summary>
    public const double Smoothing = 0.42;

    public string Id => "pen";
    public string DisplayName => "Pen";
    public char Shortcut => 'P';
    public string Glyph => Glyphs.Pen;
    public string Hint => "Freehand, smoothed";
    public ToolStyleUse StyleUse => ToolStyleUse.Both;

    public ToolCursor CursorAt(IToolContext context, PointD p)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.HandleCursorAt(p, drawing: true) ?? ToolCursor.Crosshair;
    }

    public IToolGesture? BeginGesture(IToolContext context, ToolPointer sample)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TryBeginHandleGesture(sample, drawing: true) is { } resize) return resize;
        context.Selection = null;
        return new Gesture(context, sample.Point);
    }

    /// <summary>The smoothing filter on its own (unit-tested): feed raw samples, read the stroke points.</summary>
    public sealed class Smoother
    {
        private readonly ImmutableArray<PointD>.Builder _points = ImmutableArray.CreateBuilder<PointD>();
        private PointD _avg;
        private PointD _lastRaw;

        public Smoother(PointD start)
        {
            _points.Add(start);
            _avg = start;
            _lastRaw = start;
        }

        /// <summary>Adds a raw sample; returns false if it was too close to the previous one to matter.</summary>
        public bool Add(PointD raw)
        {
            if (PointD.Distance(raw, _lastRaw) < 0.75) return false;
            _lastRaw = raw;
            _avg += (raw - _avg) * Smoothing;
            if (PointD.Distance(_avg, _points[^1]) >= 0.5) _points.Add(_avg);
            return true;
        }

        /// <summary>The smoothed points plus the latest raw position as the end.</summary>
        public ImmutableArray<PointD> Stroke()
        {
            if (_points.Count == 1 && _lastRaw == _points[0]) return [_points[0]];
            var b = ImmutableArray.CreateBuilder<PointD>(_points.Count + 1);
            b.AddRange(_points);
            if (_lastRaw != _points[^1]) b.Add(_lastRaw);
            return b.MoveToImmutable();
        }
    }

    private sealed class Gesture(IToolContext c, PointD start) : IToolGesture
    {
        private readonly long _id = c.NewId();
        private readonly Smoother _smoother = new(start);
        private PenAnnotation? _shape;

        public void Update(ToolPointer sample)
        {
            if (!_smoother.Add(sample.Point) && _shape != null) return;
            _shape = new PenAnnotation(_id, c.Style, _smoother.Stroke());
            c.Preview(c.Document.Put(_shape));
        }

        public void Complete(ToolPointer sample)
        {
            Update(sample);
            c.Commit(c.Document.Put(_shape ?? new PenAnnotation(_id, c.Style, _smoother.Stroke())), "Pen");
            c.Selection = _id;
        }

        public void Cancel() => c.Preview(null);

        public void Restyle(Func<Annotation, Annotation> restyle)
        {
            if (_shape == null) return;
            _shape = (PenAnnotation)restyle(_shape);
            c.Preview(c.Document.Put(_shape));
        }
    }
}

/// <summary>T (Text): click to place a caret and type; click existing text to edit it.</summary>
public sealed class TextTool : IEditorTool
{
    public string Id => "text";
    public string DisplayName => "Text";
    public char Shortcut => 'T';
    public string Glyph => Glyphs.Text;
    public string Hint => "Enter: done. Shift+Enter: new line";
    public ToolStyleUse StyleUse => ToolStyleUse.Both;

    public ToolCursor CursorAt(IToolContext context, PointD p)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.HandleCursorAt(p, drawing: true) ?? ToolCursor.IBeam;
    }

    public IToolGesture? BeginGesture(IToolContext context, ToolPointer sample)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TryBeginHandleGesture(sample, drawing: true) is { } resize) return resize;
        // Text under the pointer is edited even when a box, a highlighter or an arrow lies above it.
        if (AnnotationGeometry.HitTopText(context.Document.Annotations, sample.Point, context.HitContext) is { } existing)
        {
            context.BeginTextEdit(existing, existing.Origin, sample.Point);
            return null;
        }
        // The click is the vertical centre of the first line.
        double lineHeight = context.Text.Measure("", context.Style.Size, context.UnitScale).Height;
        context.BeginTextEdit(null, new PointD(Math.Round(sample.X), Math.Round(sample.Y - lineHeight / 2)));
        return null;
    }
}

/// <summary>N (Step counter): click places the next number; deleting one renumbers the rest.</summary>
public sealed class StepTool : IEditorTool
{
    public string Id => "step";
    public string DisplayName => "Step counter";
    public char Shortcut => 'N';
    public string Glyph => "";
    public string? Badge => "1";
    public string Hint => "Click to place 1, 2, 3...";
    public ToolStyleUse StyleUse => ToolStyleUse.Both;

    public ToolCursor CursorAt(IToolContext context, PointD p)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.HandleCursorAt(p, drawing: true) ?? ToolCursor.Crosshair;
    }

    public IToolGesture? BeginGesture(IToolContext context, ToolPointer sample)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TryBeginHandleGesture(sample, drawing: true) is { } resize) return resize;
        context.Selection = null;
        var g = new Gesture(context);
        g.Update(sample);
        return g;
    }

    private sealed class Gesture(IToolContext c) : IToolGesture
    {
        private readonly long _id = c.NewId();
        private StepAnnotation? _shape;

        public void Update(ToolPointer sample)
        {
            _shape = new StepAnnotation(_id, c.Style, sample.Point);
            c.Preview(c.Document.Put(_shape));
        }

        public void Complete(ToolPointer sample)
        {
            Update(sample);
            c.Commit(c.Document.Put(_shape!), "Step");
        }

        public void Cancel() => c.Preview(null);

        public void Restyle(Func<Annotation, Annotation> restyle)
        {
            if (_shape == null) return;
            _shape = (StepAnnotation)restyle(_shape);
            c.Preview(c.Document.Put(_shape));
        }
    }
}

/// <summary>
/// C (Crop): drag to set the final image bounds (from anywhere while nothing is cropped yet), drag inside a crop to
/// move it, handles to resize, double-click inside to reset. Applied on export; whole pixels, clamped to the capture.
/// </summary>
public sealed class CropTool : IEditorTool
{
    public string Id => "crop";
    public string DisplayName => "Crop";
    public char Shortcut => 'C';
    public string Glyph => Glyphs.Crop;
    public string Hint => "Drag to crop. Double-click inside to reset";
    public ToolStyleUse StyleUse => ToolStyleUse.None;
    public bool ShowsCropFrame => true;

    public ToolCursor CursorAt(IToolContext context, PointD p)
    {
        ArgumentNullException.ThrowIfNull(context);
        var crop = RectD.FromPx(context.Document.Crop);
        return AnnotationGeometry.HandleAt(AnnotationGeometry.RectHandles(crop), p, context.HandleRadius) switch
        {
            HandleKind.North or HandleKind.South => ToolCursor.SizeNorthSouth,
            HandleKind.East or HandleKind.West => ToolCursor.SizeWestEast,
            HandleKind.NorthWest or HandleKind.SouthEast => ToolCursor.SizeNorthWestSouthEast,
            HandleKind.NorthEast or HandleKind.SouthWest => ToolCursor.SizeNorthEastSouthWest,
            _ => crop.Contains(p) && context.Document.Crop != new PxRect(PxPoint.Origin, context.ImageSize) ? ToolCursor.Move : ToolCursor.Crosshair,
        };
    }

    public IToolGesture? BeginGesture(IToolContext context, ToolPointer sample)
    {
        ArgumentNullException.ThrowIfNull(context);
        var crop = RectD.FromPx(context.Document.Crop);
        var handle = AnnotationGeometry.HandleAt(AnnotationGeometry.RectHandles(crop), sample.Point, context.HandleRadius);
        if (handle != HandleKind.None) return new Gesture(context, sample.Point, (r, p, shift) => AnnotationGeometry.ResizeRect(r, handle, p, shift), MinResizedPx);
        bool full = context.Document.Crop == new PxRect(PxPoint.Origin, context.ImageSize);
        if (!full && crop.Contains(sample.Point))
        {
            if (sample.ClickCount >= 2)
            {
                context.Commit(context.Document.WithCrop(new PxRect(PxPoint.Origin, context.ImageSize)), "Reset crop");
                return null;
            }
            return new Gesture(context, sample.Point, (r, p, _) => r, MinResizedPx, move: true);
        }
        var start = sample.Point.Round();
        int min = Math.Max(MinResizedPx, (int)Math.Ceiling(MinNewCropDips * context.ImagePxPerDip));
        return new Gesture(context, sample.Point, (_, p, shift) => RectD.FromPoints(start, shift ? Constrain.Square(start, p) : p), min, clearBelowMin: true);
    }

    /// <summary>
    /// Smallest crop a new drag makes, in DIPs: a drag that ends (or comes back) below it is a click, not a crop of a
    /// few pixels. Moving and resizing an existing crop keep at least <see cref="MinResizedPx"/>.
    /// </summary>
    public const double MinNewCropDips = 8;

    /// <summary>Smallest width and height a handle resize leaves.</summary>
    public const int MinResizedPx = 2;

    /// <summary>Clamps a crop to the image, on whole pixels, at least 1 x 1.</summary>
    public static PxRect Clamp(RectD r, PxSize image)
    {
        var px = PxRect.FromEdges((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Right), (int)Math.Round(r.Bottom));
        return px.Intersect(new PxRect(PxPoint.Origin, image));
    }

    /// <param name="min">Smallest width and height accepted.</param>
    /// <param name="clearBelowMin">A new crop: below <paramref name="min"/> there is no crop at all (back to the
    /// document's), so dragging back to the start does not leave a crop of a few pixels. Otherwise the last accepted
    /// size stays.</param>
    private sealed class Gesture(IToolContext c, PointD start, Func<RectD, PointD, bool, RectD> shape, int min, bool move = false, bool clearBelowMin = false) : IToolGesture
    {
        private readonly RectD _original = RectD.FromPx(c.Document.Crop);
        private PxRect? _crop;

        public void Update(ToolPointer sample)
        {
            PxRect next;
            if (move)
            {
                var d = sample.Point - start;
                var size = c.Document.Crop.Size;
                int x = Math.Clamp((int)Math.Round(_original.X + d.X), 0, c.ImageSize.Width - size.Width);
                int y = Math.Clamp((int)Math.Round(_original.Y + d.Y), 0, c.ImageSize.Height - size.Height);
                next = new PxRect(new PxPoint(x, y), size);
            }
            else
            {
                next = Clamp(shape(_original, sample.Point, sample.Shift), c.ImageSize);
            }
            if (next.IsEmpty || next.Width < min || next.Height < min)
            {
                if (clearBelowMin && _crop != null)
                {
                    _crop = null;
                    c.Preview(null);
                }
                return;
            }
            if (next == _crop) return;
            _crop = next;
            c.Preview(c.Document.WithCrop(next));
        }

        public void Complete(ToolPointer sample)
        {
            Update(sample);
            if (_crop is { } crop && crop != c.Document.Crop) c.Commit(c.Document.WithCrop(crop), "Crop");
            else c.Preview(null);
        }

        public void Cancel() => c.Preview(null);
    }
}
