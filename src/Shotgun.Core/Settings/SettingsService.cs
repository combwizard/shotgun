using System.Diagnostics;
using Shotgun.Core.Diagnostics;

namespace Shotgun.Core.Settings;

/// <summary>Who made a change (docs/SETTINGS.md 3.2). Reactors and the history may treat origins differently.</summary>
public enum ChangeOrigin
{
    /// <summary>settings.json was read.</summary>
    Load,

    /// <summary>A row of the main window.</summary>
    Ui,

    /// <summary>Undo or redo in the main window.</summary>
    Undo,

    /// <summary>The editor remembering the last colour and stroke picked.</summary>
    Editor,

    /// <summary>The capture pipeline (the file name counter).</summary>
    Pipeline,

    /// <summary>
    /// The stored copy of a value that lives outside the app (launch at sign-in: the Run key) was brought in line with
    /// it. Not a user change, and nothing outside is written for it; a reactor that skips <see cref="Load"/> still sees
    /// it.
    /// </summary>
    Sync,

    /// <summary>A self-test.</summary>
    Harness,
}

/// <summary>One committed change: the settings before and after it, what it was (for the log) and who made it.</summary>
public sealed record SettingsChange(AppSettings Before, AppSettings After, string What, ChangeOrigin Origin);

/// <summary>
/// The outcome of an update. <see cref="Applied"/> is true when the settings now hold the requested change (also when
/// they already did). False with <see cref="Error"/> when a gate refused it: nothing changed.
/// </summary>
public sealed record CommitResult(bool Applied, string? Error = null)
{
    public static CommitResult Ok { get; } = new(true);

    public static CommitResult Refused(string error) => new(false, error);
}

/// <summary>
/// Vetoes a change that can fail outside the app (registering a hotkey, writing the Run key) before it is committed
/// (docs/SETTINGS.md 3.3). Gates are implemented in the App and added in the composition root.
/// </summary>
public interface ISettingGate
{
    /// <summary>Whether this change concerns the gate (e.g. the hotkey differs). Cheap and pure.</summary>
    bool Applies(AppSettings before, AppSettings after);

    /// <summary>
    /// Carries out the outside part of the change. Refuse with <see cref="CommitResult.Refused"/> and leave the outside
    /// state as it was. Called again with the arguments swapped to undo it when a later gate refuses the same change.
    /// </summary>
    ValueTask<CommitResult> TryApplyAsync(AppSettings before, AppSettings after);
}

/// <summary>
/// The one door to the settings (docs/SETTINGS.md 3.2): the current value, updates, gates, the coalescing
/// single-writer save loop and flush on quit. Every writer (the Settings window, undo, reset, deep links, the editor,
/// the pipeline, the harness) goes through it. <see cref="Changed"/> is raised on the caller's thread, after the
/// change, so reactors (the theme, the spool's timeout) compare <see cref="SettingsChange.Before"/> and
/// <see cref="SettingsChange.After"/> instead of being special cases inside the update. Each subscriber is called on
/// its own: one that throws is logged and cannot stop the others, nor make a committed change look refused.
/// </summary>
public sealed class SettingsService : IDisposable
{
    private readonly object _stateLock = new();

    // Orders every UpdateAsync. Never disposed: a gate that answers after Quit stopped waiting still releases it.
    private readonly SemaphoreSlim _ordered = new(1, 1);
    private readonly object _saveLock = new();
    private readonly object _flightLock = new();
    private volatile AppSettings _current = new();
    private volatile ISettingGate[] _gates = [];
    private bool _savePending;
    private bool _saveRunning;
    private bool _closed;
    private Task _saveTask = Task.CompletedTask;
    private bool _loggedSavingOff;
    private int _gatesPending;
    private int _inFlight;
    private TaskCompletionSource? _drained;
    private string? _lastSaveError;

    public SettingsService(SettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        Store = store;
    }

    public SettingsStore Store { get; }

    public AppSettings Current => _current;

    /// <summary>Raised on the caller's thread after every committed change.</summary>
    public event Action<SettingsChange>? Changed;

    /// <summary>
    /// A gated update is running (docs/SETTINGS.md 3.3): from the call of <see cref="UpdateAsync"/> that needs a gate
    /// until its gates have answered. The Settings window disables Undo, Redo and the row that started it meanwhile.
    /// </summary>
    public bool IsGatePending => Volatile.Read(ref _gatesPending) > 0;

