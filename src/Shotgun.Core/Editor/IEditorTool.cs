using Shotgun.Core.Geometry;

namespace Shotgun.Core.Editor;

/// <summary>
/// Pipeline seam 2 (V1.md 2.2): one tool in the editor's tool registry (Rectangle, Arrow, Text, ...). Tools are
/// UI-agnostic: they receive pointer gestures in image pixels and edit the document; the editor renders the
/// document through Shotgun.Rendering. Phase 1 registers no tools; phase 2 adds the V1.md 1.4 set and the
/// annotation model that <see cref="IEditorDocument"/> will expose.
/// </summary>
public interface IEditorTool
{
    /// <summary>Stable identifier, e.g. "rectangle".</summary>
    string Id { get; }

    /// <summary>Tooltip name, e.g. "Rectangle".</summary>
    string DisplayName { get; }

    /// <summary>Single-letter shortcut (upper case), e.g. 'R'.</summary>
    char Shortcut { get; }

    /// <summary>Starts a gesture at a pointer press; null if the tool ignores this press.</summary>
    IToolGesture? BeginGesture(IEditorDocument document, ToolPointer sample);
}

/// <summary>An in-progress gesture (a drag, a text entry). Only gestures may be drawn by the UI framework directly.</summary>
public interface IToolGesture
{
    void Update(ToolPointer sample);

    /// <summary>Commits the gesture to the document.</summary>
    void Complete(ToolPointer sample);

    void Cancel();
}

/// <summary>The document a tool edits. Phase 2 adds the annotation list and undo stack.</summary>
public interface IEditorDocument
{
    /// <summary>Image size in pixels (annotation coordinates are image pixels).</summary>
    PxSize ImageSize { get; }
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
public readonly record struct ToolPointer(double X, double Y, ToolModifiers Modifiers);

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
