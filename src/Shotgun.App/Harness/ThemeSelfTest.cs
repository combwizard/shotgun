using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Shotgun.App.Theme;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --selftest-theme (docs/SETTINGS.md 5 and 9), in-process. For every accent candidate and both themes, all applied
/// in-app only (no system setting, nothing written to the profile):
/// - the Fluent resources (ToggleSwitchFillOn, SliderTrackValueFill, AccentButtonBackground,
///   SystemControlFocusVisualPrimaryBrush, ...) resolve to the Shotgun accent or its documented shade, not to the
///   Windows accent, and the rendered switch, slider, accent button and focus ring show it;
/// - the editor toolbar and the toast are solid, on the Overlay token, with the Line2 border; AppHost.Accent is the dark
///   accent in both themes;
/// - every text token reaches 4.5:1 on the backgrounds it is used on, and TextOnAccent on the accent;
/// - toasts honour reduced motion.
/// With --shots-dir it writes the accent sample sheets (one per candidate and theme) and a contact sheet per theme:
/// generated content only (a settings card mock, the real toolbar rendered off screen, a test pattern), never a grab
/// of the desktop.
/// </summary>
internal static class ThemeSelfTest
{
    private const double SheetScale = 2;
    private const int Tolerance = 3;

    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        int exit = Program.ExitFailure;
        var app = Application.Current!;
        var theme = App.Theme;
        var initialVariant = app.RequestedThemeVariant;
        var initialCandidate = theme.Candidate;
        string? shots = host.Options.ShotsDir;
        if (shots != null) Directory.CreateDirectory(shots);
        var checks = new List<string>();
        var written = new List<string>();
        SampleSheetWindow? window = null;
        var contact = new Dictionary<ThemeVariant, List<(AccentCandidate Candidate, Bitmap Sheet)>> { [ThemeVariant.Dark] = [], [ThemeVariant.Light] = [] };
        try
        {
            var os = app.PlatformSettings?.GetColorValues().AccentColor1;
            r["windows_accent"] = os is { } o ? Palette.Hex(o) : "unknown";
            r["candidates"] = AccentCandidates.All.Select(c => c.ToString()).ToList();

            CheckContrast(checks, r);
            CheckChromeIsSolid(host, checks);

            window = new SampleSheetWindow();
            window.ShowParked();
            var foregroundBefore = Dwm.Foreground();

            foreach (var candidate in AccentCandidates.All)
            {
                theme.Apply(candidate);
                using var annotated = AccentSampleSheet.RenderAnnotations(host.Renderer, new PxSize((int)(520 * SheetScale), (int)(320 * SheetScale)), candidate.Dark, SheetScale);
                foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
                {
                    app.RequestedThemeVariant = variant;
                    await SettleAsync(host, window);
                    var palette = theme.For(variant);
                    string tag = $"{candidate.Name} {(variant == ThemeVariant.Dark ? "dark" : "light")}";
                    Require(palette.Accent == (variant == ThemeVariant.Dark ? candidate.Dark : candidate.Light), $"{tag}: palette accent {Palette.Hex(palette.Accent)}");
                    Require(AppHost.Accent == candidate.Dark, $"{tag}: AppHost.Accent {Palette.Hex(AppHost.Accent)}, expected the dark accent {Palette.Hex(candidate.Dark)}");

                    CheckFluentResources(app, theme, variant, palette, os, tag, checks);
                    CheckChromeTokens(host, variant, palette, tag, checks);

                    using var toolbarShot = RenderToolbar(host, candidate, out var toolbarSize);
                    var sheet = AccentSampleSheet.Build(candidate, palette, toolbarShot, toolbarSize, annotated, new Size(520, 320));
                    window.Sheet = sheet.Root;
                    await SettleAsync(host, window);
                    Require(sheet.FocusButton.Focus(NavigationMethod.Tab), $"{tag}: the sample button did not take the keyboard focus");
                    await SettleAsync(host, window);
                    Require(Dwm.Foreground() != window.Hwnd, $"{tag}: the sample window became the foreground window");
                    var bitmap = window.Render(SheetScale);
                    if (shots != null)
                    {
                        // Written before the pixel checks, so a failing sheet can be looked at.
                        string path = Path.GetFullPath(Path.Combine(shots, $"accent_{candidate.Name}_{(variant == ThemeVariant.Dark ? "dark" : "light")}.png"));
                        bitmap.Save(path, PngBitmapEncoderOptions.Default);
                        written.Add(path);
                        contact[variant].Add((candidate, bitmap));
                    }
                    try
                    {
                        CheckRenderedSheet(window, sheet, bitmap, palette, candidate, tag, checks);
                    }
                    finally
                    {
                        window.Sheet = null;
                        if (shots == null) bitmap.Dispose();
                    }
                }
            }
            Require(Dwm.Foreground() != window.Hwnd, "the sample window took the foreground");
            checks.Add($"foreground window unchanged by the samples: {Dwm.Foreground() == foregroundBefore}");

            if (shots != null)
            {
                foreach (var (variant, sheets) in contact)
                {
                    theme.Apply(initialCandidate);
                    app.RequestedThemeVariant = variant;
                    string path = Path.GetFullPath(Path.Combine(shots, $"contact_{(variant == ThemeVariant.Dark ? "dark" : "light")}.png"));
                    await WriteContactSheetAsync(host, window, sheets, variant, path);
                    written.Add(path);
                }
            }

            theme.Apply(initialCandidate);
            app.RequestedThemeVariant = initialVariant;
            await SettleAsync(host, window);
            await CheckReducedMotionAsync(host, checks);

            r["checks"] = checks;
            r["sample_sheets"] = written;
            r["ok"] = true;
            exit = Program.ExitOk;
            Log.Info($"THEME SELFTEST PASSED ({checks.Count} checks{(written.Count > 0 ? $", {written.Count} sample images" : "")})");
        }
        catch (Exception ex)
        {
            r["checks"] = checks;
            r["ok"] = false;
            r["error"] = ex.ToString();
            Log.Error("THEME SELFTEST FAILED", ex);
        }
        finally
        {
            host.ReducedMotionOverride = null;
            theme.Apply(initialCandidate);
            app.RequestedThemeVariant = initialVariant;
            foreach (var list in contact.Values)
            {
                foreach (var (_, b) in list) b.Dispose();
            }
            window?.Close();
        }
        r.WriteTo(host.Options.ChildResult ?? Path.Combine(host.Profile.IsolatedRoot ?? ".", "theme-result.json"));
        host.Quit(exit);
    }

    /// <summary>Resources and layout follow a theme or accent change after a dispatcher pass or two.</summary>
    private static async Task SettleAsync(AppHost host, Window window)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        await Task.Delay(60);
        window.UpdateLayout();
        host.Editor.Window.Toolbar.UpdateLayout();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ contrast (from the token values)

    /// <summary>
    /// Every accent candidate, both themes, on the surfaces the window really uses (ContrastRules). The accent in use
    /// must pass; the other candidates are reported with what fails, for the day the accent is chosen again.
    /// </summary>
    private static void CheckContrast(List<string> checks, HarnessResult r)
    {
        var failing = new List<string>();
        foreach (var candidate in AccentCandidates.All)
        {
            var problems = new List<string>();
            foreach (var p in new[] { Palette.Dark(candidate.Dark), Palette.Light(candidate.Light) })
            {
                string tag = $"{candidate.Name} {(p.Variant == ThemeVariant.Dark ? "dark" : "light")}";
                var pairs = ContrastRules.Pairs(p).ToList();
                var failures = pairs.Where(x => !x.Passes).ToList();
                problems.AddRange(failures.Select(f => $"{tag}: {f}"));
                var worst = pairs.Where(x => x.Minimum == ContrastRules.Minimum).MinBy(x => x.Ratio)!;
                var onAccent = pairs.First(x => x.Text == "TextOnAccent" && x.Background == "Accent");
                var disabled = pairs.First(x => x.Minimum == ContrastRules.DisabledMinimum);
                checks.Add($"contrast {tag}: {pairs.Count - failures.Count} of {pairs.Count} pairs pass; lowest text {worst}; {onAccent}; disabled button {disabled}");
            }
            if (problems.Count == 0) continue;
            failing.Add($"{candidate.Name} ({string.Join("; ", problems)})");
            Require(candidate != AccentCandidates.Default, $"the accent in use fails contrast: {string.Join("; ", problems)}");
        }
        r["contrast_failing_candidates"] = failing;
        checks.Add(failing.Count == 0
            ? $"contrast: every accent candidate ({string.Join(", ", AccentCandidates.All.Select(c => c.Name))}) passes on every surface it is used on"
            : $"contrast: the accent in use ({AccentCandidates.Default.Name}) passes; candidates that fail: {string.Join(" | ", failing)}");
    }

    // ------------------------------------------------------------------ Fluent re-coloured with the Shotgun accent

    private static void CheckFluentResources(Application app, ShotgunTheme theme, ThemeVariant variant, Palette palette, Color? os, string tag, List<string> checks)
    {
        // Fluent's own keys follow the palette's accent; the rest are Shotgun aliases (ShotgunTheme.Aliases).
        (string Key, Color Expected, string What)[] expected =
        [
            ("ToggleSwitchFillOn", palette.Accent, "Accent"),
            ("SliderTrackValueFill", palette.Accent, "Accent"),
            ("SliderThumbBackground", palette.Accent, "Accent"),
            ("AccentButtonBackground", palette.Accent, "Accent"),
            ("SystemControlHighlightAccentBrush", palette.Accent, "Accent"),
            ("SystemControlFocusVisualPrimaryBrush", palette.Accent, "Accent"),
            ("AccentButtonBackgroundPointerOver", palette.AccentHover, "AccentHover"),
            ("AccentButtonForeground", palette.TextOnAccent, "TextOnAccent"),
            ("ToggleSwitchKnobFillOn", palette.TextOnAccent, "TextOnAccent"),
            ("ToolTipBackground", palette.Overlay, "Overlay"),
        ];
        var found = new List<string>();
        foreach (var (key, want, what) in expected)
        {
            Require(app.TryGetResource(key, variant, out var value), $"{tag}: {key} not found");
            var got = ColorOf(value) ?? throw new HarnessException($"{tag}: {key} is {value?.GetType().Name ?? "null"}, not a solid colour");
            Require(got == want, $"{tag}: {key} is {Palette.Hex(got)}, expected {what} {Palette.Hex(want)}");
            if (os is { } o && what.StartsWith("Accent", StringComparison.Ordinal) && Rgb(o) != Rgb(want))
                Require(Rgb(got) != Rgb(o), $"{tag}: {key} is the Windows accent {Palette.Hex(o)}");
            found.Add($"{key}={Palette.Hex(got)}");
        }

        // The palette drives Fluent's accent and its six shades; Shotgun's AccentHover is the same HSL step as the shade
        // Fluent uses for a hovered accent control in this theme.
        var fluentPalette = theme.FluentPalette(variant);
        Require(fluentPalette.TryGetResource("SystemAccentColor", variant, out var accent) && accent is Color a && a == palette.Accent,
            $"{tag}: SystemAccentColor {accent}, expected {Palette.Hex(palette.Accent)}");
        Require(app.TryGetResource("SystemAccentColor", variant, out var resolved) && resolved is Color ra && ra == palette.Accent,
            $"{tag}: SystemAccentColor resolves to {resolved}, expected {Palette.Hex(palette.Accent)}");
        string shadeKey = variant == ThemeVariant.Dark ? "SystemAccentColorLight1" : "SystemAccentColorDark1";
        Require(fluentPalette.TryGetResource(shadeKey, variant, out var shade) && shade is Color s && Near(s, palette.AccentHover, 1),
            $"{tag}: {shadeKey} {shade}, Shotgun AccentHover {Palette.Hex(palette.AccentHover)}");
        checks.Add($"fluent {tag}: {string.Join(", ", found)}; SystemAccentColor {Palette.Hex(palette.Accent)}, {shadeKey} = AccentHover {Palette.Hex(palette.AccentHover)}" +
                   (os is { } w ? $"; Windows accent {Palette.Hex(w)} not used" : ""));
    }

    private static Color? ColorOf(object? value) => value switch
    {
        ISolidColorBrush b when b.Opacity >= 1 => b.Color,
        ISolidColorBrush b => Palette.Wash(b.Color, b.Color.A / 255.0 * b.Opacity),
        Color c => c,
        _ => null,
    };

    private static uint Rgb(Color c) => (uint)(c.R << 16 | c.G << 8 | c.B);

    private static bool Near(Color a, Color b, int tolerance) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    // ------------------------------------------------------------------ toolbar and toast

    private static void CheckChromeIsSolid(AppHost host, List<string> checks)
    {
        var tb = host.Editor.Window.Toolbar;
        var toast = host.Toasts.Window;
        // With no hint, Avalonia 12 on Windows reports Transparent (a surface with alpha, no backdrop; FRICTION P9-3):
        // what matters is that no backdrop (blur, acrylic, Mica) shows through and the background is opaque.
        static bool Solid(Window w) => w.TransparencyLevelHint.Count == 0
            && w.ActualTransparencyLevel != WindowTransparencyLevel.Blur && w.ActualTransparencyLevel != WindowTransparencyLevel.AcrylicBlur
            && w.ActualTransparencyLevel != WindowTransparencyLevel.Mica && w.Background is ISolidColorBrush { Color.A: 255, Opacity: >= 1 };
        Require(Solid(tb), $"toolbar: hint [{string.Join(", ", tb.TransparencyLevelHint)}], actual {tb.ActualTransparencyLevel}, background {ColorOf(tb.Background)}");
        Require(Solid(toast), $"toast: hint [{string.Join(", ", toast.TransparencyLevelHint)}], actual {toast.ActualTransparencyLevel}, background {ColorOf(toast.Background)}");
        checks.Add($"toolbar and toast are solid: no transparency level requested (actual {tb.ActualTransparencyLevel} / {toast.ActualTransparencyLevel}: no backdrop), opaque background");
    }

    private static void CheckChromeTokens(AppHost host, ThemeVariant variant, Palette palette, string tag, List<string> checks)
    {
        var tb = host.Editor.Window.Toolbar;
        var toast = host.Toasts.Window;
        Require(tb.ActualThemeVariant == variant && toast.ActualThemeVariant == variant, $"{tag}: toolbar {tb.ActualThemeVariant}, toast {toast.ActualThemeVariant}");
        Require(ColorOf(tb.Background) == palette.Overlay, $"{tag}: toolbar background {ColorOf(tb.Background)}, expected Overlay {Palette.Hex(palette.Overlay)}");
        Require(ColorOf(toast.Background) == palette.Overlay, $"{tag}: toast background {ColorOf(toast.Background)}, expected Overlay {Palette.Hex(palette.Overlay)}");
        Require(tb.FrameBorderColor == palette.OverlayBorder, $"{tag}: toolbar border {Palette.Hex(tb.FrameBorderColor)}, expected Line2 over Overlay {Palette.Hex(palette.OverlayBorder)}");
        Require(toast.FrameBorderColor == palette.OverlayBorder, $"{tag}: toast border {Palette.Hex(toast.FrameBorderColor)}, expected {Palette.Hex(palette.OverlayBorder)}");
        string dwm = "";
        foreach (var (name, hwnd) in new[] { ("toolbar", host.Editor.Window.ToolbarHwnd), ("toast", toast.Hwnd) })
        {
            if (Dwm.GetBorderColor(hwnd) is { } bc)
            {
                Require(bc == Palette.ColorRef(palette.OverlayBorder), $"{tag}: DWM border of the {name} is 0x{bc:X6}, expected 0x{Palette.ColorRef(palette.OverlayBorder):X6}");
                dwm += $" {name} DWMWA_BORDER_COLOR 0x{bc:X6};";
            }
            else
            {
                dwm += $" {name} DWMWA_BORDER_COLOR not reported;";
            }
        }
        checks.Add($"chrome {tag}: toolbar and toast background Overlay {Palette.Hex(palette.Overlay)}, border Line2 over Overlay {Palette.Hex(palette.OverlayBorder)};{dwm} AppHost.Accent {Palette.Hex(AppHost.Accent)}");
    }

    /// <summary>The real toolbar's content with a tool, a stroke and the accent colour selected, rendered off screen.</summary>
    private static WriteableBitmap RenderToolbar(AppHost host, AccentCandidate candidate, out Size size)
    {
        var tb = host.Editor.Window.Toolbar;
        var rect = host.Editor.Tools.Tools.First(t => t.Id == "rectangle");
        tb.ShowSampleState(rect, StrokeSize.Medium, EditorPalette.AccentKey, candidate.Dark);
        tb.UpdateLayout();
        var root = tb.Root;
        size = root.Bounds.Size;
        return SampleSheetWindow.Snapshot(root, SheetScale);
    }

    // ------------------------------------------------------------------ the rendered sheet shows the accent

    private static void CheckRenderedSheet(SampleSheetWindow window, AccentSampleSheet sheet, Bitmap bitmap, Palette palette, AccentCandidate candidate, string tag, List<string> checks)
    {
        var px = new List<string>();
        void Expect(string what, Visual visual, Point at, Color want)
        {
            var p = SelectionSample.In(visual, at, window.Surface);
            var got = PixelAt(bitmap, (int)Math.Floor(p.X * SheetScale), (int)Math.Floor(p.Y * SheetScale));
            Require(Near(got, want, Tolerance), $"{tag}: {what} at ({p.X:F1}, {p.Y:F1}) is {Palette.Hex(got)}, expected {Palette.Hex(want)}");
            px.Add($"{what} {Palette.Hex(got)}");
        }

        var track = VisualSearch.Part<Border>(sheet.Switch, "SwitchKnobBounds") ?? throw new HarnessException($"{tag}: no SwitchKnobBounds in the switch");
        Expect("switch on", track, new Point(track.Bounds.Width * 0.25, track.Bounds.Height / 2), palette.Accent);
        var decrease = VisualSearch.Part<RepeatButton>(sheet.Slider, "PART_DecreaseButton") ?? throw new HarnessException($"{tag}: no PART_DecreaseButton in the slider");
        Expect("slider value track", decrease, new Point(decrease.Bounds.Width / 2, decrease.Bounds.Height / 2), palette.Accent);
        Expect("accent button", sheet.AccentButton, new Point(4, sheet.AccentButton.Bounds.Height / 2), palette.Accent);
        Require(sheet.FocusButton.IsFocused, $"{tag}: the focus sample lost the focus");
        Expect("focus ring", sheet.FocusButton, new Point(-3, sheet.FocusButton.Bounds.Height / 2), palette.Accent);

        // The toolbar image: the selected tool (10 % accent over Overlay) and Done (accent).
        var tb = App.Host.Editor.Window.Toolbar;
        var rect = App.Host.Editor.Tools.Tools.First(t => t.Id == "rectangle");
        var selected = tb.ButtonFor(rect)!;
        var sp = selected.TranslatePoint(new Point(3, 3), tb.Root) ?? default;
        Expect("selected tool", sheet.Toolbar, sp, Palette.Over(palette.AccentChoiceFill, palette.Overlay));
        var done = tb.IconOnlyControls().ElementAt(5);
        var dp = done.TranslatePoint(new Point(4, done.Bounds.Height / 2), tb.Root) ?? default;
        Expect("Done", sheet.Toolbar, dp, palette.Accent);

        // The overlay frame is the fixed (dark) accent in both themes.
        Expect("selection frame", sheet.Selection, sheet.Selection.FramePoint, candidate.Dark);
        checks.Add($"rendered {tag}: {string.Join(", ", px)}");
    }

    private static unsafe Color PixelAt(Bitmap bitmap, int x, int y)
    {
        uint v = 0;
        bitmap.CopyPixels(new PixelRect(x, y, 1, 1), (nint)(&v), 4, 4);
        byte a = (byte)(v >> 24);
        if (a == 0) return Color.FromArgb(0, 0, 0, 0);
        // Premultiplied BGRA; the sheet is opaque (the window has a background).
        return Color.FromRgb((byte)Math.Min(255, ((v >> 16) & 0xFF) * 255 / a), (byte)Math.Min(255, ((v >> 8) & 0xFF) * 255 / a), (byte)Math.Min(255, (v & 0xFF) * 255 / a));
    }

    private static async Task WriteContactSheetAsync(AppHost host, SampleSheetWindow window, List<(AccentCandidate Candidate, Bitmap Sheet)> sheets, ThemeVariant variant, string path)
    {
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 24, Margin = new Thickness(24) };
        foreach (var (candidate, sheet) in sheets)
        {
            var image = new Image { Source = sheet, Width = sheet.PixelSize.Width / SheetScale, Height = sheet.PixelSize.Height / SheetScale, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            var frame = new Border { BorderThickness = new Thickness(1), Child = image };
            frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("Line2"));
            row.Children.Add(frame);
        }
        var title = new TextBlock { Text = $"Shotgun accent candidates, {(variant == ThemeVariant.Dark ? "dark" : "light")} theme: {string.Join("   ", sheets.Select(s => s.Candidate.ToString()))}", FontSize = 20, FontWeight = FontWeight.SemiBold, Margin = new Thickness(24, 24, 24, 0) };
        title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("TextPrimary"));
        window.Sheet = new StackPanel { Children = { title, row } };
        await SettleAsync(host, window);
        using var image1x = window.Render(1);
        image1x.Save(path, PngBitmapEncoderOptions.Default);
        window.Sheet = null;
    }

    // ------------------------------------------------------------------ reduced motion

    private static async Task CheckReducedMotionAsync(AppHost host, List<string> checks)
    {
        bool system = !SystemAnimations.ClientAreaAnimationEnabled();
        Require(host.ReducedMotion == system, $"host.ReducedMotion {host.ReducedMotion}, Windows says {(system ? "animations off" : "animations on")}");
        var toast = host.Toasts.Window;
        foreach (bool reduced in new[] { true, false })
        {
            host.ReducedMotionOverride = reduced;
            var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnPresented(ToastContent c) => shown.TrySetResult();
            host.Toasts.Presented += OnPresented;
            try
            {
                host.Toasts.Show(new ToastContent(ToastKind.Info, $"Theme test: reduced motion {(reduced ? "on" : "off")}", "Synthetic toast", null, null, [], TimeSpan.FromSeconds(3), IsOutput: false));
                await WithTimeout(shown.Task, 5000, "the reduced-motion toast");
                if (reduced)
                {
                    Require(!toast.IsSliding && toast.ContentOpacity == 1, $"reduced motion: the toast slides ({toast.IsSliding}) or fades (opacity {toast.ContentOpacity})");
                }
                else
                {
                    Require(toast.IsSliding, "motion on: the toast should slide in");
                }
                await Task.Delay(250);
            }
            finally
            {
                host.Toasts.Presented -= OnPresented;
                toast.Dismiss("theme test");
            }
        }
        host.ReducedMotionOverride = null;
        checks.Add($"reduced motion: Windows animations {(system ? "off" : "on")} (SPI_GETCLIENTAREAANIMATION) = host.ReducedMotion; a toast under reduced motion appears in place without slide or fade, and slides in otherwise");
    }
}
