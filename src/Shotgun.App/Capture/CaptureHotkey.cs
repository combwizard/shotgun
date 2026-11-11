using Shotgun.Core.Diagnostics;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Capture;

/// <summary>Registers and releases the one capture hotkey (RegisterHotKey under the capture id, on the UI thread).</summary>
internal interface IHotkeyRegistrar
{
    /// <summary>Registers <paramref name="chord"/>, replacing whatever the capture id had; the result is always checked.</summary>
    HotkeyRegistration Register(HotkeyChord chord);

    void Unregister();
}

/// <summary>
/// The capture hotkey's registration (V1.md 1.2, docs/SETTINGS.md 3.3, 6): what is registered now, the changes the
/// <see cref="HotkeyGate"/> asks for, and the pause while a shortcut field records. UI thread only; every method is
/// synchronous (RegisterHotKey is), so a gated change through it completes before its caller's next line.
/// <list type="bullet">
/// <item>A change registers the new chord first; on failure the old chord is registered again and the change is
/// refused with the reason.</item>
/// <item><see cref="MayRegister"/> decides which chords are registered at all: every chord for a person, only the
/// harness's probe chords in automated runs (they never take the user's real shortcut, CLAUDE.md). A chord it refuses is
/// accepted without a registration (<see cref="Status"/> null: "not registered in test runs").</item>
/// <item>Recording pauses the hotkey (<see cref="Suspend"/>, counted, so two fields cannot resume each other's pause);
/// the last pause to end registers the settings' chord again, unless a change already did.</item>
/// </list>
/// </summary>
internal sealed class CaptureHotkey
{
    private readonly IHotkeyRegistrar _registrar;
    private int _suspensions;
    private bool _released;

    public CaptureHotkey(IHotkeyRegistrar registrar, Func<HotkeyChord, bool> mayRegister)
    {
        _registrar = registrar ?? throw new ArgumentNullException(nameof(registrar));
        MayRegister = mayRegister ?? throw new ArgumentNullException(nameof(mayRegister));
    }

    /// <summary>The probe chords of the self-tests (Ctrl+Alt+Shift+F13 to F24): the only ones an automated run registers.</summary>
    public static bool IsHarnessProbe(HotkeyChord chord) =>
        chord.Modifiers == (HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift) && chord.VirtualKey is >= 0x7C and <= 0x87;

    public Func<HotkeyChord, bool> MayRegister { get; }

    /// <summary>The last registration of the capture hotkey; null when nothing was registered (automated runs).</summary>
    public HotkeyRegistration? Status { get; private set; }

    /// <summary>The last registration a change or a retry attempted (the old Settings window words its error from it).</summary>
    public HotkeyRegistration? LastAttempt { get; private set; }

    /// <summary>Released for a recording: unregistered now, registered again when the last pause ends.</summary>
    public bool IsSuspended => _released;

    /// <summary>How many recordings hold a pause.</summary>
    public int Suspensions => _suspensions;

    /// <summary>Raised after <see cref="Status"/> may have changed.</summary>
    public event Action? StatusChanged;

    /// <summary>Start-up: registers the settings' chord.</summary>
    public HotkeyRegistration Register(HotkeyChord chord)
    {
        _released = false;
        var reg = _registrar.Register(chord);
        LastAttempt = reg;
        Status = reg;
        StatusChanged?.Invoke();
        return reg;
    }

    /// <summary>
    /// The gate's decision for a change from <paramref name="previous"/> to <paramref name="chord"/>: register first;
    /// on failure the previous chord stays (it is registered again if it was) and the change is refused with the reason.
    /// Also called with the arguments swapped to undo a change that a later gate refused.
    /// </summary>
    public CommitResult TryChange(HotkeyChord previous, HotkeyChord chord)
    {
        // A change ends a pause: the new chord is registered now, as the recorder did before the gate existed.
        _released = false;
        if (!MayRegister(chord))
        {
            if (Status is { Success: true }) _registrar.Unregister();
            Status = null;
            LastAttempt = null;
            Log.Info($"hotkey {chord}: not registered (automated run: only probe chords are)");
            StatusChanged?.Invoke();
            return CommitResult.Ok;
        }
        bool hadPrevious = Status is { Success: true };
        var reg = _registrar.Register(chord);
        LastAttempt = reg;
        Log.Info($"hotkey {chord}: {reg.Describe()}{(reg.Success ? "" : $" (error {reg.Win32Error})")}");
        if (reg.Success)
        {
            Status = reg;
            StatusChanged?.Invoke();
            return CommitResult.Ok;
        }
        if (hadPrevious) Status = _registrar.Register(previous);
        StatusChanged?.Invoke();
        return CommitResult.Refused(Refusal(reg, previous, Status is { Success: true } s && s.Chord == previous));
    }

