using Shotgun.Core.Diagnostics;

namespace Shotgun.Core.Settings;

/// <summary>Who made a change (docs/SETTINGS.md 3.2). Reactors and the history may treat origins differently.</summary>
public enum ChangeOrigin
{
    Load,
    Ui,
    Undo,
    Editor,
    Pipeline,
    DeepLink,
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
/// <see cref="SettingsChange.After"/> instead of being special cases inside the update.
/// </summary>
public sealed class SettingsService : IDisposable
{
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _gated = new(1, 1);
    private readonly object _saveLock = new();
    private volatile AppSettings _current = new();
    private volatile ISettingGate[] _gates = [];
    private bool _savePending;
    private bool _saveRunning;
    private Task _saveTask = Task.CompletedTask;
    private bool _loggedSavingOff;
    private int _gatesPending;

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
    /// Why changes are not saved this session (the file is from a newer version), or null when they are. Changes still
    /// apply in memory.
    /// </summary>
    public string? SavingDisabledReason { get; private set; }

    /// <summary>--selftest-faults: every settings write takes this long first (to prove Quit waits for the last one).</summary>
    public TimeSpan InjectedWriteDelay { get; set; }

    /// <summary>
    /// Reads the file (<see cref="SettingsStore.Load"/>) and makes it current. A file from a newer version turns saving
    /// off for the session. Raises <see cref="Changed"/> with <see cref="ChangeOrigin.Load"/> if the value changed.
    /// </summary>
    public SettingsLoadResult Load()
    {
        var result = Store.Load();
        if (result.IsFromNewerVersion)
        {
            SavingDisabledReason = $"settings.json is from a newer version of Shotgun (format {result.FileVersion}, this one reads {AppSettings.CurrentVersion})";
        }
        AppSettings before;
        lock (_stateLock)
        {
            before = _current;
            _current = result.Settings;
        }
        if (before != result.Settings) Changed?.Invoke(new SettingsChange(before, result.Settings, "load", ChangeOrigin.Load));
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
    public CommitResult Update(Func<AppSettings, AppSettings> change, string what, ChangeOrigin origin) =>
        Commit(change, what, origin, gatesCleared: false);

    /// <summary>
    /// Like <see cref="Update"/>, but first runs every gate that applies, one gated update at a time. If a gate refuses,
    /// <see cref="Current"/> and the file are untouched and its error is returned (gates that had already applied are
    /// undone). After the gates, <paramref name="change"/> is applied again to the then-current settings, so a change
    /// made meanwhile (the counter, the editor's style) is not lost.
    /// </summary>
    public async ValueTask<CommitResult> UpdateAsync(Func<AppSettings, AppSettings> change, string what, ChangeOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(change);
        var before = _current;
        var after = change(before);
        if (after == before) return CommitResult.Ok;
        if (!AnyGateApplies(before, after)) return Commit(change, what, origin, gatesCleared: false);

        if (Interlocked.Increment(ref _gatesPending) == 1) GatePendingChanged?.Invoke();
        try
        {
            return await RunGatedAsync(change, what, origin);
        }
        finally
        {
            if (Interlocked.Decrement(ref _gatesPending) == 0) GatePendingChanged?.Invoke();
        }
    }

    private async ValueTask<CommitResult> RunGatedAsync(Func<AppSettings, AppSettings> change, string what, ChangeOrigin origin)
    {
        await _gated.WaitAsync();
        try
        {
            var before = _current;
            var after = change(before);
            if (after == before) return CommitResult.Ok;
            var applied = new List<ISettingGate>();
            foreach (var gate in _gates)
            {
                if (!gate.Applies(before, after)) continue;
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
            return Commit(change, what, origin, gatesCleared: true);
        }
        finally
        {
            _gated.Release();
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

    /// <summary>Waits for a write still in progress, at most <paramref name="max"/> (quit). True when nothing is left.</summary>
    public bool Flush(TimeSpan max)
    {
        var pending = Saved;
        if (pending.IsCompleted) return true;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        bool done = pending.Wait(max);
        var ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (done) Log.Info($"settings: last write finished {ms:F0} ms into the flush");
        else Log.Warn($"settings: the last write did not finish within {max.TotalSeconds:F0} s; going on without it");
        return done;
    }

    /// <summary>Releases the gate lock. Does not flush: call <see cref="Flush"/> first.</summary>
    public void Dispose() => _gated.Dispose();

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

    private CommitResult Commit(Func<AppSettings, AppSettings> change, string what, ChangeOrigin origin, bool gatesCleared)
    {
        ArgumentNullException.ThrowIfNull(change);
        AppSettings before, after;
        lock (_stateLock)
        {
            before = _current;
            after = change(before);
            if (after == before) return CommitResult.Ok;
            if (!gatesCleared && AnyGateApplies(before, after))
                throw new InvalidOperationException($"settings: '{what}' needs a gate; change it with UpdateAsync");
            _current = after;
        }
        Log.Info($"settings: {what}");
        QueueSave();
        Changed?.Invoke(new SettingsChange(before, after, what, origin));
        return CommitResult.Ok;
    }

    /// <summary>One writer at a time; a burst of changes (typing a pattern) becomes one write of the latest state.</summary>
    private void QueueSave()
    {
        lock (_saveLock)
        {
            if (SavingDisabledReason != null)
            {
                if (!_loggedSavingOff) Log.Warn($"settings: not saved: {SavingDisabledReason}");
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
            }
            catch (Exception ex)
            {
                Log.Warn("settings: could not save", ex);
            }
        }
    }
}
