using System.Collections.Immutable;
using System.Globalization;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Settings;

namespace Shotgun.Core.Editor;

/// <summary>An opaque or translucent colour as 0xAARRGGBB.</summary>
public readonly record struct Argb(uint Value)
{
    public byte A => (byte)(Value >> 24);
    public byte R => (byte)(Value >> 16);
    public byte G => (byte)(Value >> 8);
    public byte B => (byte)Value;

    public static Argb FromRgb(byte r, byte g, byte b) => new(0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b);

    /// <summary>Relative luminance 0..1 (sRGB coefficients on gamma-encoded values; good enough to pick a text colour).</summary>
    public double Luminance => (0.2126 * R + 0.7152 * G + 0.0722 * B) / 255.0;

    /// <summary>"#RRGGBB" (opaque) or "#AARRGGBB".</summary>
    public override string ToString() => A == 0xFF
        ? string.Create(CultureInfo.InvariantCulture, $"#{Value & 0xFFFFFF:X6}")
        : string.Create(CultureInfo.InvariantCulture, $"#{Value:X8}");

    /// <summary>Parses "#RRGGBB" or "#AARRGGBB".</summary>
    public static bool TryParse(string? s, out Argb color)
    {
        color = default;
        if (s is null || s.Length is not (7 or 9) || s[0] != '#') return false;
        if (!uint.TryParse(s.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint v)) return false;
        color = new Argb(s.Length == 7 ? 0xFF000000u | v : v);
        return true;
    }
}

/// <summary>Colour and stroke size of one annotation. Sizes are resolved to pixels by <see cref="StyleMetrics"/>.</summary>
public sealed record AnnotationStyle(Argb Color, StrokeSize Size);

/// <summary>
/// One method per annotation kind: the renderer paints through it (Shotgun.Rendering's <c>AnnotationPainter</c>).
/// Every kind's <see cref="Annotation.Accept{T}"/> calls its own overload, so adding a kind means adding an overload
/// here, and every implementation then fails to compile until it handles the new kind: a missing painter is a build
/// error, never an exception in the middle of a draw.
/// </summary>
public interface IAnnotationVisitor<out T>
{
    T Visit(RectangleAnnotation a);
    T Visit(EllipseAnnotation a);
    T Visit(LineAnnotation a);
    T Visit(ArrowAnnotation a);
    T Visit(PenAnnotation a);
    T Visit(HighlighterAnnotation a);
    T Visit(TextAnnotation a);
    T Visit(StepAnnotation a);
    T Visit(PixelateAnnotation a);
}

/// <summary>What a hit test needs besides the point.</summary>
/// <param name="Tolerance">Click tolerance in image pixels (a fixed number of DIPs at the current zoom).</param>
/// <param name="UnitScale">DPI scale of the capture's monitor (stroke widths and sizes depend on it).</param>
/// <param name="Text">Text layout, as the renderer lays it out.</param>
/// <param name="Selection">The selected annotation: an outline shape is also hit inside when it is selected, so it can be dragged.</param>
public readonly record struct HitContext(double Tolerance, double UnitScale, ITextMeasurer Text, long? Selection = null);

/// <summary>How the editor frames a selected annotation (chrome only; never part of the image).</summary>
public enum SelectionFrame
{
    /// <summary>A rectangle around <see cref="Annotation.Bounds"/>.</summary>
    Box,

    /// <summary>A rectangle a few DIPs outside the bounds (text, steps: the frame must not cover the ink).</summary>
    PaddedBox,

    /// <summary>No frame, only the handles (lines and arrows).</summary>
    HandlesOnly,
}

/// <summary>
/// One committed (or previewed) annotation, in image pixels of the capture (not of the crop). Immutable: every edit
/// produces a new instance with the same <see cref="Id"/>, so documents can be snapshotted for undo and diffed by
/// reference for incremental rendering.
///
/// <para>A kind carries its own editing geometry (bounds, hit test, handles, resize, move) and its footprint (the pixels
/// its drawing can touch), all abstract: a new kind does not compile until it has every one of them. Drawing lives in
/// Shotgun.Rendering (Core never references Skia) behind <see cref="IAnnotationVisitor{T}"/>.</para>
/// </summary>
public abstract record Annotation(long Id, AnnotationStyle Style)
{
    /// <summary>Stable kind name for logs and tests, e.g. "rectangle".</summary>
    public abstract string Kind { get; }

