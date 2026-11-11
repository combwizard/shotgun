using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Shotgun.App.Settings.Rendering;

/// <summary>Small builders for the main window's code-built controls (no reflection-based bindings: trim-safe).</summary>
internal static class Ui
{
    public static readonly FontFamily SymbolFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");
    public static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");

    /// <summary>Segoe Fluent Icons CheckMark: the selected choice card's mark.</summary>
    public const string CheckGlyph = "";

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

    /// <summary>The element with the keyboard focus in <paramref name="within"/>'s window, if it is <paramref name="within"/>
    /// or inside it; else null.</summary>
    public static Avalonia.Input.IInputElement? FocusedIn(Visual within)
    {
        ArgumentNullException.ThrowIfNull(within);
        if (within is not Avalonia.Input.InputElement { IsKeyboardFocusWithin: true }) return null;
        return TopLevel.GetTopLevel(within)?.FocusManager?.GetFocusedElement();
    }

    /// <summary>The focus was reached by the keyboard and shows its ring (<c>:focus-visible</c>).</summary>
    public static bool IsFocusVisible(Avalonia.Input.IInputElement? element) =>
        element is StyledElement s && s.Classes.Contains(":focus-visible");

    /// <summary>The navigation method that keeps the ring as it was: shown after keyboard focus, hidden after a click.</summary>
    public static Avalonia.Input.NavigationMethod MethodLike(Avalonia.Input.IInputElement? element) =>
        IsFocusVisible(element) ? Avalonia.Input.NavigationMethod.Tab : Avalonia.Input.NavigationMethod.Unspecified;

    /// <summary>
    /// Moves the keyboard focus from a control that is about to stop taking it (a button that hides or disables itself)
    /// to <paramref name="to"/>, keeping the ring as it was. Does nothing when <paramref name="from"/> does not have the
    /// focus. Avalonia 12 drops the focus of an element that becomes disabled or unfocusable, and Tab would then start
    /// again at the top of the window (FRICTION P13-15).
    /// </summary>
    public static void HandOverFocus(Control from, Control to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (!from.IsKeyboardFocusWithin) return;
        var focused = FocusedIn(from);
        FocusControl(to, MethodLike(focused));
    }

    /// <summary>
    /// As <see cref="HandOverFocus"/>, for a group of controls that is about to hide as a whole (the spool row's buttons
    /// when nothing waits): the focus goes to the next control after <paramref name="last"/> in Tab order outside
    /// <paramref name="scope"/>, as a Tab would take it.
    /// </summary>
    public static void HandOverFocusPast(Control scope, Control last)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(last);
        if (!scope.IsKeyboardFocusWithin) return;
        var top = TopLevel.GetTopLevel(scope);
        var fm = top?.FocusManager;
        if (fm == null) return;
        var method = MethodLike(fm.GetFocusedElement());
        Avalonia.Input.IInputElement? cur = last;
        for (int i = 0; i < 50; i++)
        {
            cur = fm.FindNextElement(Avalonia.Input.NavigationDirection.Next, new Avalonia.Input.FindNextElementOptions { FocusedElement = cur as Avalonia.Input.InputElement, SearchRoot = top });
            if (cur is not Avalonia.Input.InputElement next || ReferenceEquals(next, last)) return;
            // FindNextElement also returns disabled controls (FRICTION P11-4): only one that takes the focus counts.
            if (next is Visual v && v != scope && !scope.IsVisualAncestorOf(v) && next.IsEffectivelyEnabled && next.Focus(method)) return;
        }
    }

    public static void Bind(Control control, AvaloniaProperty property, string resource)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.Bind(property, control.GetResourceObservable(resource));
    }
}
