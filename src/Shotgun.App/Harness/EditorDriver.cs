using Avalonia;
using Avalonia.Input;
using Shotgun.App.Editor;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// Drives the open editor in-process (no synthetic OS input): pointer samples go to
/// <see cref="EditorView.HandlePointer"/> in DIPs (the same entry point real pointer events use, so the view's
/// zoom / DPI conversion is exercised), keys to <see cref="EditorWindow.HandleKey"/>, typed text to
/// <see cref="EditorWindow.HandleTextInput"/>, toolbar actions to the window's toolbar handlers.
/// </summary>
internal sealed class EditorDriver(EditorWindow editor)
{
    public EditorWindow Window => editor;

    public EditorController C => editor.Controller ?? throw new HarnessException("no editor session");

    public EditorView View => editor.View;

    public DocumentState Doc => C.Document;

    private Point Dip(double x, double y) => View.ViewFromImage(new PointD(x, y));

    /// <summary>Selects a tool by its shortcut letter (through the window's key handler).</summary>
    public void Tool(char shortcut)
    {
        var key = Avalonia.Input.Key.A + (char.ToUpperInvariant(shortcut) - (int)'A');
        Require(editor.HandleKey(key, KeyModifiers.None), $"tool key {shortcut} not handled");
        Require(char.ToUpperInvariant(C.ActiveTool.Shortcut) == char.ToUpperInvariant(shortcut), $"tool key {shortcut} selected {C.ActiveTool.Id}");
    }

    public void Drag(double x0, double y0, double x1, double y1, ToolModifiers m = ToolModifiers.None, int steps = 8)
    {
        View.HandlePointer(PointerAction.Down, Dip(x0, y0), m);
        for (int i = 1; i <= steps; i++) View.HandlePointer(PointerAction.Move, Dip(x0 + (x1 - x0) * i / steps, y0 + (y1 - y0) * i / steps), m);
        View.HandlePointer(PointerAction.Up, Dip(x1, y1), m);
    }

    /// <summary>A freehand stroke through the given points (many intermediate samples, like a real mouse).</summary>
    public void Stroke(IReadOnlyList<PointD> points)
    {
        View.HandlePointer(PointerAction.Down, Dip(points[0].X, points[0].Y), ToolModifiers.None);
        for (int i = 1; i < points.Count; i++) View.HandlePointer(PointerAction.Move, Dip(points[i].X, points[i].Y), ToolModifiers.None);
        View.HandlePointer(PointerAction.Up, Dip(points[^1].X, points[^1].Y), ToolModifiers.None);
    }

    public void Click(double x, double y, int clicks = 1, ToolModifiers m = ToolModifiers.None)
    {
        View.HandlePointer(PointerAction.Down, Dip(x, y), m, clicks);
        View.HandlePointer(PointerAction.Up, Dip(x, y), m, clicks);
    }

    public void Type(string text) => Require(editor.HandleTextInput(text), $"typed text '{text}' was not accepted (no text edit active?)");

    public bool Key(Key key, KeyModifiers modifiers = KeyModifiers.None) => editor.HandleKey(key, modifiers);

    /// <summary>Waits until everything changed so far is in a rendered frame.</summary>
    public Task FrameAsync() => View.NextFrameRenderedAsync();

    /// <summary>The canvas equals a from-scratch render of what it shows (the incremental path was exact at runtime).</summary>
    public long CanvasDifferenceFromFullRender()
    {
        var s = C.Session;
        using var full = ImageComposer.RenderFinal(s.Renderer, new RenderScene(s.Capture.Pixels, C.Displayed.Annotations, s.UnitScale), new PxRect(PxPoint.Origin, s.ImageSize));
        return s.Canvas.CountDifferentPixels(full);
    }

    /// <summary>
    /// Draws one of every annotation type through the tools, laid out by fractions of the image so it works for any
    /// capture size: rectangle, circle (Shift), 45-degree line (Shift), arrow, pen, highlighter, two-line text with
    /// accents, CJK and emoji, three steps, pixelate. Returns the kinds now in the document.
    /// </summary>
    public IReadOnlyDictionary<string, int> DrawEverything()
    {
        var size = C.Session.ImageSize;
        double W = size.Width, H = size.Height;
        Tool('R');
        Drag(0.05 * W, 0.08 * H, 0.30 * W, 0.32 * H);
        Tool('E');
        Drag(0.36 * W, 0.10 * H, 0.52 * W, 0.40 * H, ToolModifiers.Shift);
        Tool('L');
        Drag(0.05 * W, 0.62 * H, 0.30 * W, 0.50 * H, ToolModifiers.Shift);
        Tool('A');
        Drag(0.62 * W, 0.64 * H, 0.42 * W, 0.44 * H);
        Tool('P');
        var wave = Enumerable.Range(0, 48).Select(i => new PointD(0.05 * W + 0.30 * W * i / 47.0, 0.76 * H + 0.05 * H * Math.Sin(i / 47.0 * Math.PI * 4))).ToList();
        Stroke(wave);
        Tool('H');
        Drag(0.06 * W, 0.86 * H, 0.34 * W, 0.93 * H);
        Tool('T');
        Click(0.45 * W, 0.74 * H);
        Type("Shotgun ✓ ÆØÅ 漢字 \U0001F600");
        Require(Key(Avalonia.Input.Key.Enter, KeyModifiers.Shift), "Shift+Enter not handled while typing");
        Type("second line");
        Require(Key(Avalonia.Input.Key.Enter), "Enter did not commit the text");
        Tool('N');
        Click(0.76 * W, 0.10 * H);
        Click(0.84 * W, 0.10 * H);
        Click(0.92 * W, 0.10 * H);
        Tool('X');
        Drag(0.70 * W, 0.24 * H, 0.95 * W, 0.50 * H);
        var kinds = Doc.Annotations.GroupBy(a => a.Kind).ToDictionary(g => g.Key, g => g.Count());
        Log.Info("harness drew: " + string.Join(", ", kinds.Select(k => $"{k.Key} x{k.Value}")));
        foreach (var k in new[] { "rectangle", "ellipse", "line", "arrow", "pen", "highlighter", "text", "step", "pixelate" })
        {
            Require(kinds.ContainsKey(k), $"no {k} after drawing one of everything ({string.Join(", ", kinds.Keys)})");
        }
        return kinds;
    }
}