    /// <summary>
    /// The style fields that change how this kind looks. A palette or stroke pick restyles only these, so a pick that
    /// changes nothing visible (a stroke size for a highlighter) records no undo step.
    /// </summary>
    public abstract ToolStyleUse StyleUse { get; }

    public abstract T Accept<T>(IAnnotationVisitor<T> visitor);

    /// <summary>The annotation moved by (<paramref name="dx"/>, <paramref name="dy"/>) image pixels.</summary>
    public abstract Annotation Translate(double dx, double dy);

    /// <summary>The box the selection frame is drawn around (image px).</summary>
    public abstract RectD Bounds(double unitScale, ITextMeasurer text);

    /// <summary>Does a click at <paramref name="p"/> touch the annotation?</summary>
    public abstract bool HitTest(PointD p, HitContext context);

    /// <summary>Resize handles and where they are (image px); empty for kinds that only move.</summary>
    public abstract IReadOnlyList<(HandleKind Kind, PointD Position)> HandlePoints(double unitScale, ITextMeasurer text);

    /// <summary>
    /// The annotation with <paramref name="handle"/> dragged to <paramref name="p"/>; <paramref name="constrain"/>
    /// (Shift) keeps corner drags square and segment ends on 45 degrees. Kinds without handles return themselves.
    /// </summary>
    public abstract Annotation Resize(HandleKind handle, PointD p, bool constrain, double unitScale, ITextMeasurer text);

    /// <summary>
    /// Conservative pixel rectangles that drawing this annotation can touch (its bounding box, or a few tighter
    /// rectangles such as the four sides of an outline). The renderer draws an annotation into a tile only if a
    /// footprint rectangle touches it, so a footprint that is too small loses pixels: it must match the painter.
    /// </summary>
    public abstract IReadOnlyList<PxRect> Footprint(double unitScale, ITextMeasurer text);

    /// <summary>
    /// A finer region for an edit from <paramref name="before"/> to this (e.g. a pen stroke that only grew at its end),
    /// or null for "both footprints". Must cover every pixel whose value can differ between the two versions.
    /// </summary>
    public virtual IReadOnlyList<PxRect>? ChangeFootprint(Annotation before, double unitScale) => null;

    public virtual SelectionFrame Frame => SelectionFrame.Box;

    /// <summary>
    /// Too small to keep as the result of a resize: dragging a handle onto the opposite one would otherwise collapse the
    /// shape to nothing (or, for a pen stroke, flatten its points for good). The resize keeps the last good size.
    /// </summary>
    public virtual bool IsTooSmall => false;

    /// <summary>
    /// Whether drawing tools grab this kind's handles when it is selected. False for the pen: the next stroke often
    /// starts at a corner of the previous stroke's box.
    /// </summary>
    public virtual bool HandlesWhileDrawing => true;

    /// <summary>The stroke width in pixels for this annotation's size.</summary>
    protected int StrokeWidth(double unitScale) => StyleMetrics.StrokeWidth(Style.Size, unitScale);
}

/// <summary>Annotations defined by a rectangle (resizable with eight handles).</summary>
public interface IRectAnnotation
{
    RectD Rect { get; }

    Annotation WithRect(RectD rect);
}

/// <summary>Annotations defined by two end points (resizable with two handles).</summary>
public interface ISegmentAnnotation
{
    PointD Tail { get; }

    PointD Tip { get; }

    Annotation WithEnds(PointD tail, PointD tip);
}

/// <summary>
/// Shared geometry of the kinds defined by a rectangle on whole pixels: bounds, eight handles, resize (keeps the
/// opposite edge or corner, may flip, stays on whole pixels), move.
/// </summary>
public abstract record BoxAnnotation(long Id, AnnotationStyle Style, RectD Rect) : Annotation(Id, Style), IRectAnnotation
{
    public Annotation WithRect(RectD rect) => this with { Rect = rect };

    public override Annotation Translate(double dx, double dy) => this with { Rect = Rect.Offset(dx, dy) };

    /// <summary>Below the 2 x 2 px the drawing tools create.</summary>
    public override bool IsTooSmall => Rect.Width < 2 || Rect.Height < 2;

    public override RectD Bounds(double unitScale, ITextMeasurer text) => Rect;

    public override IReadOnlyList<(HandleKind Kind, PointD Position)> HandlePoints(double unitScale, ITextMeasurer text) => AnnotationGeometry.RectHandles(Rect);

    public override Annotation Resize(HandleKind handle, PointD p, bool constrain, double unitScale, ITextMeasurer text) =>
        WithRect(AnnotationGeometry.ResizeRect(Rect, handle, p, constrain).Round());

