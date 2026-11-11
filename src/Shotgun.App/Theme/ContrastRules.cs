using Avalonia.Media;

namespace Shotgun.App.Theme;

/// <summary>One text-on-background pair of a palette and its WCAG 2 contrast ratio.</summary>
internal sealed record ContrastPair(string Text, string Background, Color Foreground, Color Back)
{
    public double Ratio => Palette.Contrast(Foreground, Back);

    public override string ToString() => $"{Text} on {Background}: {Ratio:F2}:1 ({Palette.Hex(Foreground)} on {Palette.Hex(Back)})";
}

/// <summary>
/// Text is at least 4.5:1 against its background (docs/SETTINGS.md 5.1), computed from the token values. Every text
/// token is checked on every surface it can sit on, the accent where it is text (selected items, hovered buttons, the
/// toast's success glyph), and TextOnAccent on the accent and its hover shade. TextFaint is for marks only and is not
/// checked.
/// </summary>
internal static class ContrastRules
{
    public const double Minimum = 4.5;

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
        // Accent and primary text on the accent washes: a selected rail or list item (8 % on Bg1), a selected choice
        // card (10 % on Bg2), the selected toolbar tool (10 % on Overlay), a hovered choice card (6 % on Bg2).
        yield return new("Accent", "AccentSelectedFill over Bg1", p.Accent, Palette.Over(p.AccentSelectedFill, p.Bg1));
        yield return new("Accent", "AccentChoiceFill over Overlay", p.Accent, Palette.Over(p.AccentChoiceFill, p.Overlay));
        yield return new("TextPrimary", "AccentChoiceFill over Bg2", p.TextPrimary, Palette.Over(p.AccentChoiceFill, p.Bg2));
        yield return new("TextSecondary", "AccentChoiceFill over Bg2", p.TextSecondary, Palette.Over(p.AccentChoiceFill, p.Bg2));
        yield return new("TextSecondary", "AccentHoverFill over Bg2", p.TextSecondary, Palette.Over(p.AccentHoverFill, p.Bg2));
        yield return new("TextOnAccent", "Accent", p.TextOnAccent, p.Accent);
        yield return new("TextOnAccent", "AccentHover", p.TextOnAccent, p.AccentHover);
        yield return new("white", "ErrorFill", Color.FromRgb(0xff, 0xff, 0xff), p.ErrorFill);
    }

    public static IEnumerable<ContrastPair> Failures(Palette p) => Pairs(p).Where(x => x.Ratio < Minimum);
}
