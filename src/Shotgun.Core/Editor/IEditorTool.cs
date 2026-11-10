using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;

namespace Shotgun.Core.Editor;

/// <summary>Which style controls apply to a tool (the toolbar dims the others).</summary>
[Flags]
public enum ToolStyleUse
{
    None = 0,
    Color = 1,
    Stroke = 2,
    Both = Color | Stroke,
}

/// <summary>Pointer cursor a tool asks for; the UI maps it to its own cursors.</summary>
public enum ToolCursor
{
    Arrow,
    Crosshair,
    IBeam,
    Move,
    SizeNorthSouth,
    SizeWestEast,
    SizeNorthWestSouthEast,
    SizeNorthEastSouthWest,
}

/// <summary>
/// Pipeline seam 2 (V1.md 2.2): one tool in the editor's tool registry (Rectangle, Arrow, Text, ...). Tools are
/// UI-agnostic: they receive pointer gestures in image pixels through <see cref="IToolContext"/> and edit the
/// document by previewing and committing <see cref="DocumentState"/>s; the editor renders every state through
/// Shotgun.Rendering. Concrete tools live outside Core and are registered in the composition root.
/// </summary>
public interface IEditorTool
{
    /// <summary>Stable identifier, e.g. "rectangle".</summary>
    string Id { get; }

    /// <summary>Tooltip name, e.g. "Rectangle".</summary>
    string DisplayName { get; }

    /// <summary>Single-letter shortcut (upper case), e.g. 'R'.</summary>
    char Shortcut { get; }

    /// <summary>Segoe Fluent Icons glyph (one character) for the toolbar.</summary>
    string Glyph { get; }

    /// <summary>Rotation of <see cref="Glyph"/> in degrees (the line and arrow glyphs are tilted to read as tools).</summary>
    double GlyphRotation => 0;

    /// <summary>Optional short text drawn in a ring instead of <see cref="Glyph"/> (the step counter shows "1").</summary>
    string? Badge => null;

    /// <summary>Extra tooltip line, e.g. "Shift: square". Empty if none.</summary>
    string Hint { get; }

    ToolStyleUse StyleUse { get; }

    /// <summary>True for the crop tool: the editor shows the whole capture with the crop frame and its handles.</summary>
    bool ShowsCropFrame => false;

    /// <summary>Cursor while hovering at <paramref name="p"/> (no button pressed).</summary>
    ToolCursor CursorAt(IToolContext context, PointD p);

    /// <summary>Starts a gesture at a pointer press; null if the press needs no drag (or was handled already).</summary>
    IToolGesture? BeginGesture(IToolContext context, ToolPointer sample);
}

/// <summary>An in-progress drag. It previews through <see cref="IToolContext.Preview"/> and commits on completion.</summary>
public interface IToolGesture
{
    void Update(ToolPointer sample);

    /// <summary>Pointer released: commits (or discards a no-op).</summary>
    void Complete(ToolPointer sample);

    /// <summary>Esc, tool switch, window closing, lost pointer capture: discards the preview.</summary>
    void Cancel();

    /// <summary>
    /// A colour or stroke pick while the gesture is in progress: apply <paramref name="restyle"/> to the annotation
    /// being drawn, moved or resized and preview it; the commit at the end then carries the new style (one undo step).
    /// The function already restricts the change to the style fields the kind uses.
    /// </summary>
    void Restyle(Func<Annotation, Annotation> restyle) { }
}

/// <summary>What a tool can see and do. Implemented by <see cref="EditorController"/>.</summary>
public interface IToolContext
{
    /// <summary>The committed document.</summary>
    DocumentState Document { get; }

    PxSize ImageSize { get; }

    /// <summary>DPI scale of the capture's monitor (annotation sizes are multiplied by it).</summary>
    double UnitScale { get; }

    /// <summary>Image pixels per device-independent pixel at the current zoom (hit tolerances are in DIPs).</summary>
    double ImagePxPerDip { get; }

    /// <summary>Click tolerance in image pixels.</summary>
    double HitTolerance { get; }

    /// <summary>Handle grab radius in image pixels.</summary>
    double HandleRadius { get; }

    /// <summary>What hit tests need: the tolerance, the unit scale, text layout and the selection (outline shapes are
    /// hit inside only when selected).</summary>
    HitContext HitContext { get; }

    /// <summary>Style for new annotations (colour already resolved).</summary>
    AnnotationStyle Style { get; }

    ITextMeasurer Text { get; }

    /// <summary>Selected annotation id, or null.</summary>
    long? Selection { get; set; }

    long NewId();

    /// <summary>Shows a provisional state (rendered by the real renderer, so committing it changes nothing on screen); null = the committed state.</summary>
    void Preview(DocumentState? state);

    /// <summary>Makes a state current as one undo step.</summary>
    void Commit(DocumentState state, string label);

    /// <summary>Starts editing text: an existing annotation, or a new one at <paramref name="origin"/> (top-left of line 1).</summary>
    void BeginTextEdit(TextAnnotation? existing, PointD origin, PointD? caretAt = null);

    /// <summary>
    /// If <paramref name="sample"/> is on a handle of the selected annotation, a resize gesture for it; else null.
    /// Drawing tools pass <paramref name="drawing"/> = true: the tail of a line or arrow is then not grabbed, because
    /// that is exactly where the next arrow from the same point starts.
    /// </summary>
    IToolGesture? TryBeginHandleGesture(ToolPointer sample, bool drawing = false);

    /// <summary>A gesture that drags <paramref name="annotation"/> (selects it).</summary>
    IToolGesture BeginMoveGesture(Annotation annotation, ToolPointer sample);

    /// <summary>Cursor for a handle of the selected annotation under <paramref name="p"/>, or null (same rule as <see cref="TryBeginHandleGesture"/>).</summary>
    ToolCursor? HandleCursorAt(PointD p, bool drawing = false);
}

[Flags]
public enum ToolModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
}

/// <summary>A pointer sample in image-pixel coordinates (fractional: the view may be scaled).</summary>
public readonly record struct ToolPointer(double X, double Y, ToolModifiers Modifiers, int ClickCount = 1)
{
    public PointD Point => new(X, Y);

    public bool Shift => Modifiers.HasFlag(ToolModifiers.Shift);
}

/// <summary>Ordered set of editor tools, looked up by id or shortcut. Filled once in the composition root.</summary>
public sealed class EditorToolRegistry
{
    private readonly List<IEditorTool> _tools = [];

    public IReadOnlyList<IEditorTool> Tools => _tools;

    public void Register(IEditorTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        if (_tools.Any(t => t.Id == tool.Id)) throw new ArgumentException($"tool id '{tool.Id}' already registered", nameof(tool));
        if (_tools.Any(t => char.ToUpperInvariant(t.Shortcut) == char.ToUpperInvariant(tool.Shortcut)))
            throw new ArgumentException($"shortcut '{tool.Shortcut}' already used", nameof(tool));
        _tools.Add(tool);
    }

    public IEditorTool? ById(string id) => _tools.FirstOrDefault(t => t.Id == id);

    public IEditorTool? ByShortcut(char key) => _tools.FirstOrDefault(t => char.ToUpperInvariant(t.Shortcut) == char.ToUpperInvariant(key));
}