    /// <summary>A filled rectangle (highlighter, pixelate): hit anywhere inside, plus the tolerance.</summary>
    protected bool HitFilled(PointD p, HitContext context) => Rect.Inflate(context.Tolerance).Contains(p);
}

/// <summary>Shared geometry of the kinds defined by two end points: bounds, two handles, end-point resize, move.</summary>
public abstract record SegmentAnnotation(long Id, AnnotationStyle Style, PointD Tail, PointD Tip) : Annotation(Id, Style), ISegmentAnnotation
{
    public Annotation WithEnds(PointD tail, PointD tip) => this with { Tail = tail, Tip = tip };

    public override Annotation Translate(double dx, double dy) => this with { Tail = Tail + new PointD(dx, dy), Tip = Tip + new PointD(dx, dy) };

    public override RectD Bounds(double unitScale, ITextMeasurer text) => RectD.FromPoints(Tail, Tip);

    public override IReadOnlyList<(HandleKind Kind, PointD Position)> HandlePoints(double unitScale, ITextMeasurer text) => [(HandleKind.Tail, Tail), (HandleKind.Tip, Tip)];

    public override Annotation Resize(HandleKind handle, PointD p, bool constrain, double unitScale, ITextMeasurer text) => handle switch
    {
        HandleKind.Tail => WithEnds(constrain ? Constrain.Angle45(Tip, p) : p, Tip),
        HandleKind.Tip => WithEnds(Tail, constrain ? Constrain.Angle45(Tail, p) : p),
        _ => this,
    };

    public override SelectionFrame Frame => SelectionFrame.HandlesOnly;

    /// <summary>Shorter than the 3 px the drawing tools create.</summary>
    public override bool IsTooSmall => PointD.Distance(Tail, Tip) < 3;

    protected bool HitSegment(PointD p, HitContext context) =>
        Constrain.DistanceToSegment(p, Tail, Tip) <= StrokeWidth(context.UnitScale) / 2.0 + context.Tolerance;
}

/// <summary>Outline rectangle. <see cref="BoxAnnotation.Rect"/> is the outer edge of the stroke, on whole pixels (crisp).</summary>
public sealed record RectangleAnnotation(long Id, AnnotationStyle Style, RectD Rect) : BoxAnnotation(Id, Style, Rect)
{
    public override string Kind => "rectangle";

    public override ToolStyleUse StyleUse => ToolStyleUse.Both;

    public override T Accept<T>(IAnnotationVisitor<T> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    /// <summary>
    /// The stroke band (plus the tolerance on both sides), not the inside: text or a step inside a callout box stays
    /// clickable. When selected the inside counts too, so the box can be dragged from anywhere.
    /// </summary>
    public override bool HitTest(PointD p, HitContext context)
    {
        if (!Rect.Inflate(context.Tolerance).Contains(p)) return false;
        if (context.Selection == Id) return true;
        var inner = Rect.Inflate(-(StrokeWidth(context.UnitScale) + context.Tolerance));
        return inner.IsEmpty || !inner.Contains(p);
    }

    public override IReadOnlyList<PxRect> Footprint(double unitScale, ITextMeasurer text)
    {
        int w = StrokeWidth(unitScale);
        var o = AnnotationGeometry.RoundToPx(Rect).Inflate(1);
        if (o.Width <= 4 * (w + 2) || o.Height <= 4 * (w + 2)) return [o];
        int b = w + 2;
        return
        [
            new PxRect(o.X, o.Y, o.Width, b),
            new PxRect(o.X, o.Bottom - b, o.Width, b),
            new PxRect(o.X, o.Y + b, b, o.Height - 2 * b),
            new PxRect(o.Right - b, o.Y + b, b, o.Height - 2 * b),
        ];
    }
}

/// <summary>Outline ellipse inscribed in <see cref="BoxAnnotation.Rect"/> (outer edge of the stroke).</summary>
public sealed record EllipseAnnotation(long Id, AnnotationStyle Style, RectD Rect) : BoxAnnotation(Id, Style, Rect)
{
    public override string Kind => "ellipse";

    public override ToolStyleUse StyleUse => ToolStyleUse.Both;

