using Shotgun.Core.Diagnostics;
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
/// <item>A change recorded while an undo or redo is pending (the window disables its rows meanwhile, but the history
/// does not rely on it) is a new change like any other: it never coalesces into an entry, and it clears the redo list.
/// When the pending step then lands, its entry leaves the list it came from (found by identity, wherever it is now); an
/// applied redo goes back on the undo list below the changes recorded meanwhile, an applied undo does not go on the
/// redo list (the newer change cleared it). A <see cref="Clear"/> meanwhile drops it.</item>
/// <item>Coalescing: a record with the same key and the same non-null group as the newest entry extends it (one entry
/// per slider drag, one per typing session in a box); without a group, the same key within
/// <see cref="CoalesceWindow"/> of the newest entry's last change extends it, as long as that entry is not older than
/// <see cref="CoalesceMaxSpan"/> (a long run of quick clicks still leaves a step every few seconds). An entry whose value
/// ends where it started is removed.</item>
/// </list>
/// The window records only its own changes, never state keys (<see cref="SettingsSchema.StateKeys"/>) or window state.
/// </summary>
public sealed class SettingsHistory
{
    /// <summary>Without a group, the same key again within this time of the newest entry's last change extends it.</summary>
    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromSeconds(1);

    /// <summary>Without a group, an entry stops taking more changes this long after its first one.</summary>
    public static readonly TimeSpan CoalesceMaxSpan = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time;
    private readonly List<Entry> _undo = [];
    private readonly List<Entry> _redo = [];
    private long _records;
    private long _clears;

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
        _records++;
        _redo.Clear();
        // While a step is pending its entry may be the newest one: a change then never extends an entry.
        if (!IsBusy && _undo.Count > 0 && _undo[^1] is Entry<T> top && top.Key == key && ReferenceEquals(top.Source, source) && Extends(top, group, now))
        {
            if (eq.Equals(top.Before, after)) _undo.RemoveAt(_undo.Count - 1); // back where it started
            else _undo[^1] = top with { After = after, LastChange = now };
        }
        else
        {
            _undo.Add(new Entry<T>(key, label, source, before, after, group, now, now));
        }
        Raise();
    }

    public ValueTask<HistoryResult> UndoAsync() => StepAsync(undo: true);

    public ValueTask<HistoryResult> RedoAsync() => StepAsync(undo: false);

    public void Clear()
    {
        _clears++;
        _undo.Clear();
        _redo.Clear();
        Raise();
    }

    private bool Extends(Entry top, object? group, long now) =>
        group != null
            ? ReferenceEquals(top.Group, group)
            : top.Group == null && _time.GetElapsedTime(top.LastChange, now) <= CoalesceWindow && _time.GetElapsedTime(top.FirstChange, now) <= CoalesceMaxSpan;

    private async ValueTask<HistoryResult> StepAsync(bool undo)
    {
        if (IsBusy) return HistoryResult.Busy;
        var from = undo ? _undo : _redo;
        // Entries something else has changed since are dropped; the next one is the user's previous change.
        bool dropped = false;
        while (from.Count > 0 && !from[^1].IsCurrent(undo))
        {
            from.RemoveAt(from.Count - 1);
            dropped = true;
        }
        if (from.Count == 0)
        {
            if (dropped) Raise();
            return HistoryResult.Nothing;
        }
        var entry = from[^1];
        long records = _records, clears = _clears;
        int undoCount = _undo.Count;
        IsBusy = true;
        Raise();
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
            // Whatever happened during the await: the entry leaves the list it is still in, found by identity.
            RemoveByIdentity(from, entry);
            // After a Clear meanwhile (the window dropped its history) the entry goes nowhere.
            if (_clears == clears)
            {
                // Redone: undoable again, below any change recorded meanwhile (they came after it). Undone: redoable,
                // unless a change was recorded meanwhile (it cleared the redo list).
                if (!undo) _undo.Insert(Math.Min(undoCount, _undo.Count), entry);
                else if (_records == records) _redo.Add(entry);
            }
        }
        Raise();
        return new HistoryResult(result.Applied, entry.Key, result.Applied ? null : result.Error ?? "refused");
    }

    private static void RemoveByIdentity(List<Entry> list, Entry entry)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(list[i], entry))
            {
                list.RemoveAt(i);
                return;
            }
        }
    }

    private void Raise() => SafeInvoke.Each(Changed, "settings history: Changed");

    private abstract record Entry(SettingKey Key, string Label, object? Group, long FirstChange, long LastChange)
    {
        /// <summary>The source still holds the value this entry would move away from.</summary>
        public abstract bool IsCurrent(bool undo);

        public abstract ValueTask<CommitResult> ApplyAsync(bool undo);
    }

    private sealed record Entry<T>(SettingKey Key, string Label, IValueSource<T> Source, T Before, T After, object? Group, long FirstChange, long LastChange)
        : Entry(Key, Label, Group, FirstChange, LastChange)
    {
        public override bool IsCurrent(bool undo) => EqualityComparer<T>.Default.Equals(Source.Current, undo ? After : Before);

        public override ValueTask<CommitResult> ApplyAsync(bool undo) => Source.CommitAsync(undo ? Before : After, ChangeOrigin.Undo);
    }
}
