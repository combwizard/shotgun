using Avalonia;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;

namespace Shotgun.App.Editor;

/// <summary>
/// Image pixels to DIPs of a control: <c>dip = (offset + image * zoom) / scaling</c>, with the offset in whole device
/// pixels. The editor window's view uses its zoom and pan; an overlay window uses zoom 1 and the offset of the frozen
/// frame's origin from its monitor (annotating on the screen, V1.md 1.4.1).
/// </summary>
internal readonly record struct ImageToDip(double OffsetX, double OffsetY, double Zoom, double Scaling)
{
    public Point Map(PointD p) => new((OffsetX + p.X * Zoom) / Scaling, (OffsetY + p.Y * Zoom) / Scaling);

    public Rect Map(RectD r) => new(Map(r.TopLeft), Map(r.BottomRight));

    public PointD Unmap(Point dip) => new((dip.X * Scaling - OffsetX) / Zoom, (dip.Y * Scaling - OffsetY) / Zoom);

    /// <summary>Snaps a DIP rect to whole device pixels.</summary>
    public Rect Snap(Rect r)
    {
        double s = Scaling;
        double x0 = Math.Round(r.X * s) / s, y0 = Math.Round(r.Y * s) / s, x1 = Math.Round(r.Right * s) / s, y1 = Math.Round(r.Bottom * s) / s;
        return new Rect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }
}

