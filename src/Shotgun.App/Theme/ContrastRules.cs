using Avalonia.Media;

namespace Shotgun.App.Theme;

/// <summary>One text-on-background pair of a palette, its WCAG 2 contrast ratio and the ratio it must reach.</summary>
internal sealed record ContrastPair(string Text, string Background, Color Foreground, Color Back, double Minimum = ContrastRules.Minimum)
{
    public double Ratio => Palette.Contrast(Foreground, Back);

    public bool Passes => Ratio >= Minimum;

    public override string ToString() => $"{Text} on {Background}: {Ratio:F2}:1 (needs {Minimum:0.#}; {Palette.Hex(Foreground)} on {Palette.Hex(Back)})";
}

/// <summary>
/// Text is at least 4.5:1 against its background (docs/SETTINGS.md 5.1), computed from the token values. Every text
/// token is checked on every surface it can sit on, and the accent states on the surfaces they are drawn on in the
/// window: the selected rail item (8 % accent over the rail's Bg1), the selected "On this page" entry (8 % over the
/// page's Bg2), the selected segment (10 % over the segments frame's Bg1), the selected choice card (10 % over Bg2), the
/// selected toolbar tool (10 % over Overlay), a hovered choice card; TextOnAccent on the accent and its hover shade.
/// The text of a disabled button (TextFaint on the card's Bg3, the button having no fill) needs 3:1: WCAG asks nothing
/// of inactive controls, but it must stay readable. TextFaint is otherwise for marks only and is not checked.
/// </summary>
internal static class ContrastRules
{
    public const double Minimum = 4.5;

    /// <summary>What a disabled button's text must reach.</summary>
    public const double DisabledMinimum = 3.0;

    public static IEnumerable<ContrastPair> Pairs(Palette p)
    {
        ArgumentNullException.ThrowIfNull(p);
        (string, Color)[] surfaces = [("Bg0", p.Bg0), ("Bg1", p.Bg1), ("Bg2", p.Bg2), ("Bg3", p.Bg3), ("Overlay", p.Overlay)];
        (string, Color)[] texts =
        [
            ("TextPrimary", p.TextPrimary), ("TextSoft", p.TextSoft), ("TextSecondary", p.TextSecondary), ("Info", p.Info),
            ("Success", p.Success), ("WarningText", p.WarningText), ("ErrorText", p.ErrorText), ("Accent", p.Accent),
        ];
        foreach (var (tn, t) in texts)
        {
            foreach (var (sn, s) in surfaces) yield return new(tn, sn, t, s);
        }
        // Accent and primary text on the accent washes, on the surface each one is drawn on.
        yield return new("Accent", "AccentSelectedFill over Bg1 (selected rail item)", p.Accent, Palette.Over(p.AccentSelectedFill, p.Bg1));
        yield return new("Accent", "AccentSelectedFill over Bg2 (selected \"On this page\" entry)", p.Accent, Palette.Over(p.AccentSelectedFill, p.Bg2));
        yield return new("Accent", "AccentChoiceFill over Bg1 (selected segment)", p.Accent, Palette.Over(p.AccentChoiceFill, p.Bg1));
        yield return new("Accent", "AccentChoiceFill over Overlay (selected toolbar tool)", p.Accent, Palette.Over(p.AccentChoiceFill, p.Overlay));
        yield return new("TextPrimary", "AccentChoiceFill over Bg2 (selected choice card)", p.TextPrimary, Palette.Over(p.AccentChoiceFill, p.Bg2));
        yield return new("TextSecondary", "AccentChoiceFill over Bg2 (selected choice card)", p.TextSecondary, Palette.Over(p.AccentChoiceFill, p.Bg2));
        yield return new("TextSecondary", "AccentHoverFill over Bg2 (hovered choice card)", p.TextSecondary, Palette.Over(p.AccentHoverFill, p.Bg2));
        yield return new("TextOnAccent", "Accent", p.TextOnAccent, p.Accent);
        yield return new("TextOnAccent", "AccentHover", p.TextOnAccent, p.AccentHover);
        yield return new("white", "ErrorFill", Color.FromRgb(0xff, 0xff, 0xff), p.ErrorFill);
        yield return new("TextFaint", "Bg3 (a disabled button on a card)", p.TextFaint, p.Bg3, DisabledMinimum);
    }

    public static IEnumerable<ContrastPair> Failures(Palette p) => Pairs(p).Where(x => !x.Passes);
}
