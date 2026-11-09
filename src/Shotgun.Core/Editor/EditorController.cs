using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Settings;

namespace Shotgun.Core.Editor;

/// <summary>Non-character keys the editor routes to the controller (the UI maps its own key codes to these).</summary>
public enum EditorKey
{
    Enter,
    Escape,
    Backspace,
    Delete,
    Left,
    Right,
    Up,
    Down,
    Home,
    End,
}

/// <summary>
/// The editor's behaviour without any UI: the active tool, the current style, the selection, text editing and
/// undo / redo over an <see cref="EditorSession"/>. The window converts pointer and key events into calls on this
/// class (so do the in-process tests), draws <see cref="EditorSession.Canvas"/> where <see cref="CanvasChanged"/>
/// says, and draws the chrome (selection handles, crop frame, caret) from the state exposed here.
/// </summary>
public sealed class EditorController : IToolContext
{
    private readonly Func<Argb> _accent;
    private DocumentState? _preview;
    private IToolGesture? _drag;
    private long _nextId = 1;
    private long? _selection;
    private ToolCursor _cursor = ToolCursor.Arrow;

    public EditorController(EditorSession session, EditorToolRegistry tools, ITextMeasurer text, Func<Argb> accent, string colorKey, StrokeSize stroke)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(accent);
        if (tools.Tools.Count == 0) throw new ArgumentException("no tools registered", nameof(tools));
        Session = session;
        Tools = tools;
        Text = text;
        _accent = accent;
        ColorKey = EditorPalette.Normalize(colorKey);
        Stroke = Enum.IsDefined(stroke) ? stroke : StrokeSize.Medium;
        ActiveTool = tools.Tools[0];
    }

    public EditorSession Session { get; }

    public EditorToolRegistry Tools { get; }

    public IEditorTool ActiveTool { get; private set; }

    /// <summary>Palette key of the current colour ("accent" or "#RRGGBB").</summary>
    public string ColorKey { get; private set; }

    public StrokeSize Stroke { get; private set; }

    /// <summary>The text being typed, if any.</summary>
    public TextEditSession? TextEdit { get; private set; }

    public bool IsDragging => _drag != null;

    /// <summary>What the canvas shows: a preview while a gesture or text edit is in progress, else the document.</summary>
    public DocumentState Displayed => _preview ?? Document;

    public ToolCursor Cursor => _cursor;

    /// <summary>The canvas changed in these rectangles (capture pixels).</summary>
    public event Action<IReadOnlyList<PxRect>>? CanvasChanged;

    /// <summary>Selection, caret, crop frame or the shown state changed: redraw the chrome.</summary>
    public event Action? ChromeChanged;

    /// <summary>Tool, style or undo / redo availability changed: update the toolbar.</summary>
    public event Action? StateChanged;

    /// <summary>The user picked a colour or stroke size (persist it).</summary>
    public event Action<string, StrokeSize>? StyleChanged;

    /// <summary>A text edit started or ended (focus / IME handling).</summary>
    public event Action<bool>? TextEditChanged;

    public event Action<ToolCursor>? CursorChanged;

    // ------------------------------------------------------------------ IToolContext

    public DocumentState Document => Session.Document;

    public PxSize ImageSize => Session.ImageSize;

    public double UnitScale => Session.UnitScale;

    /// <summary>Set by the view: image pixels per DIP at the current zoom and DPI.</summary>
    public double ImagePxPerDip { get; set; } = 1;

    public double HitTolerance => 4 * ImagePxPerDip;

    public double HandleRadius => 8 * ImagePxPerDip;

    public AnnotationStyle Style => new(EditorPalette.Resolve(ColorKey, _accent()), Stroke);

    public ITextMeasurer Text { get; }

    public long? Selection
    {
        get => _selection;
        set
        {
            if (_selection == value) return;
            _selection = value;
            ChromeChanged?.Invoke();
            StateChanged?.Invoke(); // the toolbar shows whether the palette applies to something
        }
    }

    public long NewId() => _nextId++;

    public void Preview(DocumentState? state)
    {
        _preview = state;
        Refresh();
    }

    public void Commit(DocumentState state, string label)
    {
        ArgumentNullException.ThrowIfNull(state);
        _preview = null;
        bool changed = Session.History.Push(state, label);
        Refresh();
        if (changed) StateChanged?.Invoke();
    }

    public void BeginTextEdit(TextAnnotation? existing, PointD origin, PointD? caretAt = null)
    {
        CommitTextEdit();
        var te = new TextEditSession(existing?.Id ?? NewId(), existing?.Origin ?? origin, existing?.Style ?? Style, existing);
        if (caretAt is { } c && existing != null) te.PlaceCaret(c - te.Origin, Text.Measure(te.Text, te.Style.Size, UnitScale));
        TextEdit = te;
        _selection = null;
        UpdateTextPreview();
        TextEditChanged?.Invoke(true);
        StateChanged?.Invoke();
    }

    public IToolGesture? TryBeginHandleGesture(ToolPointer sample, bool drawing = false)
    {
        var (a, handle) = HandleUnder(sample.Point, drawing);
        return a == null ? null : new ResizeGesture(this, a, handle);
    }

    private (Annotation? Annotation, HandleKind Handle) HandleUnder(PointD p, bool drawing)
    {
        if (_selection is not { } id || Displayed.Find(id) is not { } a) return (null, HandleKind.None);
        if (drawing && a is PenAnnotation) return (null, HandleKind.None); // the next stroke often starts at a box corner
        var handles = AnnotationGeometry.Handles(a, UnitScale, Text);
        if (drawing) handles = handles.Where(h => h.Kind != HandleKind.Tail).ToList();
        var handle = AnnotationGeometry.HandleAt(handles, p, HandleRadius);
        return handle == HandleKind.None ? (null, HandleKind.None) : (a, handle);
    }

    public IToolGesture BeginMoveGesture(Annotation annotation, ToolPointer sample)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        Selection = annotation.Id;
        return new MoveGesture(this, annotation, sample.Point);
    }

    public ToolCursor? HandleCursorAt(PointD p, bool drawing = false)
    {
        var (a, handle) = HandleUnder(p, drawing);
        if (a == null) return null;
        return handle switch
        {
            HandleKind.None => null,
            HandleKind.North or HandleKind.South => ToolCursor.SizeNorthSouth,
            HandleKind.East or HandleKind.West => ToolCursor.SizeWestEast,
            HandleKind.NorthWest or HandleKind.SouthEast => ToolCursor.SizeNorthWestSouthEast,
            HandleKind.NorthEast or HandleKind.SouthWest => ToolCursor.SizeNorthEastSouthWest,
            _ => ToolCursor.Move,
        };
    }

    // ------------------------------------------------------------------ input

    public bool SelectTool(string id) => Tools.ById(id) is { } t && SelectTool(t);

    public bool SelectTool(IEditorTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        EndInteraction();
        if (ReferenceEquals(tool, ActiveTool)) return true;
        ActiveTool = tool;
        // The selection belongs to the tool that made it; only Select (no style of its own) keeps it.
        if (tool.StyleUse != ToolStyleUse.None || tool.ShowsCropFrame) _selection = null;
        SetCursor(tool.CursorAt(this, new PointD(-1e9, -1e9)));
        ChromeChanged?.Invoke();
        StateChanged?.Invoke();
        return true;
    }

    public void PointerDown(ToolPointer p)
    {
        if (_drag != null) return;
        if (TextEdit is { } te)
        {
            var layout = Text.Measure(te.DisplayText, te.Style.Size, UnitScale);
            var box = new RectD(te.Origin.X, te.Origin.Y, Math.Max(layout.Width, 1), layout.Height).Inflate(HitTolerance);
            if (box.Contains(p.Point))
            {
                te.PlaceCaret(p.Point - te.Origin, layout);
                UpdateTextPreview();
                return;
            }
            CommitTextEdit();
        }
        _drag = ActiveTool.BeginGesture(this, p);
        ChromeChanged?.Invoke();
    }

    public void PointerMove(ToolPointer p)
    {
        if (_drag != null)
        {
            _drag.Update(p);
            return;
        }
        if (TextEdit is { } te)
        {
            var layout = Text.Measure(te.DisplayText, te.Style.Size, UnitScale);
            if (new RectD(te.Origin.X, te.Origin.Y, Math.Max(layout.Width, 1), layout.Height).Inflate(HitTolerance).Contains(p.Point))
            {
                SetCursor(ToolCursor.IBeam);
                return;
            }
        }
        SetCursor(ActiveTool.CursorAt(this, p.Point));
    }

    public void PointerUp(ToolPointer p)
    {
        var g = _drag;
        if (g == null) return;
        _drag = null;
        g.Complete(p);
        ChromeChanged?.Invoke();
        StateChanged?.Invoke();
    }

    /// <summary>Editing keys. Returns false for keys the window should handle (Esc to close, Enter for Done, ...).</summary>
    public bool KeyDown(EditorKey key, ToolModifiers modifiers)
    {
        bool shift = modifiers.HasFlag(ToolModifiers.Shift), ctrl = modifiers.HasFlag(ToolModifiers.Control);
        if (TextEdit is { } te)
        {
            switch (key)
            {
                case EditorKey.Enter when shift:
                    te.NewLine();
                    break;
                case EditorKey.Enter:
                case EditorKey.Escape:
                    CommitTextEdit();
                    return true;
                case EditorKey.Backspace:
                    te.Backspace(ctrl);
                    break;
                case EditorKey.Delete:
                    te.Delete(ctrl);
                    break;
                case EditorKey.Left:
                    te.MoveLeft(ctrl);
                    break;
                case EditorKey.Right:
                    te.MoveRight(ctrl);
                    break;
                case EditorKey.Home:
                    te.Home();
                    break;
                case EditorKey.End:
                    te.End();
                    break;
                case EditorKey.Up:
                case EditorKey.Down:
                    te.MoveVertical(key == EditorKey.Up ? -1 : 1, Text.Measure(te.Text, te.Style.Size, UnitScale));
                    break;
                default:
                    return false;
            }
            UpdateTextPreview();
            return true;
        }
        if (_drag != null)
        {
            if (key != EditorKey.Escape) return true; // keys are ignored mid-drag
            var g = _drag;
            _drag = null;
            g.Cancel();
            ChromeChanged?.Invoke();
            return true;
        }
        switch (key)
        {
            case EditorKey.Delete or EditorKey.Backspace when _selection != null:
                return DeleteSelection();
            case EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down when _selection is { } id && Document.Find(id) is { } a:
                int step = shift ? 10 : 1;
                var (dx, dy) = key switch
                {
                    EditorKey.Left => (-step, 0),
                    EditorKey.Right => (step, 0),
                    EditorKey.Up => (0, -step),
                    _ => (0, step),
                };
                Commit(Document.Put(a.Translate(dx, dy)), "Move");
                return true;
            default:
                return false;
        }
    }

    /// <summary>Typed text (WM_CHAR / committed IME text). Ignored unless a text edit is active.</summary>
    public bool TextInput(string text)
    {
        if (TextEdit is not { } te || string.IsNullOrEmpty(text)) return false;
        te.Insert(text);
        UpdateTextPreview();
        return true;
    }

    /// <summary>IME composition (preedit); null or "" clears it.</summary>
    public void SetPreedit(string? text, int? cursor)
    {
        if (TextEdit is not { } te) return;
        te.SetPreedit(text, cursor);
        UpdateTextPreview();
    }

    public bool DeleteSelection()
    {
        if (_selection is not { } id || Document.Find(id) is not { } a) return false;
        _selection = null;
        Commit(Document.Remove(a.Id), "Delete");
        return true;
    }

    /// <summary>Ctrl+Z. While typing it discards the uncommitted text (the undo of the typing).</summary>
    public bool Undo()
    {
        CancelDrag();
        if (TextEdit != null)
        {
            CancelTextEdit();
            return true;
        }
        if (!Session.History.Undo()) return false;
        AfterHistoryMove();
        return true;
    }

    public bool Redo()
    {
        CancelDrag();
        CommitTextEdit();
        if (!Session.History.Redo()) return false;
        AfterHistoryMove();
        return true;
    }

    public bool CanUndo => TextEdit != null || Session.History.CanUndo;

    public bool CanRedo => TextEdit == null && Session.History.CanRedo;

    /// <summary>True when closing would lose something (annotations, a crop, or text being typed).</summary>
    public bool HasEdits => Document.HasEdits(ImageSize) || (TextEdit is { } te && te.DisplayText.Trim().Length > 0);

    /// <summary>Picks a palette colour; restyles the selection or the text being typed.</summary>
    public void SetColor(string key)
    {
        ColorKey = EditorPalette.Normalize(key);
        var color = EditorPalette.Resolve(ColorKey, _accent());
        Restyle(s => s with { Color = color }, "Colour");
        StyleChanged?.Invoke(ColorKey, Stroke);
        StateChanged?.Invoke();
    }

    /// <summary>Picks a stroke size; restyles the selection or the text being typed.</summary>
    public void SetStroke(StrokeSize size)
    {
        if (!Enum.IsDefined(size)) return;
        Stroke = size;
        Restyle(s => s with { Size = size }, "Stroke size");
        StyleChanged?.Invoke(ColorKey, Stroke);
        StateChanged?.Invoke();
    }

    /// <summary>Ends whatever is in progress before an export or a close: commits the text being typed, cancels a drag.</summary>
    public void EndInteraction()
    {
        CancelDrag();
        CommitTextEdit();
    }

    /// <summary>Clears the selection (it is drawn as chrome over the image).</summary>
    public void ClearSelection() => Selection = null;

    // ------------------------------------------------------------------ internals

    private void Restyle(Func<AnnotationStyle, AnnotationStyle> change, string label)
    {
        if (TextEdit is { } te)
        {
            te.Style = change(te.Style);
            UpdateTextPreview();
            return;
        }
        if (_selection is { } id && Document.Find(id) is { } a)
        {
            var s = change(a.Style);
            if (s != a.Style) Commit(Document.Put(a with { Style = s }), label);
        }
    }

    private void CancelDrag()
    {
        var g = _drag;
        if (g == null) return;
        _drag = null;
        g.Cancel();
    }

    private void AfterHistoryMove()
    {
        _preview = null;
        if (_selection is { } id && Document.Find(id) == null) _selection = null;
        Refresh();
        StateChanged?.Invoke();
    }

    private void UpdateTextPreview()
    {
        if (TextEdit is not { } te) return;
        Preview(Document.Put(te.ToAnnotation()));
    }

    private void CommitTextEdit()
    {
        if (TextEdit is not { } te) return;
        TextEdit = null;
        var text = te.Text;
        if (text.Trim().Length == 0)
        {
            if (te.Original != null) Commit(Document.Remove(te.Id), "Delete text");
            else Preview(null);
        }
        else
        {
            var a = new TextAnnotation(te.Id, te.Style, te.Origin, text);
            if (te.Original != null && te.Original == a) Preview(null);
            else Commit(Document.Put(a), te.Original == null ? "Text" : "Edit text");
            _selection = te.Id;
        }
        TextEditChanged?.Invoke(false);
        ChromeChanged?.Invoke();
        StateChanged?.Invoke();
    }

    private void CancelTextEdit()
    {
        if (TextEdit == null) return;
        TextEdit = null;
        Preview(null);
        TextEditChanged?.Invoke(false);
        StateChanged?.Invoke();
    }

    private void Refresh()
    {
        var dirty = Session.ShowState(Displayed);
        if (dirty.Count > 0) CanvasChanged?.Invoke(dirty);
        ChromeChanged?.Invoke();
    }

    private void SetCursor(ToolCursor c)
    {
        if (c == _cursor) return;
        _cursor = c;
        CursorChanged?.Invoke(c);
    }

    // ------------------------------------------------------------------ generic gestures (any tool)

    /// <summary>Drags an annotation by whole pixels (Shift: along one axis only).</summary>
    private sealed class MoveGesture(EditorController c, Annotation original, PointD start) : IToolGesture
    {
        private bool _moved;
        private (int Dx, int Dy) _last;

        public void Update(ToolPointer p)
        {
            var d = p.Point - start;
            if (!_moved && d.Length < 3 * c.ImagePxPerDip) return;
            _moved = true;
            if (p.Shift)
            {
                if (Math.Abs(d.X) >= Math.Abs(d.Y)) d = new PointD(d.X, 0);
                else d = new PointD(0, d.Y);
            }
            var delta = ((int)Math.Round(d.X), (int)Math.Round(d.Y));
            if (delta == _last) return;
            _last = delta;
            c.Preview(c.Document.Put(original.Translate(delta.Item1, delta.Item2)));
        }

        public void Complete(ToolPointer p)
        {
            Update(p);
            if (_moved && _last != (0, 0)) c.Commit(c.Document.Put(original.Translate(_last.Dx, _last.Dy)), "Move");
            else c.Preview(null);
        }

        public void Cancel() => c.Preview(null);
    }

    /// <summary>Drags one handle of the selected annotation (Shift: square / 45 degrees).</summary>
    private sealed class ResizeGesture(EditorController c, Annotation original, HandleKind handle) : IToolGesture
    {
        private Annotation? _current;

        public void Update(ToolPointer p)
        {
            var a = AnnotationGeometry.Resize(original, handle, p.Point, p.Shift, c.UnitScale, c.Text);
            if (a == _current) return;
            _current = a;
            c.Preview(c.Document.Put(a));
        }

        public void Complete(ToolPointer p)
        {
            Update(p);
            if (_current != null && _current != original) c.Commit(c.Document.Put(_current), "Resize");
            else c.Preview(null);
        }

        public void Cancel() => c.Preview(null);
    }
}