/// <summary>
/// The editing chrome both editor hosts draw over the rendered canvas (the editor window's view and the overlay
/// windows): the selected annotation's frame and handles, the text box being typed in with its caret and IME
/// underline, crop / region handles and the size label. Only chrome is drawn here, never annotation pixels: those
/// come from the renderer (V1.md 1.4 WYSIWYG). One implementation, so both hosts look and behave the same.
/// </summary>
internal static class EditorChrome
{
    private static readonly IPen HandleSquarePen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(160, 0, 0, 0)), 1);
    private static readonly Typeface LabelFace = new("Segoe UI Variable Text, Segoe UI");
    private static readonly IBrush LabelBrush = new ImmutableSolidColorBrush(Color.FromArgb(200, 32, 32, 32));

    /// <summary>Frame and handles of the selected annotation, if any.</summary>
    public static void DrawSelection(DrawingContext context, EditorController c, ImageToDip map, Color accentColor)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(c);
        if (c.Selection is not { } id || c.Displayed.Find(id) is not { } a) return;
        var accent = new ImmutableSolidColorBrush(accentColor);
        var handles = a.HandlePoints(c.UnitScale, c.Text);
        if (a.Frame != SelectionFrame.HandlesOnly)
        {
            var box = map.Map(a.Bounds(c.UnitScale, c.Text));
            if (a.Frame == SelectionFrame.PaddedBox) box = box.Inflate(4);
            var pen = new ImmutablePen(accent, 1, handles.Count == 0 ? new ImmutableDashStyle([3, 2], 0) : null);
            context.DrawRectangle(null, pen, map.Snap(box).Deflate(0.5 / map.Scaling));
        }
        foreach (var (_, pos) in handles) DrawHandle(context, map.Map(pos), square: false, accentColor);
    }

    /// <summary>A round (annotation) or square (crop, region) handle centred on a DIP point.</summary>
    public static void DrawHandle(DrawingContext context, Point center, bool square, Color accentColor)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (square)
        {
            context.DrawRectangle(Brushes.White, HandleSquarePen, new Rect(center.X - 4.5, center.Y - 4.5, 9, 9), 1.5, 1.5);
            return;
        }
        context.DrawEllipse(Brushes.White, new ImmutablePen(new ImmutableSolidColorBrush(accentColor), 1.5), center, 4.5, 4.5);
    }

    /// <summary>A "W × H" pill centred under <paramref name="around"/> (above it when it would pass <paramref name="maxBottom"/>).</summary>
    public static void DrawSizeLabel(DrawingContext context, Rect around, string text, double maxBottom, double minTop = double.NegativeInfinity)
    {
        ArgumentNullException.ThrowIfNull(context);
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, 12, Brushes.White);
        double w = ft.Width + 16, h = ft.Height + 6;
        double x = around.X + (around.Width - w) / 2;
        double y = around.Bottom + 8;
        if (y + h > maxBottom - 4) y = around.Bottom - h - 8;
        if (y < minTop) y = minTop + 4;
        var pill = new Rect(x, y, w, h);
        context.DrawRectangle(LabelBrush, null, pill, h / 2, h / 2);
        context.DrawText(ft, new Point(x + 8, y + 3));
    }

    /// <summary>The text being typed: its dashed box, the IME composition underline and (when on) the caret.</summary>
    public static void DrawTextEdit(DrawingContext context, EditorController c, ImageToDip map, Color accentColor, bool caretOn)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(c);
        if (c.TextEdit is not { } te) return;
        var box = map.Map(TextBox(c)).Inflate(4);
        var accent = new ImmutableSolidColorBrush(accentColor);
        context.DrawRectangle(null, new ImmutablePen(accent, 1, new ImmutableDashStyle([3, 2], 0)), map.Snap(box).Deflate(0.5 / map.Scaling));

        var layout = c.Text.Measure(te.DisplayText, te.Style.Size, c.UnitScale);
        if (te.Preedit.Length > 0)
        {
            var (x0, top, h) = layout.Caret(te.Caret);
            var (x1, _, _) = layout.Caret(te.Caret + te.Preedit.Length);
            var a = map.Map(new PointD(te.Origin.X + x0, te.Origin.Y + top + h * 0.92));
            var b = map.Map(new PointD(te.Origin.X + x1, te.Origin.Y + top + h * 0.92));
            context.DrawLine(new ImmutablePen(new ImmutableSolidColorBrush(new Color(255, te.Style.Color.R, te.Style.Color.G, te.Style.Color.B)), 1.5), a, b);
        }

        if (!caretOn) return;
        context.FillRectangle(new ImmutableSolidColorBrush(new Color(255, te.Style.Color.R, te.Style.Color.G, te.Style.Color.B)), CaretRect(c, map));
    }

    /// <summary>The box the text being typed grows in (image pixels; at least 0.6 em wide, so an empty edit shows).</summary>
    public static RectD TextBox(EditorController c)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.TextEdit is not { } te) return default;
        var layout = c.Text.Measure(te.DisplayText, te.Style.Size, c.UnitScale);
        double em = StyleMetrics.FontSize(te.Style.Size, c.UnitScale);
        return new RectD(te.Origin.X, te.Origin.Y, Math.Max(layout.Width, em * 0.6), layout.Height);
    }

    /// <summary>The caret rectangle in DIPs (also the IME candidate window's anchor); empty when nothing is typed.</summary>
    public static Rect CaretRect(EditorController? c, ImageToDip map)
    {
        if (c?.TextEdit is not { } te) return default;
        var layout = c.Text.Measure(te.DisplayText, te.Style.Size, c.UnitScale);
        var (x, top, h) = layout.Caret(te.DisplayCaret);
        var p = map.Map(new PointD(te.Origin.X + x, te.Origin.Y + top));
        double s = map.Scaling;
        double w = Math.Max(1, Math.Round(Math.Max(1.5, h * map.Zoom / s / 18) * s)) / s;
        return new Rect(Math.Round(p.X * s) / s, p.Y, w, h * map.Zoom / s);
    }

    /// <summary>The pointer cursor a tool asks for.</summary>
    public static Cursor CursorFor(ToolCursor c) => new(c switch
    {
        ToolCursor.Crosshair => StandardCursorType.Cross,
        ToolCursor.IBeam => StandardCursorType.Ibeam,
        ToolCursor.Move => StandardCursorType.SizeAll,
        ToolCursor.SizeNorthSouth => StandardCursorType.SizeNorthSouth,
        ToolCursor.SizeWestEast => StandardCursorType.SizeWestEast,
        ToolCursor.SizeNorthWestSouthEast => StandardCursorType.TopLeftCorner,
        ToolCursor.SizeNorthEastSouthWest => StandardCursorType.TopRightCorner,
        _ => StandardCursorType.Arrow,
    });
}

/// <summary>A control that hosts text editing for the IME: the visual, the caret and the controller.</summary>
internal interface IEditorImeHost
{
    Visual ImeVisual { get; }

    /// <summary>Caret rectangle in DIPs of <see cref="ImeVisual"/>.</summary>
    Rect CaretRectDip { get; }

    EditorController? Controller { get; }
}

/// <summary>Avalonia's IME bridge for the text tool (Win32 IMM32 underneath), for either editor host.</summary>
internal sealed class EditorImeClient(IEditorImeHost host) : TextInputMethodClient
{
    public override Visual TextViewVisual => host.ImeVisual;

    public override bool SupportsPreedit => true;

    public override bool SupportsSurroundingText => false;

    public override string SurroundingText => "";

    public override Rect CursorRectangle => host.CaretRectDip;

    public override TextSelection Selection
    {
        get => new(0, 0);
        set { }
    }

    public override void SetPreeditText(string? preeditText) => SetPreeditText(preeditText, null);

    public override void SetPreeditText(string? preeditText, int? cursorPos) => host.Controller?.SetPreedit(preeditText, cursorPos);

    public void NotifyCaretMoved() => RaiseCursorRectangleChanged();
}
