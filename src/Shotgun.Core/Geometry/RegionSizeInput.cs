namespace Shotgun.Core.Geometry;

/// <summary>
/// Typed <c>W×H</c> while picking a capture region (V1.md 1.3). Digits and a separator accumulate in a buffer;
/// once both sides parse to at least 2 px, the session can show a fixed-size rectangle that follows the cursor.
/// </summary>
public sealed class RegionSizeInput
{
    private string _buffer = "";

    /// <summary>Raw buffer as typed (digits and one separator character).</summary>
    public string Buffer => _buffer;

    /// <summary>True when the buffer is empty.</summary>
    public bool IsEmpty => _buffer.Length == 0;

    /// <summary>
    /// Parsed width and height when both sides are integers ≥ 2. Incomplete input (no separator, missing height,
    /// or a side below 2) returns null: Enter then still takes the hovered snap.
    /// </summary>
    public PxSize? ParsedSize
    {
        get
        {
            if (!TrySplit(_buffer, out string wText, out string hText)) return null;
            if (!int.TryParse(wText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int w)) return null;
            if (!int.TryParse(hText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int h)) return null;
            if (w < 2 || h < 2) return null;
            return new PxSize(w, h);
        }
    }

    /// <summary>Display string for the readout pill (<c>256 × _</c>, <c>256 × 942</c>, or empty).</summary>
    public string DisplayText
    {
        get
        {
            if (_buffer.Length == 0) return "";
            if (!TrySplit(_buffer, out string wText, out string? hText, allowMissingHeight: true))
                return _buffer;
            // Digits alone: show them. After a separator: "256 × _" until height digits arrive.
            if (hText is null && !HasSeparator(_buffer)) return wText;
            if (hText is null) return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{wText} × _");
            return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{wText} × {hText}");
        }
    }

    /// <summary>
    /// Accepts a digit or a size separator (<c>x</c>, <c>X</c>, <c>×</c>, <c>*</c>). Returns false when the character
    /// is ignored (second separator, non-digit before a separator, etc.).
    /// </summary>
    public bool TryAppend(char c)
    {
        if (c is >= '0' and <= '9')
        {
            _buffer += c;
            return true;
        }
        if (!IsSeparator(c)) return false;
        if (_buffer.Length == 0) return false;
        if (HasSeparator(_buffer)) return false;
        if (!char.IsDigit(_buffer[0])) return false;
        _buffer += 'x'; // canonical separator in the buffer
        return true;
    }

    /// <summary>Appends every character of <paramref name="text"/> that <see cref="TryAppend"/> accepts.</summary>
    public bool TryAppend(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        bool any = false;
        foreach (char c in text)
        {
            if (TryAppend(c)) any = true;
        }
        return any;
    }

    /// <summary>Removes the last character. Returns false when already empty.</summary>
    public bool Backspace()
    {
        if (_buffer.Length == 0) return false;
        _buffer = _buffer[..^1];
        return true;
    }

    /// <summary>Clears the buffer. Returns false when already empty.</summary>
    public bool Clear()
    {
        if (_buffer.Length == 0) return false;
        _buffer = "";
        return true;
    }

    /// <summary>
    /// Clamps a requested size so the whole rectangle fits in <paramref name="frame"/> (each side at least 2 when
    /// the frame allows it, otherwise the frame size).
    /// </summary>
    public static PxSize ClampToFrame(PxSize requested, PxRect frame)
    {
        if (frame.IsEmpty) return new PxSize(0, 0);
        int w = Math.Clamp(requested.Width, 2, Math.Max(2, frame.Width));
        int h = Math.Clamp(requested.Height, 2, Math.Max(2, frame.Height));
        if (frame.Width < 2) w = frame.Width;
        if (frame.Height < 2) h = frame.Height;
        return new PxSize(w, h);
    }

    /// <summary>
    /// Top-left of a fixed-size rect that follows the cursor, clamped so the whole rect stays inside the frame.
    /// </summary>
    public static PxRect PlaceAtCursor(PxPoint cursor, PxSize size, PxRect frame)
    {
        size = ClampToFrame(size, frame);
        if (size.Width <= 0 || size.Height <= 0) return PxRect.Empty;
        int maxX = frame.Right - size.Width;
        int maxY = frame.Bottom - size.Height;
        int x = Math.Clamp(cursor.X, frame.X, Math.Max(frame.X, maxX));
        int y = Math.Clamp(cursor.Y, frame.Y, Math.Max(frame.Y, maxY));
        return new PxRect(x, y, size.Width, size.Height);
    }

    public static bool IsSeparator(char c) => c is 'x' or 'X' or '×' or '*';

    /// <summary>True when <paramref name="c"/> can start or continue a typed size (digit or separator).</summary>
    public static bool IsSizeChar(char c) => c is >= '0' and <= '9' || IsSeparator(c);

    private static bool HasSeparator(string s)
    {
        foreach (char c in s)
        {
            if (IsSeparator(c)) return true;
        }
        return false;
    }

    private static bool TrySplit(string buffer, out string wText, out string hText)
    {
        if (TrySplit(buffer, out wText, out string? h, allowMissingHeight: false) && h is not null)
        {
            hText = h;
            return true;
        }
        wText = "";
        hText = "";
        return false;
    }

    private static bool TrySplit(string buffer, out string wText, out string? hText, bool allowMissingHeight)
    {
        wText = "";
        hText = null;
        int sep = -1;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (IsSeparator(buffer[i]))
            {
                if (sep >= 0) return false;
                sep = i;
            }
            else if (buffer[i] is < '0' or > '9')
            {
                return false;
            }
        }
        if (sep < 0)
        {
            if (!allowMissingHeight) return false;
            wText = buffer;
            return buffer.Length > 0;
        }
        wText = buffer[..sep];
        string rest = buffer[(sep + 1)..];
        if (wText.Length == 0) return false;
        if (rest.Length == 0)
        {
            if (!allowMissingHeight) return false;
            hText = null;
            return true;
        }
        hText = rest;
        return true;
    }
}