    public override T Accept<T>(IAnnotationVisitor<T> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    /// <summary>The ring (plus the tolerance on both sides); the inside only when selected (see <see cref="RectangleAnnotation.HitTest"/>).</summary>
    public override bool HitTest(PointD p, HitContext context)
    {
        var c = Rect.Center;
        double rx = Rect.Width / 2 + context.Tolerance, ry = Rect.Height / 2 + context.Tolerance;
        if (rx <= 0 || ry <= 0 || !InEllipse(p, c, rx, ry)) return false;
        if (context.Selection == Id) return true;
        double inset = StrokeWidth(context.UnitScale) + context.Tolerance;
        double ix = Rect.Width / 2 - inset, iy = Rect.Height / 2 - inset;
        return ix <= 0 || iy <= 0 || !InEllipse(p, c, ix, iy);
    }

    private static bool InEllipse(PointD p, PointD c, double rx, double ry)
    {
        double nx = (p.X - c.X) / rx, ny = (p.Y - c.Y) / ry;
        return nx * nx + ny * ny <= 1;
    }

    public override IReadOnlyList<PxRect> Footprint(double unitScale, ITextMeasurer text) => [AnnotationGeometry.RoundToPx(Rect).Inflate(2)];
}

/// <summary>Marker rectangle, multiplied over the image so dark text under it stays dark (readable).</summary>
public sealed record HighlighterAnnotation(long Id, AnnotationStyle Style, RectD Rect) : BoxAnnotation(Id, Style, Rect)
{
    public override string Kind => "highlighter";

    public override ToolStyleUse StyleUse => ToolStyleUse.Color;

    public override T Accept<T>(IAnnotationVisitor<T> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    /// <summary>Filled: a marker covers its whole area.</summary>
    public override bool HitTest(PointD p, HitContext context) => HitFilled(p, context);

    public override IReadOnlyList<PxRect> Footprint(double unitScale, ITextMeasurer text) => [AnnotationGeometry.RoundToPx(Rect)];
}

/// <summary>
/// Redaction rectangle (whole pixels). Each block shows the mean of the ORIGINAL source pixels under it, never of other
/// annotations; the exported image keeps only the means (destructive). Block size comes from the stroke size.
/// </summary>
public sealed record PixelateAnnotation(long Id, AnnotationStyle Style, RectD Rect) : BoxAnnotation(Id, Style, Rect)
{
    public override string Kind => "pixelate";

    public override ToolStyleUse StyleUse => ToolStyleUse.Stroke;

    public override T Accept<T>(IAnnotationVisitor<T> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    /// <summary>Filled: the redaction covers its whole area.</summary>
    public override bool HitTest(PointD p, HitContext context) => HitFilled(p, context);

    public override IReadOnlyList<PxRect> Footprint(double unitScale, ITextMeasurer text) => [AnnotationGeometry.RoundToPx(Rect)];
}

public sealed record LineAnnotation(long Id, AnnotationStyle Style, PointD Tail, PointD Tip) : SegmentAnnotation(Id, Style, Tail, Tip)
{
    public override string Kind => "line";

    public override ToolStyleUse StyleUse => ToolStyleUse.Both;

    public override T Accept<T>(IAnnotationVisitor<T> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    public override bool HitTest(PointD p, HitContext context) => HitSegment(p, context);

    public override IReadOnlyList<PxRect> Footprint(double unitScale, ITextMeasurer text) =>
        [RectD.FromPoints(Tail, Tip).Inflate(StrokeWidth(unitScale) / 2.0 + 2).ToPxRectOutside()];
}

/// <summary>Arrow from <see cref="SegmentAnnotation.Tail"/> to <see cref="SegmentAnnotation.Tip"/> (the head is at the tip).</summary>
public sealed record ArrowAnnotation(long Id, AnnotationStyle Style, PointD Tail, PointD Tip) : SegmentAnnotation(Id, Style, Tail, Tip)
{
    public override string Kind => "arrow";

    public override ToolStyleUse StyleUse => ToolStyleUse.Both;

    public override T Accept<T>(IAnnotationVisitor<T> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    public override bool HitTest(PointD p, HitContext context)
    {
        double headLen = StyleMetrics.ArrowHead(StrokeWidth(context.UnitScale), context.UnitScale).Length;
        return HitSegment(p, context) || PointD.Distance(p, Tip) <= headLen * 0.6 + context.Tolerance;
    }

    public override IReadOnlyList<PxRect> Footprint(double unitScale, ITextMeasurer text)
    {
        int w = StrokeWidth(unitScale);
        var (len, width) = StyleMetrics.ArrowHead(w, unitScale);
        return [RectD.FromPoints(Tail, Tip).Inflate(Math.Max(len, width) + w + 2).ToPxRectOutside()];
    }
}

/// <summary>Freehand stroke through already-smoothed points (drawn as quadratic curves through the midpoints).</summary>
public sealed record PenAnnotation(long Id, AnnotationStyle Style, ImmutableArray<PointD> Points) : Annotation(Id, Style)
{
    public override string Kind => "pen";

