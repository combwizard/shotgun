using Avalonia.Media;
using Avalonia.Styling;

namespace Shotgun.App.Theme;

/// <summary>
/// An accent colour for both themes. The accent is chosen from samples (docs/SETTINGS.md 5.1); until then the
/// candidates live here and <see cref="AccentCandidates.Default"/> is the one the app uses. Everything that shows the
/// accent derives from these two values.
/// </summary>
internal sealed record AccentCandidate(string Name, Color Dark, Color Light)
{
    public override string ToString() => $"{Name} {Palette.Hex(Dark)} / {Palette.Hex(Light)}";
}

internal static class AccentCandidates
{
    // The one place each theme's accent is defined. Each one keeps TextOnAccent (#141416 on the dark accent, white on
    // the light one) at 4.5:1 or more, and is clear of the semantic colours (amber warning, red error, cyan info,
    // lime success). --selftest-theme checks the contrast of every candidate.
    public static readonly AccentCandidate Orange = new("orange", Color.FromRgb(0xf8, 0x6b, 0x33), Color.FromRgb(0xa8, 0x36, 0x0f));
    public static readonly AccentCandidate Violet = new("violet", Color.FromRgb(0xa7, 0x8b, 0xfa), Color.FromRgb(0x6d, 0x28, 0xd9));
    public static readonly AccentCandidate Pink = new("pink", Color.FromRgb(0xf4, 0x72, 0xb6), Color.FromRgb(0xbe, 0x18, 0x5d));
    public static readonly AccentCandidate Blue = new("blue", Color.FromRgb(0x5c, 0x9d, 0xff), Color.FromRgb(0x1c, 0x57, 0xc9));

    /// <summary>The provisional accent (docs/SETTINGS.md 5.1): orange.</summary>
    public static AccentCandidate Default => Orange;

    public static IReadOnlyList<AccentCandidate> All { get; } = [Orange, Violet, Pink, Blue];

    public static AccentCandidate? Find(string name) =>
        All.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Shotgun's palette for one theme (docs/SETTINGS.md 5.1): the token values, and every accent state derived from the
/// one accent. Pure data: <see cref="ShotgunTheme"/> turns it into theme resources, and the theme self-test computes
/// contrast from the same values.
/// </summary>
internal sealed record Palette
{
    private static readonly Color White = Color.FromRgb(0xff, 0xff, 0xff);
    private static readonly Color Ink900 = Color.FromRgb(0x1b, 0x1c, 0x20);

    public required ThemeVariant Variant { get; init; }

    public required Color Bg0 { get; init; }

    public required Color Bg1 { get; init; }

    public required Color Bg2 { get; init; }

    public required Color Bg3 { get; init; }

    public required Color Line { get; init; }

    public required Color Line2 { get; init; }

    public required Color TextPrimary { get; init; }

    public required Color TextSoft { get; init; }

    public required Color TextSecondary { get; init; }

    /// <summary>Marks only, never text.</summary>
    public required Color TextFaint { get; init; }

    /// <summary>Base of hover washes.</summary>
    public required Color Ink { get; init; }

    public required Color Accent { get; init; }

    public required Color TextOnAccent { get; init; }

    public required Color Info { get; init; }

    public required Color Success { get; init; }

    public required Color Warning { get; init; }

    public required Color WarningText { get; init; }

    public required Color Error { get; init; }

    public required Color ErrorText { get; init; }

    /// <summary>Fill under white text.</summary>
    public required Color ErrorFill { get; init; }

    public required Color SwitchTrackOff { get; init; }

    public required Color SwitchKnobOff { get; init; }

    /// <summary>Toolbar, toast, popups.</summary>
    public required Color Overlay { get; init; }

    // ------------------------------------------------------------------ derived accent states (5.1)

    /// <summary>Accent button hover: Fluent's own shade of the accent, the lighter one in dark and the darker one in
    /// light, so TextOnAccent keeps its contrast. The same HSL step as Fluent's SystemAccentColorLight1 / Dark1
    /// (--selftest-theme checks that they match).</summary>
    public Color AccentHover => Variant == ThemeVariant.Dark ? ShiftLightness(Accent, 39.0 / 255.0) : ShiftLightness(Accent, -19.0 / 170.0);

    /// <summary>3 % ink: hover on rail and list items.</summary>
    public Color HoverWash => Wash(Ink, 0.03);

    /// <summary>6 % accent: a hovered choice card (with <see cref="AccentHoverBorder"/>); a hovered toolbar tool.</summary>
    public Color AccentHoverFill => Wash(Accent, 0.06);

    public Color AccentHoverBorder => Wash(Accent, 0.40);

    /// <summary>8 % accent: a selected rail or list item.</summary>
    public Color AccentSelectedFill => Wash(Accent, 0.08);

    /// <summary>10 % accent: a selected choice card (with <see cref="AccentChoiceBorder"/>); the selected toolbar tool.</summary>
    public Color AccentChoiceFill => Wash(Accent, 0.10);

