namespace Shotgun.Core.Settings;

public enum HotkeyRecordStatus
{
    /// <summary>Not recording, or a key that means nothing here.</summary>
    Ignored,

    /// <summary>Only modifiers are held so far (the control shows them live).</summary>
    Modifiers,

    /// <summary>A usable chord was pressed; recording ends.</summary>
    Captured,

    /// <summary>A chord that cannot be used (no modifier, unknown key); recording continues.</summary>
    Rejected,

    /// <summary>Esc on its own; recording ends without a change.</summary>
    Cancelled,
}

/// <param name="Held">Modifiers held at the time (for the live display).</param>
public sealed record HotkeyRecordResult(HotkeyRecordStatus Status, HotkeyChord? Chord, HotkeyModifiers Held, string? Message);

/// <summary>
/// The Settings shortcut recorder's logic, in Win32 virtual-key codes (the UI maps its key events). Requires a
/// modifier unless the key is PrtScn or F1-F24 (V1.md 1.2). Windows delivers PrtScn as a key-up only, so a key-up of
/// PrtScn counts as a press. Esc alone cancels; Esc with a modifier is a chord like any other.
/// </summary>
public sealed class HotkeyRecorder
{
    private const int VkEscape = 0x1B;
    private bool _captured;

    public bool IsRecording { get; private set; }

    public HotkeyModifiers Held { get; private set; }

    public void Start()
    {
        IsRecording = true;
        _captured = false;
        Held = HotkeyModifiers.None;
    }

    public void Stop()
    {
        IsRecording = false;
        Held = HotkeyModifiers.None;
    }

    public HotkeyRecordResult KeyDown(int virtualKey, HotkeyModifiers modifiers)
    {
        if (!IsRecording) return new HotkeyRecordResult(HotkeyRecordStatus.Ignored, null, modifiers, null);
        Held = modifiers;
        if (HotkeyChord.IsModifierKey(virtualKey)) return new HotkeyRecordResult(HotkeyRecordStatus.Modifiers, null, modifiers, null);
        if (virtualKey == VkEscape && modifiers == HotkeyModifiers.None)
        {
            Stop();
            return new HotkeyRecordResult(HotkeyRecordStatus.Cancelled, null, HotkeyModifiers.None, null);
        }
        return Press(virtualKey, modifiers);
    }

    public HotkeyRecordResult KeyUp(int virtualKey, HotkeyModifiers modifiers)
    {
        if (!IsRecording) return new HotkeyRecordResult(HotkeyRecordStatus.Ignored, null, modifiers, null);
        Held = modifiers;
        if (virtualKey == HotkeyChord.VkPrintScreen && !_captured) return Press(virtualKey, modifiers);
        return new HotkeyRecordResult(HotkeyChord.IsModifierKey(virtualKey) ? HotkeyRecordStatus.Modifiers : HotkeyRecordStatus.Ignored, null, modifiers, null);
    }

    private HotkeyRecordResult Press(int virtualKey, HotkeyModifiers modifiers)
    {
        var chord = new HotkeyChord(modifiers, virtualKey);
        if (chord.Problem is { } problem) return new HotkeyRecordResult(HotkeyRecordStatus.Rejected, chord, modifiers, problem);
        _captured = true;
        Stop();
        return new HotkeyRecordResult(HotkeyRecordStatus.Captured, chord, modifiers, null);
    }
}