    public override ToolStyleUse StyleUse => ToolStyleUse.Both;

    public override bool HandlesWhileDrawing => false;

    /// <summary>Scaled into (almost) a point: the stroke's shape would be gone for good.</summary>
    public override bool IsTooSmall => !Points.IsDefaultOrEmpty && Points.Length > 1 && RectD.Bounds(Points) is { Width: < 2, Height: < 2 };

    public override T Accept<T>(IAnnotationVisitor<T> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    public override Annotation Translate(double dx, double dy) =>
        this with { Points = Points.Select(p => new PointD(p.X + dx, p.Y + dy)).ToImmutableArray() };

    public override RectD Bounds(double unitScale, ITextMeasurer text) =>
        Points.IsDefaultOrEmpty ? default : RectD.Bounds(Points).Inflate(StrokeWidth(unitScale) / 2.0);

    /// <summary>The stroke itself, not its bounding box.</summary>
    public override bool HitTest(PointD p, HitContext context)
    {
        if (Points.IsDefaultOrEmpty) return false;
        double reach = StrokeWidth(context.UnitScale) / 2.0 + context.Tolerance;
        if (Points.Length == 1) return PointD.Distance(p, Points[0]) <= reach;
        for (int i = 1; i < Points.Length; i++)
        {
            if (Constrain.DistanceToSegment(p, Points[i - 1], Points[i]) <= reach) return true;
        }
        return false;
    }

    public override IReadOnlyList<(HandleKind Kind, PointD Position)> HandlePoints(double unitScale, ITextMeasurer text) =>
        Points.IsDefaultOrEmpty ? [] : AnnotationGeometry.RectHandles(Bounds(unitScale, text));

    /// <summary>Scales the points within the stroke's bounding box (a drag past the opposite side mirrors it).</summary>
    public override Annotation Resize(HandleKind handle, PointD p, bool constrain, double unitScale, ITextMeasurer text)
    {
        if (Points.IsDefaultOrEmpty) return this;
        var from = RectD.Bounds(Points);
        var to = AnnotationGeometry.ResizeRect(from, handle, p, constrain);
        double sx = from.Width > 0 ? to.Width / from.Width : 1, sy = from.Height > 0 ? to.Height / from.Height : 1;
        // ResizeRect normalises, so detect the flip from the handle side.
        bool flipX = AnnotationGeometry.IsWest(handle) ? p.X > from.Right : AnnotationGeometry.IsEast(handle) && p.X < from.X;
        bool flipY = AnnotationGeometry.IsNorth(handle) ? p.Y > from.Bottom : AnnotationGeometry.IsSouth(handle) && p.Y < from.Y;
        var pts = Points.Select(q => new PointD(
            flipX ? to.Right - (q.X - from.X) * sx : to.X + (q.X - from.X) * sx,
            flipY ? to.Bottom - (q.Y - from.Y) * sy : to.Y + (q.Y - from.Y) * sy)).ToImmutableArray();
        return this with { Points = pts };
    }

    public override IReadOnlyList<PxRect> Footprint(double unitScale, ITextMeasurer text)
    {
        if (Points.IsDefaultOrEmpty) return [];
        double pad = StrokeWidth(unitScale) / 2.0 + 2;
        // Chunks of the stroke: a long diagonal stroke dirties a band, not its whole bounding box.
        const int chunk = 24;
        var list = new List<PxRect>();
        for (int i = 0; i < Points.Length; i += chunk)
        {
            int from = Math.Max(0, i - 1), to = Math.Min(Points.Length, i + chunk + 1);
            list.Add(RectD.Bounds(Points.Skip(from).Take(to - from)).Inflate(pad).ToPxRectOutside());
        }
        return list;
    }

    /// <summary>
    /// A stroke growing at its end: only the geometry from the first differing point (minus the two segments whose
    /// curves depend on it) changes. Caps, joins and anti-aliasing stay within half a width + 2 px of it.
    /// </summary>
    public override IReadOnlyList<PxRect>? ChangeFootprint(Annotation before, double unitScale)
    {
        if (before is not PenAnnotation p0 || p0.Style != Style || p0.Points.IsDefaultOrEmpty || Points.IsDefaultOrEmpty) return null;
        int n = Math.Min(p0.Points.Length, Points.Length);
        int k = 0;
        while (k < n && p0.Points[k] == Points[k]) k++;
        if (k < 3) return null;
        int from = k - 2;
        double pad = StrokeWidth(unitScale) / 2.0 + 2;
        var box = RectD.Bounds(p0.Points.Skip(from)).Union(RectD.Bounds(Points.Skip(from))).Inflate(pad);
        return [box.ToPxRectOutside()];
    }
}

/// <summary>Text; <see cref="Origin"/> is the top-left of the first line box. Lines are separated by '\n'.</summary>
public sealed record TextAnnotation(long Id, AnnotationStyle Style, PointD Origin, string Text) : Annotation(Id, Style)
{
    public override string Kind => "text";

