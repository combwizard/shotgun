using System.Collections.Immutable;
using Shotgun.Core.Geometry;

namespace Shotgun.Core.Editor;

/// <summary>
/// One immutable version of the edited document: the annotations in z-order (first = bottom) and the crop (final
/// image bounds in capture pixels, applied on export). Undo keeps these snapshots; annotation lists share structure,
/// so a snapshot costs a few pointers.
/// </summary>
public sealed record DocumentState(ImmutableList<Annotation> Annotations, PxRect Crop)
{
    public static DocumentState Empty(PxSize imageSize) => new(ImmutableList<Annotation>.Empty, new PxRect(PxPoint.Origin, imageSize));

    public int IndexOf(long id)
    {
        for (int i = 0; i < Annotations.Count; i++)
        {
            if (Annotations[i].Id == id) return i;
        }
        return -1;
    }

    public Annotation? Find(long id)
    {
        int i = IndexOf(id);
        return i < 0 ? null : Annotations[i];
    }

    /// <summary>Adds on top (or replaces the annotation with the same id, keeping its z-order).</summary>
    public DocumentState Put(Annotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        int i = IndexOf(annotation.Id);
        return this with { Annotations = i < 0 ? Annotations.Add(annotation) : Annotations.SetItem(i, annotation) };
    }

    public DocumentState Remove(long id)
    {
        int i = IndexOf(id);
        return i < 0 ? this : this with { Annotations = Annotations.RemoveAt(i) };
    }

    public DocumentState WithCrop(PxRect crop) => crop == Crop ? this : this with { Crop = crop };

    /// <summary>True if this state has anything worth asking about before discarding (annotations or a crop).</summary>
    public bool HasEdits(PxSize imageSize) => !Annotations.IsEmpty || Crop != new PxRect(PxPoint.Origin, imageSize);
}

/// <summary>
/// Unlimited undo / redo over <see cref="DocumentState"/> snapshots (V1.md 1.4). Invariants (unit-tested):
/// undo after push restores the previous state exactly; redo after undo restores the pushed state; a push clears
/// the redo stack; pushing the current state is a no-op.
/// </summary>
public sealed class EditHistory
{
    private readonly Stack<(DocumentState State, string Label)> _undo = new();
    private readonly Stack<(DocumentState State, string Label)> _redo = new();

    public EditHistory(DocumentState initial)
    {
        ArgumentNullException.ThrowIfNull(initial);
        Current = initial;
    }

    public DocumentState Current { get; private set; }

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public int UndoDepth => _undo.Count;

    public int RedoDepth => _redo.Count;

    /// <summary>Label of the edit Undo would revert ("Rectangle", "Move", ...), or null.</summary>
    public string? UndoLabel => _undo.Count > 0 ? _undo.Peek().Label : null;

    public string? RedoLabel => _redo.Count > 0 ? _redo.Peek().Label : null;

    /// <summary>Raised after every change of <see cref="Current"/>.</summary>
    public event Action? Changed;

    /// <summary>Makes <paramref name="next"/> current; returns false (and records nothing) if it equals the current state.</summary>
    public bool Push(DocumentState next, string label)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (ReferenceEquals(next, Current) || (ReferenceEquals(next.Annotations, Current.Annotations) && next.Crop == Current.Crop)) return false;
        _undo.Push((Current, label));
        _redo.Clear();
        Current = next;
        Changed?.Invoke();
        return true;
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var (state, label) = _undo.Pop();
        _redo.Push((Current, label));
        Current = state;
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var (state, label) = _redo.Pop();
        _undo.Push((Current, label));
        Current = state;
        Changed?.Invoke();
        return true;
    }
}