    public Color AccentChoiceBorder => Wash(Accent, 0.60);

    /// <summary>18 % accent: the 3 px focus ring of inputs.</summary>
    public Color AccentRing => Wash(Accent, 0.18);

    /// <summary>50 % accent: the border of a hovered neutral button (its text turns accent).</summary>
    public Color AccentButtonHoverBorder => Wash(Accent, 0.50);

    /// <summary>Scroll bar thumb: 35 % accent, full accent on hover.</summary>
    public Color ScrollThumb => Wash(Accent, 0.35);

    /// <summary>Ring around a colour swatch (a mark, not text).</summary>
    public Color SwatchStroke => Wash(Ink, Variant == ThemeVariant.Dark ? 0.36 : 0.22);

    /// <summary>The <see cref="Line2"/> border composed over <see cref="Overlay"/>: what DWM draws around a solid
    /// toolbar or toast (DWMWA_BORDER_COLOR takes an opaque colour).</summary>
    public Color OverlayBorder => Over(Line2, Overlay);

    public static Palette Dark(Color accent) => new()
    {
        Variant = ThemeVariant.Dark,
        Bg0 = Color.FromRgb(0x14, 0x14, 0x16),
        Bg1 = Color.FromRgb(0x1a, 0x1b, 0x1e),
        Bg2 = Color.FromRgb(0x22, 0x23, 0x27),
        Bg3 = Color.FromRgb(0x2c, 0x2d, 0x32),
        Line = Wash(White, 0.07),
        Line2 = Wash(White, 0.14),
        TextPrimary = Color.FromRgb(0xf0, 0xf0, 0xf0),
        TextSoft = Color.FromRgb(0xd6, 0xd7, 0xdb),
        TextSecondary = Color.FromRgb(0x9a, 0x9c, 0xa3),
        TextFaint = Color.FromRgb(0x7a, 0x7c, 0x83),
        Ink = White,
        Accent = accent,
        TextOnAccent = Color.FromRgb(0x14, 0x14, 0x16),
        Info = Color.FromRgb(0x4d, 0xc8, 0xe9),
        Success = Color.FromRgb(0xa8, 0xdf, 0x23),
        Warning = Color.FromRgb(0xf0, 0xc0, 0x40),
        WarningText = Color.FromRgb(0xf6, 0xd9, 0x8c),
        Error = Color.FromRgb(0xe0, 0x55, 0x55),
        ErrorText = Color.FromRgb(0xf0, 0x85, 0x85),
        ErrorFill = Color.FromRgb(0xbd, 0x3a, 0x3a),
        SwitchTrackOff = Color.FromRgb(0x3a, 0x3b, 0x41),
        SwitchKnobOff = Color.FromRgb(0xb9, 0xba, 0xc0),
        Overlay = Color.FromRgb(0x14, 0x13, 0x16),
    };

    public static Palette Light(Color accent) => new()
    {
        Variant = ThemeVariant.Light,
        Bg0 = Color.FromRgb(0xe6, 0xe8, 0xec),
        Bg1 = Color.FromRgb(0xf3, 0xf4, 0xf6),
        Bg2 = Color.FromRgb(0xff, 0xff, 0xff),
        Bg3 = Color.FromRgb(0xe9, 0xeb, 0xef),
        Line = Wash(Ink900, 0.10),
        Line2 = Wash(Ink900, 0.20),
        TextPrimary = Ink900,
        TextSoft = Color.FromRgb(0x33, 0x35, 0x3c),
        TextSecondary = Color.FromRgb(0x55, 0x59, 0x62),
        TextFaint = Color.FromRgb(0x66, 0x6a, 0x73),
        Ink = Ink900,
        Accent = accent,
        TextOnAccent = White,
        Info = Color.FromRgb(0x06, 0x67, 0x85),
        Success = Color.FromRgb(0x3f, 0x6b, 0x0a),
        Warning = Color.FromRgb(0x7a, 0x52, 0x00),
        WarningText = Color.FromRgb(0x6b, 0x47, 0x00),
        Error = Color.FromRgb(0xc0, 0x39, 0x2b),
        ErrorText = Color.FromRgb(0xb4, 0x23, 0x18),
        ErrorFill = Color.FromRgb(0xb4, 0x23, 0x18),
        SwitchTrackOff = Color.FromRgb(0x86, 0x8a, 0x93),
        SwitchKnobOff = White,
        Overlay = White,
    };

    /// <summary>
    /// Chrome drawn over arbitrary screen content (the overlay's magnifier readout): the dark palette whatever the app
    /// theme, like the overlay frame's accent. Its accent is not used.
    /// </summary>
    public static Palette ScreenChrome { get; } = Dark(Colors.Transparent);

    public static Palette For(ThemeVariant variant, AccentCandidate accent) =>
        variant == ThemeVariant.Light ? Light(accent.Light) : Dark(accent.Dark);

