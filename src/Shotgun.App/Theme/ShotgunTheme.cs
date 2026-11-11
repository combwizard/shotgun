using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace Shotgun.App.Theme;

/// <summary>
/// Shotgun's look as application resources (docs/SETTINGS.md 5.1 and 5.4): one theme dictionary per variant with a
/// brush per token of <see cref="Palette"/>, the Fluent keys re-pointed at those brushes, and the Fluent theme
/// re-coloured through <see cref="FluentTheme.Palettes"/> so that switches, sliders and accent buttons use the
/// Shotgun accent and not the Windows one. Built in code: the accent and its derived states come from one value per
/// theme, which XAML cannot compute.
/// </summary>
internal sealed class ShotgunTheme
{
    // Fluent keys that take a Shotgun token, per variant. Fluent's own accent keys (ToggleSwitchFillOn,
    // SliderTrackValueFill, AccentButtonBackground, ...) are not listed: they follow the palette's Accent.
    private static readonly (string FluentKey, string Token)[] FluentAliases =
    [
        ("SystemControlFocusVisualPrimaryBrush", "Accent"),
        ("AccentButtonForeground", "TextOnAccent"),
        ("AccentButtonForegroundPointerOver", "TextOnAccent"),
        ("AccentButtonForegroundPressed", "TextOnAccent"),
        ("AccentButtonBackgroundPointerOver", "AccentHover"),
        ("AccentButtonBackgroundPressed", "Accent"),
        ("ToggleSwitchKnobFillOn", "TextOnAccent"),
        ("ToggleSwitchKnobFillOnPointerOver", "TextOnAccent"),
        ("ToggleSwitchKnobFillOnPressed", "TextOnAccent"),
        ("ButtonBackground", "Bg3"),
        ("ButtonBackgroundPointerOver", "Bg3"),
        ("ButtonBackgroundPressed", "Bg3"),
        ("ButtonBorderBrush", "Line"),
        ("ButtonBorderBrushPointerOver", "AccentButtonHoverBorder"),
        ("ButtonBorderBrushPressed", "AccentButtonHoverBorder"),
        ("ButtonForeground", "TextPrimary"),
        ("ButtonForegroundPointerOver", "Accent"),
        ("ButtonForegroundPressed", "Accent"),
        ("ToolTipBackground", "Overlay"),
        ("ToolTipBorderBrush", "Line2"),
        ("ToolTipForeground", "TextPrimary"),
    ];

    private readonly Dictionary<string, SolidColorBrush> _dark = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SolidColorBrush> _light = new(StringComparer.Ordinal);
    private readonly ColorPaletteResources _fluentDark = new();
    private readonly ColorPaletteResources _fluentLight = new();

    private ShotgunTheme(AccentCandidate accent)
    {
        Candidate = accent;
        DarkPalette = Palette.Dark(accent.Dark);
        LightPalette = Palette.Light(accent.Light);
    }

    /// <summary>The accent in use.</summary>
    public AccentCandidate Candidate { get; private set; }

    public Palette DarkPalette { get; private set; }

    public Palette LightPalette { get; private set; }

    /// <summary>
    /// The accent of the overlay frame and of the <c>"accent"</c> annotation colour: the dark theme's accent, whatever
    /// the app theme (the frame is drawn over arbitrary screen content, and the colour ends up in exported images).
    /// </summary>
    public Color FixedAccent => Candidate.Dark;

    public Palette For(ThemeVariant variant) => variant == ThemeVariant.Light ? LightPalette : DarkPalette;

    /// <summary>Adds the theme dictionaries to the application and re-colours its Fluent theme.</summary>
    public static ShotgunTheme Install(Application app, AccentCandidate accent)
    {
        ArgumentNullException.ThrowIfNull(app);
        var t = new ShotgunTheme(accent);
        var resources = app.Resources;
        resources.ThemeDictionaries[ThemeVariant.Dark] = Build(t._dark, t.DarkPalette);
        resources.ThemeDictionaries[ThemeVariant.Light] = Build(t._light, t.LightPalette);

        // Theme-independent: the keyboard focus ring is 2 px of accent, 2 px away from the control (2.4).
        resources["SystemControlFocusVisualPrimaryThickness"] = new Thickness(2);
        resources["SystemControlFocusVisualSecondaryThickness"] = new Thickness(0);
        resources["SystemControlFocusVisualMargin"] = new Thickness(-4);
        resources["FocusRingCornerRadius"] = new CornerRadius(9);
        // Radii (5.3): 6 for buttons and inputs, 8 for popups.
        resources["ControlCornerRadius"] = new CornerRadius(6);
        resources["OverlayCornerRadius"] = new CornerRadius(8);

        var fluent = app.Styles.OfType<FluentTheme>().FirstOrDefault()
            ?? throw new InvalidOperationException("App.axaml has no FluentTheme");
        fluent.Palettes[ThemeVariant.Dark] = t._fluentDark;
        fluent.Palettes[ThemeVariant.Light] = t._fluentLight;
        t.ApplyFluentAccent();
        return t;
    }

    /// <summary>
    /// Switches to another accent in-app (sample runs only: <c>--accent</c>, <c>--selftest-theme</c>). Brushes are
    /// re-coloured in place, so every control that uses them updates; no system setting is touched.
    /// </summary>
    public void Apply(AccentCandidate accent)
    {
        ArgumentNullException.ThrowIfNull(accent);
        Candidate = accent;
        DarkPalette = Palette.Dark(accent.Dark);
        LightPalette = Palette.Light(accent.Light);
        Recolour(_dark, DarkPalette);
        Recolour(_light, LightPalette);
        ApplyFluentAccent();
    }

    /// <summary>The palette Fluent derives its accent shades from (SystemAccentColor, ...Light1-3, ...Dark1-3).</summary>
    public ColorPaletteResources FluentPalette(ThemeVariant variant) => variant == ThemeVariant.Light ? _fluentLight : _fluentDark;

    /// <summary>
    /// The application's brush for a token in one variant: the same instance the theme dictionary holds, so a window
    /// that aliases a Fluent key to it (the main window's window-scoped resources) follows an accent change live.
    /// </summary>
    public SolidColorBrush Brush(ThemeVariant variant, string token) =>
        (variant == ThemeVariant.Light ? _light : _dark).TryGetValue(token, out var b) ? b : throw new ArgumentException($"no token '{token}'", nameof(token));

    /// <summary>Names of the Fluent keys re-pointed at a token (harness).</summary>
    public static IReadOnlyList<(string FluentKey, string Token)> Aliases => FluentAliases;

    private void ApplyFluentAccent()
    {
        _fluentDark.Accent = DarkPalette.Accent;
        _fluentLight.Accent = LightPalette.Accent;
    }

    private static ResourceDictionary Build(Dictionary<string, SolidColorBrush> brushes, Palette palette)
    {
        var dict = new ResourceDictionary();
        foreach (var (key, color) in palette.Tokens())
        {
            var brush = new SolidColorBrush(color);
            brushes[key] = brush;
            dict[key] = brush;
        }
        foreach (var (fluentKey, token) in FluentAliases) dict[fluentKey] = brushes[token];
        dict["SystemControlFocusVisualSecondaryBrush"] = new SolidColorBrush(Colors.Transparent);
        return dict;
    }

    private static void Recolour(Dictionary<string, SolidColorBrush> brushes, Palette palette)
    {
        foreach (var (key, color) in palette.Tokens()) brushes[key].Color = color;
    }
}
