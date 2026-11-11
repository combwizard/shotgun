using Avalonia.Input;

namespace Shotgun.App.Shell;

/// <summary>What a key press means to the main window as a whole (docs/SETTINGS.md 2.4).</summary>
internal enum ShellCommand
{
    None,
    Undo,
    Redo,

    /// <summary>Alt+1 to Alt+9: the screen at <see cref="ShellKeys.Route"/>'s index.</summary>
    Screen,
}

/// <summary>
/// The window-level keyboard rules (docs/SETTINGS.md 2.4), pure so that they are unit-tested: Alt+1 to Alt+9 open the
/// screens in rail order, read from the physical digit keys (so they work on every layout, AZERTY included);
/// Ctrl+Z undoes and Ctrl+Y or Ctrl+Shift+Z redoes, except inside a text box, which keeps its own undo. A control
/// that records keys (the shortcut recorder) has priority over all of them while it records.
/// </summary>
internal static class ShellKeys
{
    public static (ShellCommand Command, int ScreenIndex) Route(Key key, PhysicalKey physical, KeyModifiers modifiers, bool inTextBox, bool recording, int screenCount)
    {
        if (recording) return (ShellCommand.None, -1);
        if (modifiers == KeyModifiers.Alt && DigitOf(physical) is { } digit)
        {
            int index = digit - 1;
            return index < screenCount ? (ShellCommand.Screen, index) : (ShellCommand.None, -1);
        }
        if (inTextBox) return (ShellCommand.None, -1);
        // Ctrl+Z / Ctrl+Y follow the layout's letters (key), as every Windows app does; on AZERTY Ctrl+Z is the key
        // labelled Z, not the physical Y position.
        if (modifiers == KeyModifiers.Control && key == Key.Z) return (ShellCommand.Undo, -1);
        if (modifiers == KeyModifiers.Control && key == Key.Y) return (ShellCommand.Redo, -1);
        if (modifiers == (KeyModifiers.Control | KeyModifiers.Shift) && key == Key.Z) return (ShellCommand.Redo, -1);
        return (ShellCommand.None, -1);
    }

    /// <summary>1 to 9 for the digit row; null otherwise. 0 opens nothing, and the number pad is left alone: Alt with
    /// number-pad digits types a character by its code in Windows.</summary>
    public static int? DigitOf(PhysicalKey physical) => physical switch
    {
        PhysicalKey.Digit1 => 1,
        PhysicalKey.Digit2 => 2,
        PhysicalKey.Digit3 => 3,
        PhysicalKey.Digit4 => 4,
        PhysicalKey.Digit5 => 5,
        PhysicalKey.Digit6 => 6,
        PhysicalKey.Digit7 => 7,
        PhysicalKey.Digit8 => 8,
        PhysicalKey.Digit9 => 9,
        _ => null,
    };

    /// <summary>"Alt+3" for the screen at <paramref name="index"/>, or null past the ninth.</summary>
    public static string? ShortcutFor(int index) => index is >= 0 and < 9 ? $"Alt+{index + 1}" : null;
}

/// <summary>A control that, while it records keys (the shortcut recorder), takes every key before the window's shortcuts.</summary>
internal interface IKeyRecorder
{
    bool IsRecordingKeys { get; }
}