    /// <summary>
    /// Every token as a brush resource: the names of docs/SETTINGS.md 5.1, the derived accent states, and the names
    /// the XAML and code used before this palette (mapped onto it rather than renamed at every use).
    /// </summary>
    public IEnumerable<KeyValuePair<string, Color>> Tokens()
    {
        static KeyValuePair<string, Color> T(string key, Color c) => new(key, c);

        // docs/SETTINGS.md 5.1
        yield return T("Bg0", Bg0);
        yield return T("Bg1", Bg1);
        yield return T("Bg2", Bg2);
        yield return T("Bg3", Bg3);
        yield return T("Line", Line);
        yield return T("Line2", Line2);
        yield return T("TextPrimary", TextPrimary);
        yield return T("TextSoft", TextSoft);
        yield return T("TextSecondary", TextSecondary);
        yield return T("TextFaint", TextFaint);
        yield return T("Ink", Ink);
        yield return T("Accent", Accent);
        yield return T("TextOnAccent", TextOnAccent);
        yield return T("Info", Info);
        yield return T("Success", Success);
        yield return T("Warning", Warning);
        yield return T("WarningText", WarningText);
        yield return T("Error", Error);
        yield return T("ErrorText", ErrorText);
        yield return T("ErrorFill", ErrorFill);
        yield return T("SwitchTrackOff", SwitchTrackOff);
        yield return T("SwitchKnobOff", SwitchKnobOff);
        yield return T("Overlay", Overlay);

        // Derived accent states
        yield return T("AccentHover", AccentHover);
        yield return T("HoverWash", HoverWash);
        yield return T("AccentHoverFill", AccentHoverFill);
        yield return T("AccentHoverBorder", AccentHoverBorder);
        yield return T("AccentSelectedFill", AccentSelectedFill);
        yield return T("AccentChoiceFill", AccentChoiceFill);
        yield return T("AccentChoiceBorder", AccentChoiceBorder);
        yield return T("AccentRing", AccentRing);
        yield return T("AccentButtonHoverBorder", AccentButtonHoverBorder);
        yield return T("ScrollThumb", ScrollThumb);
        yield return T("SwatchStroke", SwatchStroke);

        // Names from before this palette
        yield return T("CardBackground", Bg3);
        yield return T("CardStroke", Line);
        yield return T("Divider", Line);
        yield return T("SubtleHover", HoverWash);
        yield return T("SubtlePressed", HoverWash);
        yield return T("SubtleSelected", AccentSelectedFill);
        yield return T("SubtleSelectedHover", AccentChoiceFill);
        yield return T("SolidWindowBackground", Bg1);
        yield return T("ToolbarBackground", Overlay);
        yield return T("ToolbarTint", Overlay);
        yield return T("BannerBackground", Overlay);
        yield return T("EditorBackdrop", Bg0);
        yield return T("AccentFill", Accent);
        yield return T("AccentFillHover", AccentHover);
        yield return T("AccentText", Accent);
        yield return T("SuccessText", Success);
    }

    // ------------------------------------------------------------------ colour arithmetic

    /// <summary>The colour at <paramref name="alpha"/> (0..1).</summary>
    public static Color Wash(Color c, double alpha) => Color.FromArgb((byte)Math.Round(alpha * 255), c.R, c.G, c.B);

    /// <summary><paramref name="fg"/> composed over an opaque <paramref name="bg"/>.</summary>
    public static Color Over(Color fg, Color bg)
    {
        double a = fg.A / 255.0;
        byte Mix(byte f, byte b) => (byte)Math.Round(f * a + b * (1 - a));
        return Color.FromRgb(Mix(fg.R, bg.R), Mix(fg.G, bg.G), Mix(fg.B, bg.B));
    }

    public static Color ShiftLightness(Color c, double delta)
    {
        var hsl = c.ToHsl();
        return new HslColor(hsl.A, hsl.H, hsl.S, hsl.L + delta).ToRgb();
    }

    /// <summary>WCAG 2 relative luminance of an opaque colour.</summary>
    public static double Luminance(Color c)
    {
        static double Lin(byte v)
        {
            double s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    /// <summary>WCAG 2 contrast ratio on an opaque background; a translucent foreground is composed over it first.</summary>
    public static double Contrast(Color foreground, Color background)
    {
        if (background.A != 255) throw new ArgumentException($"background {Hex(background)} is not opaque", nameof(background));
        var fg = foreground.A == 255 ? foreground : Over(foreground, background);
        double a = Luminance(fg), b = Luminance(background);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    public static string Hex(Color c) => c.A == 255 ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : $"#{c.A:x2}{c.R:x2}{c.G:x2}{c.B:x2}";

    /// <summary>0x00BBGGRR for DWM.</summary>
    public static uint ColorRef(Color c) => (uint)(c.B << 16 | c.G << 8 | c.R);
}
