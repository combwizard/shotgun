using Shotgun.Core.Diagnostics;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Settings;

/// <summary>
/// Writes "Launch at sign-in" outside the app (docs/SETTINGS.md 3.3): the HKCU Run key, or the profile-file fake in
/// any isolated profile (CLAUDE.md rule 5: no test writes the real Run key). It applies when the stored flag (a cache
/// of the Run key's state, 3.4) changes; it writes only when the registration does not already say what is wanted, so
/// syncing the cache to the real state writes nothing (and never removes another copy's registration). Refuses when the
/// write fails or does not take; the settings then stay as they were.
/// </summary>
internal sealed class StartupGate : ISettingGate
{
    private readonly IStartupRegistration _registration;
    private readonly Func<string?> _exePath;

    public StartupGate(IStartupRegistration registration, Func<string?> exePath)
    {
        _registration = registration ?? throw new ArgumentNullException(nameof(registration));
        _exePath = exePath ?? throw new ArgumentNullException(nameof(exePath));
    }

    public bool Applies(AppSettings before, AppSettings after) =>
        before?.General.LaunchAtSignIn != after?.General.LaunchAtSignIn;

    public async ValueTask<CommitResult> TryApplyAsync(AppSettings before, AppSettings after)
    {
        ArgumentNullException.ThrowIfNull(after);
        bool want = after.General.LaunchAtSignIn;
        var exe = _exePath() ?? throw new InvalidOperationException("no process path");
        return await Task.Run(() =>
        {
            try
            {
                if (_registration.Query(exe).ForThisExe == want) return CommitResult.Ok;
                _registration.SetEnabled(want, exe);
                var state = _registration.Query(exe);
                Log.Info($"launch at sign-in {(want ? "on" : "off")} ({_registration.Location}): registered {state.Registered}, for this exe {state.ForThisExe}");
                return state.ForThisExe == want ? CommitResult.Ok
                    : CommitResult.Refused(want ? "Windows did not keep the start-up entry." : "The start-up entry could not be removed.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Log.Warn($"launch at sign-in: could not change {_registration.Location}", ex);
                return CommitResult.Refused("Could not change it: " + ex.Message);
            }
        });
    }
}

/// <summary>
/// The launch-at-sign-in row's value source (docs/SETTINGS.md 4.1): its value is the registration's state for this
/// executable, not the stored flag. <see cref="RefreshAsync"/> reads the registration off the UI thread and syncs the
/// flag to it (the gate writes nothing for that). A commit goes through <see cref="SettingsService.UpdateAsync"/>, so
/// through <see cref="StartupGate"/>, which does the write. Subscribes to the service only while something listens.
/// </summary>
internal sealed class LaunchAtSignInSource : IValueSource<bool>
{
    private readonly SettingsService _service;
    private readonly IStartupRegistration _registration;
    private readonly string _exePath;
    private readonly Action<StartupState>? _stateRead;
    private Action? _changed;
    private int _ownCommits;

    /// <param name="stateRead">Told every state read from the registration (the host keeps the attention hub's entry
    /// for launch at sign-in current with it).</param>
    public LaunchAtSignInSource(SettingsService service, IStartupRegistration registration, string exePath, Action<StartupState>? stateRead = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _registration = registration ?? throw new ArgumentNullException(nameof(registration));
        ArgumentException.ThrowIfNullOrEmpty(exePath);
        _exePath = exePath;
        _stateRead = stateRead;
        Current = service.Current.General.LaunchAtSignIn;
    }

    /// <summary>Whether Windows starts this executable at sign-in (the cached flag until the first refresh).</summary>
    public bool Current { get; private set; }

    /// <summary>The last state read from the registration, or null before the first refresh.</summary>
    public StartupState? State { get; private set; }

    /// <summary>Completes when the last refresh finished (harness).</summary>
    public Task Refreshed { get; private set; } = Task.CompletedTask;

    public event Action? Changed
    {
        add
        {
            bool first = _changed == null;
            _changed += value;
            if (first && _changed != null)
            {
                _service.Changed += OnServiceChanged;
                Refreshed = RefreshAsync();
            }
        }
        remove
        {
            _changed -= value;
            if (_changed == null) _service.Changed -= OnServiceChanged;
        }
    }

    /// <summary>Raised after every refresh (the caption under the row follows <see cref="State"/>).</summary>
    public event Action? StateChanged;

    public async ValueTask<CommitResult> CommitAsync(bool value, ChangeOrigin origin)
    {
        // The flag may be stale (the registration changed outside Shotgun): sync it first, or a change to a value the
        // flag already holds would run no gate and write nothing.
        await RefreshAsync();
        CommitResult result;
        Interlocked.Increment(ref _ownCommits);
        try
        {
            result = await _service.UpdateAsync(s => s with { General = s.General with { LaunchAtSignIn = value } }, $"launch at sign-in {(value ? "on" : "off")} ({origin})", origin);
        }
        finally
        {
            Interlocked.Decrement(ref _ownCommits);
        }
        await RefreshAsync();
        if (result.Applied && Current != value) return CommitResult.Refused("Windows did not keep the change.");
        return result;
    }

    /// <summary>Reads the registration (off the UI thread) and syncs the stored flag to it.</summary>
    public async Task RefreshAsync()
    {
        StartupState state;
        try
        {
            state = await Task.Run(() => _registration.Query(_exePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn("settings: could not read the launch-at-sign-in state", ex);
            return;
        }
        State = state;
        bool changed = Current != state.ForThisExe;
        Current = state.ForThisExe;
        SafeInvoke.Each(_stateRead, state, "launch at sign-in: state read");
        if (_service.Current.General.LaunchAtSignIn != state.ForThisExe)
        {
            await _service.UpdateAsync(s => s with { General = s.General with { LaunchAtSignIn = state.ForThisExe } }, "launch at sign-in: synced to the registration", ChangeOrigin.Sync);
        }
        SafeInvoke.Each(StateChanged, "launch at sign-in: StateChanged");
        if (changed) SafeInvoke.Each(_changed, "launch at sign-in: Changed");
    }

    /// <summary>The caption under the row for a state.</summary>
    public static string Describe(StartupState? st) => st switch
    {
        { ForThisExe: true, DisabledInTaskManager: true } => "Turned off in Task Manager (Startup apps), so Windows will not start it",
        { ForThisExe: true } => "Shotgun starts in the tray when you sign in to Windows",
        { Registered: true } => "Registered for another copy of Shotgun; turn on to use this one",
        _ => "Start Shotgun in the tray when you sign in to Windows",
    };

    private void OnServiceChanged(SettingsChange change)
    {
        // Another writer changed the flag (the harness, another source over the same setting): read the registration
        // again. Not for this source's own commits (CommitAsync refreshes after them, and a change by another writer
        // that lands meanwhile is read by that refresh too) and not for a sync (it comes from a refresh: no loop).
        if (change.Origin is ChangeOrigin.Load or ChangeOrigin.Sync || Volatile.Read(ref _ownCommits) > 0) return;
        if (change.Before.General.LaunchAtSignIn != change.After.General.LaunchAtSignIn) Refreshed = RefreshAsync();
    }
}
