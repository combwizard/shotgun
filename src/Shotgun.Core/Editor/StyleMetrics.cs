using Shotgun.Core.Settings;

namespace Shotgun.Core.Editor;

/// <summary>
/// Resolves a <see cref="StrokeSize"/> to pixels. Sizes are defined at 100 % and multiplied by the document's unit
/// scale (the DPI scale of the monitor the capture came from), so an annotation looks the same physical size as the
/// UI around it on a 150 % monitor. Every size is a whole number of pixels: rectangles stay crisp.
/// </summary>
public static class StyleMetrics
{
    /// <summary>Line width for rectangles, ellipses, lines, arrows and the pen.</summary>
    public static int StrokeWidth(StrokeSize size, double unitScale) => Px(size switch
    {
        StrokeSize.Small => 2,
        StrokeSize.Large => 8,
        _ => 4,
    }, unitScale);

    /// <summary>Text size (em) in pixels.</summary>
    public static double FontSize(StrokeSize size, double unitScale) => size switch
    {
        StrokeSize.Small => 16,
        StrokeSize.Large => 36,
        _ => 24,
    } * Scale(unitScale);

    /// <summary>Radius of a step-counter circle.</summary>
    public static double StepRadius(StrokeSize size, double unitScale) => size switch
    {
        StrokeSize.Small => 11,
        StrokeSize.Large => 20,
        _ => 15,
    } * Scale(unitScale);

    /// <summary>Pixelate block size; never below 10 px (V1.md 1.4).</summary>
    public static int PixelateBlock(StrokeSize size, double unitScale) => Math.Max(10, Px(size switch
    {
        StrokeSize.Small => 10,
        StrokeSize.Large => 24,
        _ => 16,
    }, unitScale));

    /// <summary>Arrow head length and width for a stroke width.</summary>
    public static (double Length, double Width) ArrowHead(int strokeWidth, double unitScale)
    {
        double len = Math.Max(12 * Scale(unitScale), 4.2 * strokeWidth + 6 * Scale(unitScale));
        return (len, len * 0.92);
    }

    private static double Scale(double unitScale) => unitScale > 0 && double.IsFinite(unitScale) ? unitScale : 1;

    // Away from zero: a half pixel rounds up at every scale (banker's rounding made 2 DIP at 125 % thinner, 2 px,
    // than 10 DIP at 125 %, 13 px, rounded the other way).
    private static int Px(double dips, double unitScale) => Math.Max(1, (int)Math.Round(dips * Scale(unitScale), MidpointRounding.AwayFromZero));
}

/// <summary>
/// The editor palette (V1.md 1.4): eight swatches, the first is the system accent. Settings store a swatch as its
/// key ("accent" or "#RRGGBB"); "accent" resolves to whatever the accent is when the annotation is drawn.
/// </summary>
public static class EditorPalette
{
    public const string AccentKey = EditorSettings.AccentColor;

    /// <summary>Swatch keys, in toolbar order.</summary>
    public static IReadOnlyList<string> Keys { get; } =
    [
        AccentKey,
        "#E81123", // red
        "#F7630C", // orange
        "#FFB900", // yellow
        "#16C60C", // green
        "#B146C2", // purple
        "#000000", // black
        "#FFFFFF", // white
    ];

    /// <summary>Display names for tooltips (same order as <see cref="Keys"/>).</summary>
    public static IReadOnlyList<string> Names { get; } = ["Accent colour", "Red", "Orange", "Yellow", "Green", "Purple", "Black", "White"];

    /// <summary>
    /// The ink a highlighter uses for a colour. A multiplied marker cannot show white (white multiplies to nothing),
    /// and black multiplies to a dark wash that hides text, so the white swatch draws the classic yellow marker and
    /// black a neutral grey one; every other colour is its own ink. The renderer applies this, so the preview while
    /// dragging and the export show the same marker.
    /// </summary>
    public static Argb HighlighterInk(Argb color) => (color.Value & 0xFFFFFF) switch
    {
        0xFFFFFF => new Argb(0xFFFFFF00u), // classic yellow highlighter
        0x000000 => new Argb(0xFF8C8C8Cu), // neutral grey marker
        _ => color,
    };

    /// <summary>The colour for a key; unknown or malformed keys resolve to the accent.</summary>
    public static Argb Resolve(string? key, Argb accent) =>
        key != null && key != AccentKey && Argb.TryParse(key, out var c) ? new Argb(c.Value | 0xFF000000u) : accent;

    /// <summary>Normalises a stored key: one of <see cref="Keys"/> (case-insensitive), else a valid "#RRGGBB", else accent.</summary>
    public static string Normalize(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return AccentKey;
        foreach (var k in Keys)
        {
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return k;
        }
        return Argb.TryParse(key, out var c) && c.A == 0xFF ? c.ToString() : AccentKey;
    }
}
