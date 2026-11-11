using Avalonia.Media;
using Avalonia.Styling;
using Shotgun.App.Theme;

namespace Shotgun.App.Tests;

/// <summary>The palette of docs/SETTINGS.md 5.1 as data: no window, no application.</summary>
public sealed class PaletteTests
{
    public static TheoryData<string> Candidates()
    {
        var data = new TheoryData<string>();
        foreach (var c in AccentCandidates.All) data.Add(c.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Candidates))]
    public void Every_text_pair_reaches_4_5_to_1_in_both_themes(string name)
    {
        var c = AccentCandidates.Find(name)!;
        foreach (var p in new[] { Palette.Dark(c.Dark), Palette.Light(c.Light) })
        {
            Assert.Empty(ContrastRules.Failures(p).Select(f => f.ToString()));
            Assert.True(Palette.Contrast(p.TextOnAccent, p.Accent) >= 4.5, $"{name} {p.Variant}: TextOnAccent on Accent");
        }
    }

    [Fact]
    public void The_provisional_accent_is_orange_and_each_theme_defines_it_once()
    {
        Assert.Same(AccentCandidates.Orange, AccentCandidates.Default);
        Assert.Equal(Color.FromRgb(0xf8, 0x6b, 0x33), AccentCandidates.Default.Dark);
        Assert.Equal(Color.FromRgb(0xa8, 0x36, 0x0f), AccentCandidates.Default.Light);
        Assert.Equal(4, AccentCandidates.All.Count);
        Assert.Equal(AccentCandidates.All.Count, AccentCandidates.All.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Derived_states_come_from_the_accent()
    {
        var p = Palette.Dark(AccentCandidates.Default.Dark);
        Assert.Equal(Palette.Wash(p.Accent, 0.08), p.AccentSelectedFill);
        Assert.Equal(Palette.Wash(p.Accent, 0.10), p.AccentChoiceFill);
        Assert.Equal(Palette.Wash(p.Accent, 0.60), p.AccentChoiceBorder);
        Assert.Equal(Palette.Wash(p.Accent, 0.06), p.AccentHoverFill);
        Assert.Equal(Palette.Wash(p.Accent, 0.40), p.AccentHoverBorder);
        Assert.Equal(Palette.Wash(p.Accent, 0.18), p.AccentRing);
        Assert.Equal(Palette.Wash(p.Ink, 0.03), p.HoverWash);
        // Hover is lighter in dark and darker in light, so TextOnAccent keeps (or gains) contrast.
        Assert.True(Palette.Luminance(p.AccentHover) > Palette.Luminance(p.Accent));
        var l = Palette.Light(AccentCandidates.Default.Light);
        Assert.True(Palette.Luminance(l.AccentHover) < Palette.Luminance(l.Accent));
        var other = Palette.Dark(AccentCandidates.Blue.Dark);
        Assert.NotEqual(p.AccentChoiceFill, other.AccentChoiceFill);
        Assert.Equal(p.Bg3, other.Bg3);
    }

    [Fact]
    public void Tokens_keep_the_names_used_before_and_add_the_spec_names()
    {
        var keys = Palette.Dark(AccentCandidates.Default.Dark).Tokens().Select(t => t.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        string[] before = ["CardBackground", "CardStroke", "SubtleHover", "SubtlePressed", "Divider", "TextPrimary", "TextSecondary", "SolidWindowBackground",
            "ToolbarBackground", "ToolbarTint", "AccentFill", "AccentFillHover", "TextOnAccent", "ErrorText", "WarningText", "SuccessText", "SubtleSelected",
            "SubtleSelectedHover", "AccentText", "SwatchStroke", "EditorBackdrop", "BannerBackground"];
        string[] spec = ["Bg0", "Bg1", "Bg2", "Bg3", "Line", "Line2", "TextSoft", "TextFaint", "Ink", "Accent", "Info", "Success", "Warning", "Error", "ErrorFill",
            "SwitchTrackOff", "SwitchKnobOff", "Overlay"];
        foreach (var k in before.Concat(spec)) Assert.Contains(k, keys);
        Assert.Equal(keys, Palette.Light(AccentCandidates.Default.Light).Tokens().Select(t => t.Key).ToList());
    }

    [Fact]
    public void Spec_values_are_exact()
    {
        var d = Palette.Dark(AccentCandidates.Default.Dark);
        var l = Palette.Light(AccentCandidates.Default.Light);
        Assert.Equal("#141316", Palette.Hex(d.Overlay));
        Assert.Equal("#ffffff", Palette.Hex(l.Overlay));
        Assert.Equal("#24ffffff", Palette.Hex(d.Line2)); // white 14 %
        Assert.Equal("#331b1c20", Palette.Hex(l.Line2)); // #1b1c20 20 %
        Assert.Equal("#141416", Palette.Hex(d.TextOnAccent));
        Assert.Equal(ThemeVariant.Dark, d.Variant);
        Assert.Equal(Palette.Over(d.Line2, d.Overlay), d.OverlayBorder);
        Assert.Equal(255, d.OverlayBorder.A);
        Assert.Equal(0x00030201u, Palette.ColorRef(Color.FromRgb(1, 2, 3))); // COLORREF is 0x00BBGGRR
    }

    [Theory]
    [InlineData("violet")]
    [InlineData("BLUE")]
    public void Accent_option_is_honoured_in_automated_runs(string name)
    {
        var o = AppOptions.Parse(["--selftest-theme", "--accent", name, "--profile-dir", @"C:\t"]);
        Assert.Equal(name, o.Accent);
        Assert.True(o.SelfTestTheme && o.IsAutomated);
    }

    [Fact]
    public void Accent_option_is_refused_outside_automated_runs_and_for_unknown_names()
    {
        Assert.Throws<FormatException>(() => AppOptions.Parse(["--accent", "violet"]));
        Assert.Throws<FormatException>(() => AppOptions.Parse(["--selftest", "--accent", "teal", "--profile-dir", @"C:\t"]));
    }
}
