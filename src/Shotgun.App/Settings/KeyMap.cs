using Avalonia.Input;
using Shotgun.Core.Settings;

namespace Shotgun.App.Settings;

/// <summary>Avalonia key events to Win32 virtual-key codes and hotkey modifiers (for the shortcut recorder).</summary>
internal static class KeyMap
{
    /// <summary>The virtual key for <paramref name="key"/>, or 0 if a hotkey cannot use it.</summary>
    public static int ToVirtualKey(Key key) => key switch
    {
        >= Key.A and <= Key.Z => 0x41 + (key - Key.A),
        >= Key.D0 and <= Key.D9 => 0x30 + (key - Key.D0),
        >= Key.NumPad0 and <= Key.NumPad9 => 0x60 + (key - Key.NumPad0),
        >= Key.F1 and <= Key.F24 => 0x70 + (key - Key.F1),
        Key.Back => 0x08,
        Key.Tab => 0x09,
        Key.Enter => 0x0D,
        Key.Pause => 0x13,
        Key.Escape => 0x1B,
        Key.Space => 0x20,
        Key.PageUp => 0x21,
        Key.PageDown => 0x22,
        Key.End => 0x23,
        Key.Home => 0x24,
        Key.Left => 0x25,
        Key.Up => 0x26,
        Key.Right => 0x27,
        Key.Down => 0x28,
        Key.PrintScreen => HotkeyChord.VkPrintScreen,
        Key.Insert => 0x2D,
        Key.Delete => 0x2E,
        Key.Multiply => 0x6A,
        Key.Add => 0x6B,
        Key.Subtract => 0x6D,
        Key.Decimal => 0x6E,
        Key.Divide => 0x6F,
        Key.OemSemicolon => 0xBA,
        Key.OemPlus => 0xBB,
        Key.OemComma => 0xBC,
        Key.OemMinus => 0xBD,
        Key.OemPeriod => 0xBE,
        Key.OemQuestion => 0xBF,
        Key.OemTilde => 0xC0,
        Key.OemOpenBrackets => 0xDB,
        Key.OemPipe => 0xDC,
        Key.OemCloseBrackets => 0xDD,
        Key.OemQuotes => 0xDE,
        Key.LeftShift => 0xA0,
        Key.RightShift => 0xA1,
        Key.LeftCtrl => 0xA2,
        Key.RightCtrl => 0xA3,
        Key.LeftAlt => 0xA4,
        Key.RightAlt => 0xA5,
        Key.LWin => 0x5B,
        Key.RWin => 0x5C,
        _ => 0,
    };

    public static HotkeyModifiers ToModifiers(KeyModifiers m)
    {
        var r = HotkeyModifiers.None;
        if (m.HasFlag(KeyModifiers.Control)) r |= HotkeyModifiers.Control;
        if (m.HasFlag(KeyModifiers.Alt)) r |= HotkeyModifiers.Alt;
        if (m.HasFlag(KeyModifiers.Shift)) r |= HotkeyModifiers.Shift;
        if (m.HasFlag(KeyModifiers.Meta)) r |= HotkeyModifiers.Windows;
        return r;
    }

    /// <summary>
    /// Modifiers with the key event's own key folded in: Avalonia reports the modifier state before a modifier key
    /// went down (and after it went up), so pressing Ctrl alone arrives with <see cref="KeyModifiers.None"/>.
    /// </summary>
    public static HotkeyModifiers Held(Key key, KeyModifiers m, bool isDown)
    {
        var mods = ToModifiers(m);
        var own = key switch
        {
            Key.LeftCtrl or Key.RightCtrl => HotkeyModifiers.Control,
            Key.LeftAlt or Key.RightAlt => HotkeyModifiers.Alt,
            Key.LeftShift or Key.RightShift => HotkeyModifiers.Shift,
            Key.LWin or Key.RWin => HotkeyModifiers.Windows,
            _ => HotkeyModifiers.None,
        };
        return isDown ? mods | own : mods & ~own;
    }
}
