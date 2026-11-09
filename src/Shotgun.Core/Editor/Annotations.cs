using System.Collections.Immutable;
using System.Globalization;
using Shotgun.Core.Geometry;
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

/// <summary>Implemented by the renderer (and anything else that must handle every annotation kind).</summary>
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

/// <summary>
/// One committed (or previewed) annotation, in image pixels of the capture (not of the crop). Immutable: every edit
/// produces a new instance with the same <see cref="Id"/>, so documents can be snapshotted for undo and diffed by
/// reference for incremental rendering.
/// </summary>
public abstract record Annotation(long Id, AnnotationStyle Style)
{
    /// <summary>Stable kind name for logs and tests, e.g. "rectangle".</summary>
    public abstract string Kind { get; }

    public abstract T Accept<T>(IAnnotationVisitor<T> visitor);

    public abstract Annotation Translate(double dx, double dy);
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

/// <summary>Outline rectangle. <see cref="Rect"/> is the outer edge of the stroke, on whole pixels (crisp).</summary>
public sealed record RectangleAnnotation(long Id, AnnotationStyle Style, RectD Rect) : Annotation(Id, Style), IRectAnnotation
{
    public override string Kind => "rectangle";

    public override T Accept<T>(IAnnotationVisitor<T> visitor) => visitor.Visit(this);

    public override Annotation Translate(double dx, double dy) => this with { Rect = Rect.Offset(dx, dy) };

    public Annotation WithRect(RectD rect) => this with { Rect = rect };
}

/// <summary>Outline ellipse inscribed in <see cref="Rect"/> (outer edge of the stroke).</summary>
public sealed record EllipseAnnotation(long Id, AnnotationStyle Style, RectD Rect) : Annotation(Id, Style), IRectAnnotation
{
    public override string Kind => "ellipse";

    public override T Accept<T>(IAnnotationVisitor<T> visitor) => visitor.Visit(this);

    public override Annotation Translate(double dx, double dy) => this with { Rect = Rect.Offset(dx, dy) };

    public Annotation WithRect(RectD rect) => this with { Rect = rect };
}

public sealed record LineAnnotation(long Id, AnnotationStyle Style, PointD Tail, PointD Tip) : Annotation(Id, Style), ISegmentAnnotation
{
    public override string Kind => "line";

    public override T Accept<T>(IAnnotationVisitor<T> visitor) => visitor.Visit(this);

    public override Annotation Translate(double dx, double dy) => this with { Tail = Tail + new PointD(dx, dy), Tip = Tip + new PointD(dx, dy) };

    public Annotation WithEnds(PointD tail, PointD tip) => this with { Tail = tail, Tip = tip };
}

/// <summary>Arrow from <see cref="Tail"/> to <see cref="Tip"/> (the head is at <see cref="Tip"/>).</summary>
public sealed record ArrowAnnotation(long Id, AnnotationStyle Style, PointD Tail, PointD Tip) : Annotation(Id, Style), ISegmentAnnotation
{
    public override string Kind => "arrow";

    public override T Accept<T>(IAnnotationVisitor<T> visitor) => visitor.Visit(this);

    public override Annotation Translate(double dx, double dy) => this with { Tail = Tail + new PointD(dx, dy), Tip = Tip + new PointD(dx, dy) };

    public Annotation WithEnds(PointD tail, PointD tip) => this with { Tail = tail, Tip = tip };
}

/// <summary>Freehand stroke through already-smoothed points (drawn as quadratic curves through the midpoints).</summary>
public sealed record PenAnnotation(long Id, AnnotationStyle Style, ImmutableArray<PointD> Points) : Annotation(Id, Style)
{
    public override string Kind => "pen";

    public override T Accept<T>(IAnnotationVisitor<T> visitor) => visitor.Visit(this);

    public override Annotation Translate(double dx, double dy) =>
        this with { Points = Points.Select(p => new PointD(p.X + dx, p.Y + dy)).ToImmutableArray() };
}

/// <summary>Marker rectangle, multiplied over the image so dark text under it stays dark (readable).</summary>
public sealed record HighlighterAnnotation(long Id, AnnotationStyle Style, RectD Rect) : Annotation(Id, Style), IRectAnnotation
{
    public override string Kind => "highlighter";

    public override T Accept<T>(IAnnotationVisitor<T> visitor) => visitor.Visit(this);

    public override Annotation Translate(double dx, double dy) => this with { Rect = Rect.Offset(dx, dy) };

    public Annotation WithRect(RectD rect) => this with { Rect = rect };
}

/// <summary>Text; <see cref="Origin"/> is the top-left of the first line box. Lines are separated by '\n'.</summary>
public sealed record TextAnnotation(long Id, AnnotationStyle Style, PointD Origin, string Text) : Annotation(Id, Style)
{
    public override string Kind => "text";

    public override T Accept<T>(IAnnotationVisitor<T> visitor) => visitor.Visit(this);

    public override Annotation Translate(double dx, double dy) => this with { Origin = Origin + new PointD(dx, dy) };
}

/// <summary>Numbered filled circle. The number is not stored: it is the 1-based position among the document's steps
/// (z-order), so deleting one renumbers the rest.</summary>
public sealed record StepAnnotation(long Id, AnnotationStyle Style, PointD Center) : Annotation(Id, Style)
{
    public override string Kind => "step";

    public override T Accept<T>(IAnnotationVisitor<T> visitor) => visitor.Visit(this);

    public override Annotation Translate(double dx, double dy) => this with { Center = Center + new PointD(dx, dy) };
}

/// <summary>
/// Redaction rectangle (whole pixels). Each block shows the mean of the ORIGINAL source pixels under it, never of other
/// annotations; the exported image keeps only the means (destructive). Block size comes tail the stroke size.
/// </summary>
public sealed record PixelateAnnotation(long Id, AnnotationStyle Style, RectD Rect) : Annotation(Id, Style), IRectAnnotation
{
    public override string Kind => "pixelate";

    public override T Accept<T>(IAnnotationVisitor<T> visitor) => visitor.Visit(this);

    public override Annotation Translate(double dx, double dy) => this with { Rect = Rect.Offset(dx, dy) };

    public Annotation WithRect(RectD rect) => this with { Rect = rect };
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
