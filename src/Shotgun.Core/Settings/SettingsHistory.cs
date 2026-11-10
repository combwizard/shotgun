using Shotgun.Core.Settings.Schema;

namespace Shotgun.Core.Settings;

/// <summary>The outcome of an undo or redo: the row to show and focus (<see cref="Key"/>), and the error when a gate
/// refused (the history then stays where it was).</summary>
public sealed record HistoryResult(bool Applied, SettingKey? Key, string? Error)
{
    public static HistoryResult Nothing { get; } = new(false, null, null);

    public static HistoryResult Busy { get; } = new(false, null, "another undo or redo is still running");
}

/// <summary>
/// Undo and redo for the Settings window (docs/SETTINGS.md 4.4): created with the window, dropped when it closes. UI
/// thread only. An entry is one setting: key, label, value before and after, and its value source; undo commits the
/// before value through that source, so through the same gates as any change.
/// <list type="bullet">
/// <item>Before applying, the source's current value must still be the entry's after value (before value, for redo).
/// If something else changed it meanwhile (the editor remembering its style, the pipeline taking a counter), the entry
/// is dropped and the next one is tried.</item>
/// <item>If the commit is refused (a gate: the old shortcut is now taken), the history does not move.</item>
/// <item>One operation at a time: while one is pending, <see cref="CanUndo"/> and <see cref="CanRedo"/> are false and
/// further calls return <see cref="HistoryResult.Busy"/>.</item>
/// <item>Coalescing: a record with the same key and the same non-null group as the newest entry extends it (one entry
/// per slider drag, one per typing session in a box); without a group, the same key within
/// <see cref="CoalesceWindow"/> of the newest entry's last change extends it. An entry whose value ends where it
/// started is removed.</item>
/// </list>
/// The window records only its own changes, never state keys (<see cref="SettingsSchema.StateKeys"/>) or window state.
/// </summary>
public sealed class SettingsHistory
{
    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _time;
    private readonly List<Entry> _undo = [];
    private readonly List<Entry> _redo = [];

    public SettingsHistory(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Raised when what can be undone or redone changed (enable the buttons, update their tooltips).</summary>
    public event Action? Changed;

    public bool IsBusy { get; private set; }

    public bool CanUndo => !IsBusy && _undo.Count > 0;

    public bool CanRedo => !IsBusy && _redo.Count > 0;

    public int UndoCount => _undo.Count;

    public int RedoCount => _redo.Count;

    /// <summary>The label of what Undo would change ("Undo Folder"); it may still be dropped as stale.</summary>
    public string? UndoLabel => _undo.Count > 0 ? _undo[^1].Label : null;

    public string? RedoLabel => _redo.Count > 0 ? _redo[^1].Label : null;

    /// <summary>
    /// Records a change made in the window, after it was committed. <paramref name="group"/>: one object per slider
    /// drag or per focus stay in a text box (null otherwise). Clears the redo list.
    /// </summary>
    public void Record<T>(SettingKey key, string label, IValueSource<T> source, T before, T after, object? group = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var eq = EqualityComparer<T>.Default;
        if (eq.Equals(before, after)) return;
        long now = _time.GetTimestamp();
        _redo.Clear();
        if (_undo.Count > 0 && _undo[^1] is Entry<T> top && top.Key == key && ReferenceEquals(top.Source, source)
            && (group != null ? ReferenceEquals(top.Group, group) : top.Group == null && _time.GetElapsedTime(top.LastChange, now) <= CoalesceWindow))
        {
            if (eq.Equals(top.Before, after)) _undo.RemoveAt(_undo.Count - 1); // back where it started
            else _undo[^1] = top with { After = after, LastChange = now };
        }
        else
        {
            _undo.Add(new Entry<T>(key, label, source, before, after, group, now));
        }
        Changed?.Invoke();
    }

    public ValueTask<HistoryResult> UndoAsync() => StepAsync(_undo, _redo, undo: true);

    public ValueTask<HistoryResult> RedoAsync() => StepAsync(_redo, _undo, undo: false);

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke();
    }

    private async ValueTask<HistoryResult> StepAsync(List<Entry> from, List<Entry> to, bool undo)
    {
        if (IsBusy) return HistoryResult.Busy;
        // Entries something else has changed since are dropped; the next one is the user's previous change.
        bool dropped = false;
        while (from.Count > 0 && !from[^1].IsCurrent(undo))
        {
            from.RemoveAt(from.Count - 1);
            dropped = true;
        }
        if (from.Count == 0)
        {
            if (dropped) Changed?.Invoke();
            return HistoryResult.Nothing;
        }
        var entry = from[^1];
        IsBusy = true;
        Changed?.Invoke();
        CommitResult result;
        try
        {
            result = await entry.ApplyAsync(undo);
        }
        catch (Exception ex)
        {
            result = CommitResult.Refused(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
        if (result.Applied)
        {
            from.RemoveAt(from.Count - 1);
            to.Add(entry);
        }
        Changed?.Invoke();
        return new HistoryResult(result.Applied, entry.Key, result.Applied ? null : result.Error ?? "refused");
    }

    private abstract record Entry(SettingKey Key, string Label, object? Group, long LastChange)
    {
        /// <summary>The source still holds the value this entry would move away from.</summary>
        public abstract bool IsCurrent(bool undo);

        public abstract ValueTask<CommitResult> ApplyAsync(bool undo);
    }

    private sealed record Entry<T>(SettingKey Key, string Label, IValueSource<T> Source, T Before, T After, object? Group, long LastChange)
        : Entry(Key, Label, Group, LastChange)
    {
        public override bool IsCurrent(bool undo) => EqualityComparer<T>.Default.Equals(Source.Current, undo ? After : Before);

        public override ValueTask<CommitResult> ApplyAsync(bool undo) => Source.CommitAsync(undo ? Before : After, ChangeOrigin.Undo);
    }
}