    /// <summary>Raised when <see cref="IsGatePending"/> changes, on the thread of the gated update (the caller's, or
    /// the thread its await resumed on).</summary>
    public event Action? GatePendingChanged;

    /// <summary>
    /// Why changes are not saved this session (the file is from a newer version, or could not be read), or null when
    /// they are. Changes still apply in memory.
    /// </summary>
    public string? SavingDisabledReason { get; private set; }

    /// <summary>
    /// Why the last write of settings.json failed (also a migrated file that could not be written back at start-up), or
    /// null when the last write worked. A later successful write clears it.
    /// </summary>
    public string? LastSaveError => Volatile.Read(ref _lastSaveError);

    /// <summary>Raised when <see cref="LastSaveError"/> changes, on the thread that wrote (the save worker, or the
    /// thread of <see cref="Load"/>): subscribers marshal to their own.</summary>
    public event Action? SaveStatusChanged;

    /// <summary>--selftest-faults: every settings write takes this long first (to prove Quit waits for the last one).</summary>
    public TimeSpan InjectedWriteDelay { get; set; }

    /// <summary>
    /// Reads the file (<see cref="SettingsStore.Load"/>) and makes it current. A file from a newer version, or one that
    /// could not be read, turns saving off for the session. Raises <see cref="Changed"/> with
    /// <see cref="ChangeOrigin.Load"/> if the value changed.
    /// </summary>
    public SettingsLoadResult Load()
    {
        var result = Store.Load();
        SavingDisabledReason = result switch
        {
            { IsFromNewerVersion: true, UnreadableVersion: { } raw } =>
                $"settings.json says version {raw}, which this Shotgun cannot read",
            { IsFromNewerVersion: true } =>
                $"settings.json is from a newer version of Shotgun (format {result.FileVersion}, this one reads {AppSettings.CurrentVersion})",
            { Status: SettingsLoadStatus.Unreadable } =>
                $"settings.json could not be read ({(result.Issues.Count > 0 ? result.Issues[0] : "unknown error")})",
            _ => null,
        };
        if (result.RewriteError != null) SetSaveError(result.RewriteError);
        AppSettings before;
        lock (_stateLock)
        {
            before = _current;
            _current = result.Settings;
        }
        if (before != result.Settings) SafeInvoke.Each(Changed, new SettingsChange(before, result.Settings, "load", ChangeOrigin.Load), "settings: Changed");
        return result;
    }