    public override ToolStyleUse StyleUse => ToolStyleUse.Both;

    public override SelectionFrame Frame => SelectionFrame.PaddedBox;

    public override T Accept<T>(IAnnotationVisitor<T> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    public override Annotation Translate(double dx, double dy) => this with { Origin = Origin + new PointD(dx, dy) };

    public override RectD Bounds(double unitScale, ITextMeasurer text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var layout = text.Measure(Text, Style.Size, unitScale);
        return new RectD(Origin.X, Origin.Y, Math.Max(layout.Width, 1), layout.Height);
    }

    public override bool HitTest(PointD p, HitContext context) => Bounds(context.UnitScale, context.Text).Inflate(context.Tolerance).Contains(p);

    public override IReadOnlyList<(HandleKind Kind, PointD Position)> HandlePoints(double unitScale, ITextMeasurer text) => [];

    public override Annotation Resize(HandleKind handle, PointD p, bool constrain, double unitScale, ITextMeasurer text) => this;

    /// <summary>The line boxes and the ink (accents and descenders can leave the line box), plus anti-aliasing.</summary>
    public override IReadOnlyList<PxRect> Footprint(double unitScale, ITextMeasurer text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Text.Length == 0) return [];
        var layout = text.Measure(Text, Style.Size, unitScale);
        var box = new RectD(Origin.X, Origin.Y, layout.Width, layout.Height);
        if (layout.Ink is { } ink) box = box.Union(RectD.FromEdges(Origin.X + ink.Left, Origin.Y + ink.Top, Origin.X + ink.Right, Origin.Y + ink.Bottom));
        return [box.Inflate(2).ToPxRectOutside()];
    }
}

/// <summary>Numbered filled circle. The number is not stored: it is the 1-based position among the document's steps
/// (z-order), so deleting one renumbers the rest.</summary>
public sealed record StepAnnotation(long Id, AnnotationStyle Style, PointD Center) : Annotation(Id, Style)
{
    public override string Kind => "step";

    public override ToolStyleUse StyleUse => ToolStyleUse.Both;

    public override SelectionFrame Frame => SelectionFrame.PaddedBox;

    public override T Accept<T>(IAnnotationVisitor<T> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    public override Annotation Translate(double dx, double dy) => this with { Center = Center + new PointD(dx, dy) };

    public override RectD Bounds(double unitScale, ITextMeasurer text)
    {
        double r = StyleMetrics.StepRadius(Style.Size, unitScale);
        return new RectD(Center.X - r, Center.Y - r, 2 * r, 2 * r);
    }

    public override bool HitTest(PointD p, HitContext context) =>
        PointD.Distance(p, Center) <= StyleMetrics.StepRadius(Style.Size, context.UnitScale) + context.Tolerance;

    public override IReadOnlyList<(HandleKind Kind, PointD Position)> HandlePoints(double unitScale, ITextMeasurer text) => [];

    public override Annotation Resize(HandleKind handle, PointD p, bool constrain, double unitScale, ITextMeasurer text) => this;

    public override IReadOnlyList<PxRect> Footprint(double unitScale, ITextMeasurer text) => [Bounds(unitScale, text).Inflate(2).ToPxRectOutside()];
}

/// <summary>Step numbers (1, 2, 3...) by z-order.</summary>
public static class StepNumbering
{
    public static IReadOnlyDictionary<long, int> Compute(IEnumerable<Annotation> annotations)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        var map = new Dictionary<long, int>();
        int n = 0;
        foreach (var a in annotations)
        {
            if (a is StepAnnotation) map[a.Id] = ++n;
        }
        return map;
    }
}
