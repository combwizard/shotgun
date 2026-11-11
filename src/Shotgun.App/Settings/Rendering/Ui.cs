using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Shotgun.App.Settings.Rendering;

/// <summary>Small builders for the main window's code-built controls (no reflection-based bindings: trim-safe).</summary>
internal static class Ui
{
    public static readonly FontFamily SymbolFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");
    public static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");

    /// <summary>A text block with a size, a weight and a theme brush (by token name, follows the theme live).</summary>
    public static TextBlock Text(string? text, double size, FontWeight weight, string brush, bool wrap = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight };
        if (wrap) t.TextWrapping = TextWrapping.Wrap;
        Bind(t, TextBlock.ForegroundProperty, brush);
        return t;
    }

    /// <summary>Upper-case label with letter spacing in em (card headings, "On this page", rail labels).</summary>
    public static TextBlock Label(string text, double size, FontWeight weight, double letterSpacingEm, string brush)
    {
        var t = Text(text.ToUpperInvariant(), size, weight, brush);
        t.LetterSpacing = size * letterSpacingEm;
        return t;
    }

    public static TextBlock Glyph(string glyph, double size, string brush)
    {
        var t = Text(glyph, size, FontWeight.Normal, brush);
        t.FontFamily = SymbolFont;
        return t;
    }

    /// <summary>
    /// Gives a row's control the keyboard focus. A list (choice cards, segments, swatches) takes it on its selected
    /// item, or its first one: focusing the ListBox itself focuses nothing in Avalonia 12 (FRICTION P10-5).
    /// </summary>
    public static bool FocusControl(Control target, Avalonia.Input.NavigationMethod method = Avalonia.Input.NavigationMethod.Tab)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target is ListBox list && list.ItemCount > 0)
            return list.ContainerFromIndex(Math.Max(0, list.SelectedIndex)) is Control item && item.Focus(method);
        return target.Focus(method);
    }

    public static void Bind(Control control, AvaloniaProperty property, string resource)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.Bind(property, control.GetResourceObservable(resource));
    }
}