    /// <summary>Adds a gate; changes it applies to must then go through <see cref="UpdateAsync"/>.</summary>
    public void AddGate(ISettingGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_stateLock) _gates = [.. _gates, gate];
    }

    /// <summary>
    /// Applies <paramref name="change"/> to the current settings now and queues a save. A change that leaves the
    /// settings equal is no change (nothing raised, nothing written). Gates do not run here: a change a gate applies to
    /// throws <see cref="InvalidOperationException"/> (use <see cref="UpdateAsync"/>), so a gate cannot be skipped.
    /// </summary>
    public CommitResult Update(Func<AppSettings, AppSettings> change, string what, ChangeOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(change);
        return Commit(change, what, origin, gatesCleared: false)
            ?? throw new InvalidOperationException($"settings: '{what}' needs a gate; change it with UpdateAsync");
    }

    /// <summary>
    /// Like <see cref="Update"/>, but first runs every gate that applies. Every call is ordered: one made while another
    /// is still waiting for its gate runs after it and sees its result (a request to set the hotkey back is not
    /// "already done" because the pending one has not landed yet). With nothing pending and no gate that applies, it
    /// completes at once. If a gate refuses, <see cref="Current"/> and the file are untouched and its error is returned
    /// (gates that had already applied are undone). After the gates, <paramref name="change"/> is applied again to the
    /// then-current settings, so a change made meanwhile with <see cref="Update"/> (the counter, the editor's style) is
    /// not lost.
    /// </summary>
    public async ValueTask<CommitResult> UpdateAsync(Func<AppSettings, AppSettings> change, string what, ChangeOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(change);
        // Only for the pending flag (the window's hint): whether a gate will run is decided again, in order, below.
        var now = _current;
        bool announce = AnyGateApplies(now, change(now));
        EnterFlight();
        if (announce && Interlocked.Increment(ref _gatesPending) == 1) SafeInvoke.Each(GatePendingChanged, "settings: GatePendingChanged");
        try
        {
            await _ordered.WaitAsync();
            try
            {
                return await RunOrderedAsync(change, what, origin);
            }
            finally
            {
                _ordered.Release();
            }
        }
        finally
        {
            if (announce && Interlocked.Decrement(ref _gatesPending) == 0) SafeInvoke.Each(GatePendingChanged, "settings: GatePendingChanged");
            ExitFlight();
        }
    }

    /// <summary>One update, its turn come: decide on the current settings which gates apply, run them, commit.</summary>
    private async ValueTask<CommitResult> RunOrderedAsync(Func<AppSettings, AppSettings> change, string what, ChangeOrigin origin)
    {
        while (true)
        {
            var before = _current;
            var after = change(before);
            if (after == before) return CommitResult.Ok;
            var applying = GatesFor(before, after);
            if (applying.Count == 0)
            {
                // Null only if the settings moved meanwhile so that a gate applies after all: decide again.
                if (Commit(change, what, origin, gatesCleared: false) is { } committed) return committed;
                continue;
            }
            var applied = new List<ISettingGate>();
            foreach (var gate in applying)
            {
                var result = await TryGateAsync(gate, before, after);
                if (!result.Applied)
                {
                    Log.Info($"settings: {what} refused: {result.Error}");
                    for (int i = applied.Count - 1; i >= 0; i--)
                    {
                        var undo = await TryGateAsync(applied[i], after, before);
                        if (!undo.Applied) Log.Warn($"settings: could not undo the gate {applied[i].GetType().Name} after a refusal: {undo.Error}");
                    }
                    return result.Error == null ? result with { Error = "refused" } : result;
                }
                applied.Add(gate);
            }
            // Only gated changes alter what gates look at, and they run one at a time: re-applying the change to the
            // current settings keeps changes made meanwhile without needing the gates again.
            return Commit(change, what, origin, gatesCleared: true)!;
        }
    }

    /// <summary>Completes when every settings write queued so far has finished.</summary>
    public Task Saved
    {
        get
        {
            lock (_saveLock) return _saveTask;
        }
    }

    /// <summary>
    /// Quit: waits, at most <paramref name="max"/> in all, until no <see cref="UpdateAsync"/> is pending (a gate still
    /// answering) and the last write has finished. True when everything was written; false on a timeout or when the
    /// last write failed (<see cref="LastSaveError"/>). Blocks the calling thread: a gate that resumes on that thread
    /// cannot answer meanwhile, so the UI thread uses <see cref="FlushAsync"/>.
    /// </summary>
    public bool Flush(TimeSpan max)
    {
        long t0 = Stopwatch.GetTimestamp();
        var drained = Drained;
        if (!drained.IsCompleted && !drained.Wait(max))
        {
            Log.Warn($"settings: a gated change was still waiting after {max.TotalSeconds:F1} s; going on without it");
            return false;
        }
        var pending = Saved;
        bool done = pending.IsCompleted || pending.Wait(Left(max, t0));
        return Finish(done, max, t0);
    }

    /// <inheritdoc cref="Flush"/>
    /// <remarks>Does not block: a gate that resumes on the calling thread (the UI thread) can still answer.</remarks>
    public async Task<bool> FlushAsync(TimeSpan max)
    {
        long t0 = Stopwatch.GetTimestamp();
        var drained = Drained;
        if (!drained.IsCompleted && await Task.WhenAny(drained, Task.Delay(max)).ConfigureAwait(false) != drained)
        {
            Log.Warn($"settings: a gated change was still waiting after {max.TotalSeconds:F1} s; going on without it");
            return false;
        }
        var pending = Saved;
        bool done = pending.IsCompleted || await Task.WhenAny(pending, Task.Delay(Left(max, t0))).ConfigureAwait(false) == pending;
        return Finish(done, max, t0);
    }

    private bool Finish(bool done, TimeSpan max, long t0)
    {
        var ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (!done)
        {
            Log.Warn($"settings: the last write did not finish within {max.TotalSeconds:F1} s; going on without it");
            return false;
        }
        if (ms >= 1) Log.Info($"settings: flushed {ms:F0} ms into the wait");
        if (LastSaveError is { } error)
        {
            Log.Warn($"settings: the last write failed: {error}");
            return false;
        }
        return true;
    }

    private static TimeSpan Left(TimeSpan max, long t0)
    {
        var left = max - Stopwatch.GetElapsedTime(t0);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// Stops saving: a change committed after this (a gate that answered after Quit stopped waiting) still applies in
    /// memory but is not written. Does not flush: call <see cref="FlushAsync"/> first. Nothing a late continuation uses
    /// is disposed.
    /// </summary>
    public void Dispose()
    {
        lock (_saveLock) _closed = true;
    }

    /// <summary>Completes when no <see cref="UpdateAsync"/> is in flight.</summary>
    private Task Drained
    {
        get
        {
            lock (_flightLock) return _drained?.Task ?? Task.CompletedTask;
        }
    }

    private void EnterFlight()
    {
        lock (_flightLock)
        {
            if (_inFlight++ == 0) _drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private void ExitFlight()
    {
        TaskCompletionSource? done = null;
        lock (_flightLock)
        {
            if (--_inFlight == 0)
            {
                done = _drained;
                _drained = null;
            }
        }
        done?.TrySetResult();
    }

    private static async ValueTask<CommitResult> TryGateAsync(ISettingGate gate, AppSettings before, AppSettings after)
    {
        try
        {
            return await gate.TryApplyAsync(before, after);
        }
        catch (Exception ex)
        {
            Log.Warn($"settings: gate {gate.GetType().Name} failed", ex);
            return CommitResult.Refused(ex.Message);
        }
    }

    private bool AnyGateApplies(AppSettings before, AppSettings after)
    {
        foreach (var gate in _gates)
        {
            if (gate.Applies(before, after)) return true;
        }
        return false;
    }

    private List<ISettingGate> GatesFor(AppSettings before, AppSettings after)
    {
        var list = new List<ISettingGate>();
        foreach (var gate in _gates)
        {
            if (gate.Applies(before, after)) list.Add(gate);
        }
        return list;
    }

    /// <summary>Applies the change to the current settings; null (nothing done) when a gate applies and has not run.</summary>
    private CommitResult? Commit(Func<AppSettings, AppSettings> change, string what, ChangeOrigin origin, bool gatesCleared)
    {
        AppSettings before, after;
        lock (_stateLock)
        {
            before = _current;
            after = change(before);
            if (after == before) return CommitResult.Ok;
            if (!gatesCleared && AnyGateApplies(before, after)) return null;
            _current = after;
        }
        Log.Info($"settings: {what}");
        QueueSave();
        SafeInvoke.Each(Changed, new SettingsChange(before, after, what, origin), "settings: Changed");
        return CommitResult.Ok;
    }

    /// <summary>One writer at a time; a burst of changes (typing a pattern) becomes one write of the latest state.</summary>
    private void QueueSave()
    {
        lock (_saveLock)
        {
            if (SavingDisabledReason != null || _closed)
            {
                if (!_loggedSavingOff) Log.Warn($"settings: not saved: {SavingDisabledReason ?? "Shotgun is quitting"}");
                _loggedSavingOff = true;
                return;
            }
            _savePending = true;
            if (_saveRunning) return;
            _saveRunning = true;
            _saveTask = Task.Run(SaveLoop);
        }
    }

    private void SaveLoop()
    {
        while (true)
        {
            lock (_saveLock)
            {
                if (!_savePending)
                {
                    _saveRunning = false;
                    return;
                }
                _savePending = false;
            }
            try
            {
                if (InjectedWriteDelay > TimeSpan.Zero) Thread.Sleep(InjectedWriteDelay);
                // The latest state, read now: a change that lands meanwhile sets the flag again and is written next.
                Store.Save(_current);
                SetSaveError(null);
            }
            catch (Exception ex)
            {
                Log.Warn("settings: could not save", ex);
                SetSaveError(ex.Message);
            }
        }
    }

    private void SetSaveError(string? error)
    {
        var old = Interlocked.Exchange(ref _lastSaveError, error);
        if (!string.Equals(old, error, StringComparison.Ordinal)) SafeInvoke.Each(SaveStatusChanged, "settings: SaveStatusChanged");
    }
}
