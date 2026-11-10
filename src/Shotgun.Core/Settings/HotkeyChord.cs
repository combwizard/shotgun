using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shotgun.Core.Settings;

/// <summary>Hotkey modifiers. Values equal the Win32 MOD_* flags so they pass straight to RegisterHotKey.</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Windows = 8,
}

/// <summary>
/// A global hotkey: modifiers + Win32 virtual-key code. Serialized as text ("Ctrl+PrtScn") so settings.json stays
/// hand-editable. Default Ctrl+PrtScn (V1.md 1.2: not Ctrl+Shift+S, which steals Save As; not PrtScn, which
/// Windows 11 binds to Snipping Tool).
/// </summary>
[JsonConverter(typeof(HotkeyChordJsonConverter))]
public readonly record struct HotkeyChord(HotkeyModifiers Modifiers, int VirtualKey)
{
    public const int VkPrintScreen = 0x2C;
    private const int VkF1 = 0x70, VkF24 = 0x87;

    public static HotkeyChord Default => new(HotkeyModifiers.Control, VkPrintScreen);

    /// <summary>
    /// A usable chord: a known key, and at least one modifier unless the key is PrtScn or a function key.
    /// </summary>
    public bool IsValid =>
        VirtualKey is > 0 and < 0xFF
        && KeyNames.ContainsKey(VirtualKey)
        && (Modifiers != HotkeyModifiers.None || VirtualKey == VkPrintScreen || VirtualKey is >= VkF1 and <= VkF24)
        && (Modifiers & ~(HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift | HotkeyModifiers.Windows)) == 0;

    /// <summary>Why the chord cannot be used, or null if it can (<see cref="IsValid"/>).</summary>
    public string? Problem =>
        VirtualKey is <= 0 or >= 0xFF || !KeyNames.ContainsKey(VirtualKey) ? "That key cannot be used for a shortcut"
        : (Modifiers & ~(HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift | HotkeyModifiers.Windows)) != 0 ? "Unknown modifier"
        : Modifiers == HotkeyModifiers.None && !(VirtualKey == VkPrintScreen || VirtualKey is >= VkF1 and <= VkF24) ? "Add Ctrl, Alt, Shift or Win: only PrtScn and F1 to F24 work on their own"
        : null;

    /// <summary>True for the Ctrl, Alt, Shift and Windows keys (left, right and generic virtual keys).</summary>
    public static bool IsModifierKey(int vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    /// <summary>The individual key names of a chord, for key caps ("Ctrl", "PrtScn").</summary>
    public IReadOnlyList<string> Parts()
    {
        var parts = new List<string>(4);
        if (Modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Windows)) parts.Add("Win");
        if (VirtualKey != 0) parts.Add(KeyNames.TryGetValue(VirtualKey, out var n) ? n : string.Create(CultureInfo.InvariantCulture, $"0x{VirtualKey:X2}"));
        return parts;
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        if (Modifiers.HasFlag(HotkeyModifiers.Control)) sb.Append("Ctrl+");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) sb.Append("Alt+");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) sb.Append("Shift+");
        if (Modifiers.HasFlag(HotkeyModifiers.Windows)) sb.Append("Win+");
        sb.Append(KeyNames.TryGetValue(VirtualKey, out var n) ? n : string.Create(CultureInfo.InvariantCulture, $"0x{VirtualKey:X2}"));
        return sb.ToString();
    }

    /// <summary>Parses "Ctrl+Shift+F12", "Win+Alt+A", "Ctrl+PrtScn" (case-insensitive). Does not validate.</summary>
    public static bool TryParse(string? text, out HotkeyChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        var mods = HotkeyModifiers.None;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            var m = parts[i].ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => HotkeyModifiers.Control,
                "ALT" => HotkeyModifiers.Alt,
                "SHIFT" => HotkeyModifiers.Shift,
                "WIN" or "WINDOWS" => HotkeyModifiers.Windows,
                _ => (HotkeyModifiers?)null,
            };
            if (m == null || mods.HasFlag(m.Value)) return false;
            mods |= m.Value;
        }
        var key = parts[^1];
        int vk = 0;
        foreach (var (code, name) in KeyNames)
        {
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            {
                vk = code;
                break;
            }
        }
        if (vk == 0 && key.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(key.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex)) vk = hex;
        if (vk == 0 && key.Equals("PrintScreen", StringComparison.OrdinalIgnoreCase)) vk = VkPrintScreen;
        if (vk == 0) return false;
        chord = new HotkeyChord(mods, vk);
        return true;
    }

    /// <summary>Display names of the virtual keys a hotkey may use.</summary>
    internal static readonly IReadOnlyDictionary<int, string> KeyNames = BuildKeyNames();

    private static Dictionary<int, string> BuildKeyNames()
    {
        var d = new Dictionary<int, string>
        {
            [0x08] = "Backspace", [0x09] = "Tab", [0x0D] = "Enter", [0x13] = "Pause", [0x1B] = "Esc", [0x20] = "Space",
            [0x21] = "PageUp", [0x22] = "PageDown", [0x23] = "End", [0x24] = "Home",
            [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down",
            [VkPrintScreen] = "PrtScn", [0x2D] = "Insert", [0x2E] = "Delete",
            [0x6A] = "NumMultiply", [0x6B] = "NumPlus", [0x6D] = "NumMinus", [0x6E] = "NumDecimal", [0x6F] = "NumDivide",
            [0xBA] = ";", [0xBB] = "=", [0xBC] = ",", [0xBD] = "-", [0xBE] = ".", [0xBF] = "/", [0xC0] = "`",
            [0xDB] = "[", [0xDC] = "\\", [0xDD] = "]", [0xDE] = "'",
        };
        for (int c = 'A'; c <= 'Z'; c++) d[c] = ((char)c).ToString();
        for (int c = '0'; c <= '9'; c++) d[c] = ((char)c).ToString();
        for (int i = 0; i <= 9; i++) d[0x60 + i] = string.Create(CultureInfo.InvariantCulture, $"Num{i}");
        for (int i = 1; i <= 24; i++) d[VkF1 + i - 1] = string.Create(CultureInfo.InvariantCulture, $"F{i}");
        return d;
    }
}

/// <summary>
/// "Ctrl+PrtScn" text form. An unparsable value reads as an invalid chord (not an exception), so one bad value
/// does not discard the whole settings file; <see cref="AppSettings.Normalize"/> then restores the default.
/// </summary>
public sealed class HotkeyChordJsonConverter : JsonConverter<HotkeyChord>
{
    public override HotkeyChord Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return default;
        }
        return HotkeyChord.TryParse(reader.GetString(), out var c) ? c : default;
    }

    public override void Write(Utf8JsonWriter writer, HotkeyChord value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.ToString());
    }
}