    /// <summary>
    /// The same chord again (recorded once more, or reset while it is already the setting): no settings change, but a
    /// registration that failed or was paused is tried again. Refused with the reason when it still fails.
    /// </summary>
    public CommitResult Retry(HotkeyChord chord)
    {
        bool wasReleased = _released;
        _released = false;
        if (!MayRegister(chord))
        {
            if (Status is { Success: true }) _registrar.Unregister();
            bool changed = Status != null;
            Status = null;
            if (changed) StatusChanged?.Invoke();
            return CommitResult.Ok;
        }
        if (!wasReleased && Status is { Success: true } s && s.Chord == chord) return CommitResult.Ok;
        var reg = _registrar.Register(chord);
        LastAttempt = reg;
        Status = reg;
        Log.Info($"hotkey {chord} again: {reg.Describe()}");
        StatusChanged?.Invoke();
        return reg.Success ? CommitResult.Ok : CommitResult.Refused(Refusal(reg, chord, previousStays: false));
    }

    /// <summary>
    /// Pauses the hotkey while a shortcut field records, so its keys reach the field. Dispose the returned token when
    /// the recording ends, however it ends; the last one to end registers <paramref name="current"/>'s chord again.
    /// </summary>
    public IDisposable Suspend(Func<HotkeyChord> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        _suspensions++;
        if (_suspensions == 1 && !_released && Status is { Success: true })
        {
            _registrar.Unregister();
            _released = true;
            Log.Info("hotkey released while a shortcut field records");
        }
        return new Pause(this, current);
    }

    /// <summary>Unregisters the capture hotkey (harness clean-up after it registered probe chords).</summary>
    public void Release()
    {
        _registrar.Unregister();
        _released = false;
        Status = null;
        StatusChanged?.Invoke();
    }

    /// <summary>The reason under the row: what failed, and whether the old shortcut still works.</summary>
    public static string Refusal(HotkeyRegistration attempt, HotkeyChord previous, bool previousStays)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        var what = attempt.IsConflict
            ? $"{attempt.Chord} is already used by another application."
            : $"{attempt.Chord} could not be registered (Windows error {attempt.Win32Error}).";
        return previousStays ? $"{what} Pick another shortcut; {previous} still works." : $"{what} Pick another shortcut.";
    }

    private void EndPause(Func<HotkeyChord> current)
    {
        _suspensions = Math.Max(0, _suspensions - 1);
        if (_suspensions > 0 || !_released) return;
        _released = false;
        var chord = current();
        if (!MayRegister(chord))
        {
            Status = null;
            StatusChanged?.Invoke();
            return;
        }
        var reg = _registrar.Register(chord);
        Status = reg;
        Log.Info($"hotkey registered again after recording: {reg.Describe()}");
        StatusChanged?.Invoke();
    }

    private sealed class Pause(CaptureHotkey owner, Func<HotkeyChord> current) : IDisposable
    {
        private bool _ended;

        public void Dispose()
        {
            if (_ended) return;
            _ended = true;
            owner.EndPause(current);
        }
    }
}

/// <summary>
/// The capture hotkey's gate (docs/SETTINGS.md 3.3): a change of <c>capture.hotkey</c>, from any writer (the main
/// window, undo and redo, the old Settings window), registers the new chord before the change is committed; on failure
/// the old chord stays registered and the change is refused with the reason, which the row shows.
/// </summary>
internal sealed class HotkeyGate : ISettingGate
{
    private readonly CaptureHotkey _hotkey;
    private readonly Func<Func<CommitResult>, ValueTask<CommitResult>>? _onOwnerThread;

    /// <param name="onOwnerThread">Runs the registration on the thread that owns the hotkey window (the UI thread); null
    /// runs it on the caller's (unit tests).</param>
    public HotkeyGate(CaptureHotkey hotkey, Func<Func<CommitResult>, ValueTask<CommitResult>>? onOwnerThread = null)
    {
        _hotkey = hotkey ?? throw new ArgumentNullException(nameof(hotkey));
        _onOwnerThread = onOwnerThread;
    }

    public bool Applies(AppSettings before, AppSettings after) =>
        before != null && after != null && before.Capture.Hotkey != after.Capture.Hotkey;

    public ValueTask<CommitResult> TryApplyAsync(AppSettings before, AppSettings after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var (from, to) = (before.Capture.Hotkey, after.Capture.Hotkey);
        return _onOwnerThread != null ? _onOwnerThread(() => _hotkey.TryChange(from, to)) : new ValueTask<CommitResult>(_hotkey.TryChange(from, to));
    }
}
