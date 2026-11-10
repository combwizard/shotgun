using System.Globalization;
using System.Text;

namespace Shotgun.Core.Output;

/// <summary>Values a file name pattern can refer to.</summary>
/// <param name="Time">Capture time (local, with offset).</param>
/// <param name="Counter">Value of <c>{counter}</c>.</param>
/// <param name="Monitor">1-based index of the monitor the selection was made on (<c>{monitor}</c>).</param>
public readonly record struct FileNameValues(DateTimeOffset Time, int Counter, int Monitor);

/// <summary>A pattern token, for documentation and the Settings token chips.</summary>
public sealed record FileNameToken(string Token, string Description);

/// <summary>Problems with a pattern that Settings reports inline (the pattern is then not saved).</summary>
public sealed record PatternValidation(bool IsValid, string? Error, IReadOnlyList<string> UnknownTokens);

/// <summary>
/// File name patterns (V1.md 1.5): <c>{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}</c> by default, tokens for the date and time
/// parts plus <c>{counter}</c> and <c>{monitor}</c>. There is deliberately no window title token in v1. Tokens are
/// case-sensitive (<c>{MM}</c> is the month, <c>{mm}</c> the minute). Anything else, including an unknown
/// <c>{token}</c>, is literal text; the result always goes through <see cref="FileNameSanitizer"/>.
/// </summary>
public static class FileNamePattern
{
    public const string Default = "{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}";

    public static IReadOnlyList<FileNameToken> Tokens { get; } =
    [
        new("{yyyy}", "year, 4 digits"),
        new("{yy}", "year, 2 digits"),
        new("{MM}", "month 01-12"),
        new("{dd}", "day 01-31"),
        new("{HH}", "hour 00-23"),
        new("{hh}", "hour 01-12"),
        new("{tt}", "AM or PM"),
        new("{mm}", "minute"),
        new("{ss}", "second"),
        new("{fff}", "millisecond"),
        new("{counter}", "increases with every saved image"),
        new("{monitor}", "monitor number (1 = primary)"),
    ];

    private static readonly HashSet<string> s_known = new(Tokens.Select(t => t.Token[1..^1]), StringComparer.Ordinal);

    /// <summary>True if the pattern uses <c>{counter}</c> (the counter is only advanced then).</summary>
    public static bool UsesCounter(string? pattern) => pattern != null && pattern.Contains("{counter}", StringComparison.Ordinal);

    /// <summary>Expands the tokens; does not sanitize (see <see cref="Render"/>).</summary>
    public static string Expand(string pattern, FileNameValues values)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var sb = new StringBuilder(pattern.Length + 16);
        int i = 0;
        while (i < pattern.Length)
        {
            char c = pattern[i];
            if (c == '{')
            {
                int close = pattern.IndexOf('}', i + 1);
                if (close > i + 1)
                {
                    var name = pattern.AsSpan(i + 1, close - i - 1);
                    if (TryFormat(name, values, sb))
                    {
                        i = close + 1;
                        continue;
                    }
                }
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>Expands and sanitizes: the base name (no extension) to save under.</summary>
    public static SanitizedName Render(string? pattern, FileNameValues values, int maxLength = FileNameSanitizer.DefaultMaxLength)
    {
        var p = string.IsNullOrWhiteSpace(pattern) ? Default : pattern;
        var result = FileNameSanitizer.Sanitize(Expand(p, values), maxLength);
        if (result.Name.Length > 0) return result;
        // Nothing usable survived (for example a pattern of only "..."): fall back to the default pattern.
        var fallback = FileNameSanitizer.Sanitize(Expand(Default, values), maxLength);
        return fallback with { Changes = [.. result.Changes, "nothing was left, so the default pattern is used"] };
    }

    /// <summary>
    /// Settings validation: unknown tokens and patterns that leave nothing after sanitizing are errors; other
    /// changes (replaced characters, a reserved name) are allowed and shown in the preview.
    /// </summary>
    public static PatternValidation Validate(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return new PatternValidation(false, "Enter a pattern, for example " + Default, []);
        var unknown = new List<string>();
        int i = 0;
        while (i < pattern.Length)
        {
            int open = pattern.IndexOf('{', i);
            if (open < 0) break;
            int close = pattern.IndexOf('}', open + 1);
            if (close < 0) break;
            var name = pattern[(open + 1)..close];
            if (!s_known.Contains(name) && name.Length > 0 && !name.Contains('{', StringComparison.Ordinal)) unknown.Add("{" + name + "}");
            i = close + 1;
        }
        if (unknown.Count > 0)
        {
            return new PatternValidation(false, $"Unknown token{(unknown.Count > 1 ? "s" : "")} {string.Join(", ", unknown.Distinct(StringComparer.Ordinal))}", unknown);
        }
        var probe = FileNameSanitizer.Sanitize(Expand(pattern, new FileNameValues(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), 1, 1)));
        if (probe.Name.Length == 0) return new PatternValidation(false, "Nothing is left of this pattern after removing characters Windows does not allow", []);
        return new PatternValidation(true, null, []);
    }

    private static bool TryFormat(ReadOnlySpan<char> name, FileNameValues v, StringBuilder sb)
    {
        var t = v.Time;
        var inv = CultureInfo.InvariantCulture;
        switch (name)
        {
            case "yyyy": sb.Append(t.Year.ToString("D4", inv)); return true;
            case "yy": sb.Append((t.Year % 100).ToString("D2", inv)); return true;
            case "MM": sb.Append(t.Month.ToString("D2", inv)); return true;
            case "dd": sb.Append(t.Day.ToString("D2", inv)); return true;
            case "HH": sb.Append(t.Hour.ToString("D2", inv)); return true;
            case "hh": sb.Append((t.Hour % 12 == 0 ? 12 : t.Hour % 12).ToString("D2", inv)); return true;
            case "tt": sb.Append(t.Hour < 12 ? "AM" : "PM"); return true;
            case "mm": sb.Append(t.Minute.ToString("D2", inv)); return true;
            case "ss": sb.Append(t.Second.ToString("D2", inv)); return true;
            case "fff": sb.Append(t.Millisecond.ToString("D3", inv)); return true;
            case "counter": sb.Append(v.Counter.ToString(inv)); return true;
            case "monitor": sb.Append(v.Monitor.ToString(inv)); return true;
            default: return false;
        }
    }
}

/// <summary>A sanitized base name and what had to change to get it (for the Settings preview).</summary>
public sealed record SanitizedName(string Name, IReadOnlyList<string> Changes)
{
    public bool Changed => Changes.Count > 0;
}

/// <summary>
/// Makes a string safe as a Windows file name (V1.md 1.5): a whitelist of letters, digits, space and <c>-_.()</c>
/// (letters and digits in any script; combining marks are kept after a letter), every other run of characters
/// becomes one <c>_</c>, leading and trailing dots and spaces are removed (Windows drops trailing ones silently, and
/// <c>.</c> / <c>..</c> are special), reserved device names (<c>CON</c>, <c>NUL.txt</c>, <c>COM1</c>...) get a
/// <c>_</c> prefix, and the length is capped. Path separators can never survive, so the result is always a single
/// name inside the target folder.
/// </summary>
public static class FileNameSanitizer
{
    /// <summary>Base name limit in UTF-16 units: leaves room for a collision suffix, the extension and a deep folder.</summary>
    public const int DefaultMaxLength = 120;

    private static readonly HashSet<string> s_reserved = BuildReserved();

    public static SanitizedName Sanitize(string? raw, int maxLength = DefaultMaxLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 8);
        var changes = new List<string>();
        if (string.IsNullOrEmpty(raw)) return new SanitizedName("", ["the name is empty"]);

        string text = raw.IsNormalized(NormalizationForm.FormC) ? raw : raw.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(text.Length);
        bool replaced = false, lastWasLetter = false, inBad = false;
        foreach (var rune in text.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(rune);
            bool space = cat == UnicodeCategory.SpaceSeparator;
            bool ok = Rune.IsLetter(rune) || Rune.IsDigit(rune) || space
                      || rune.Value is '-' or '_' or '.' or '(' or ')'
                      || (lastWasLetter && cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark);
            if (ok)
            {
                if (space)
                {
                    // Every kind of space becomes a plain space; runs collapse to one.
                    if (rune.Value != ' ') replaced = true;
                    if (sb.Length == 0 || sb[^1] != ' ') sb.Append(' ');
                    else replaced = true;
                }
                else
                {
                    sb.Append(rune.ToString());
                }
                lastWasLetter = Rune.IsLetter(rune) || (lastWasLetter && cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark);
                inBad = false;
            }
            else
            {
                replaced = true;
                if (!inBad) sb.Append('_');
                inBad = true;
                lastWasLetter = false;
            }
        }
        if (replaced) changes.Add("characters other than letters, digits, space and -_.() were replaced with _");

        string name = TrimEnds(sb.ToString(), changes);
        if (name.Length > maxLength)
        {
            name = Truncate(name, maxLength);
            changes.Add($"shortened to {maxLength} characters");
            name = TrimEnds(name, changes);
        }
        if (name.Length > 0 && IsReserved(name))
        {
            changes.Add($"'{name}' is a reserved device name in Windows, so it gets a _ prefix");
            name = "_" + name;
            if (name.Length > maxLength) name = Truncate(name, maxLength);
        }
        if (name.Length == 0) changes.Add("nothing usable is left");
        return new SanitizedName(name, changes);
    }

    /// <summary>True for CON, PRN, AUX, NUL, COM0-9, LPT0-9 (also with superscript digits), with or without an extension.</summary>
    public static bool IsReserved(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        var stem = (dot >= 0 ? name[..dot] : name).TrimEnd(' ');
        return s_reserved.Contains(stem.ToUpperInvariant());
    }

    private static string TrimEnds(string s, List<string> changes)
    {
        var t = s.Trim(' ', '.');
        if (t.Length != s.Length && !changes.Contains(TrimNote)) changes.Add(TrimNote);
        return t;
    }

    private const string TrimNote = "leading and trailing dots and spaces were removed";

    /// <summary>Cuts to at most <paramref name="max"/> UTF-16 units without splitting a surrogate pair.</summary>
    private static string Truncate(string s, int max)
    {
        if (s.Length <= max) return s;
        int cut = max;
        if (char.IsLowSurrogate(s[cut]) && cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
        return s[..cut];
    }

    private static HashSet<string> BuildReserved()
    {
        var set = new HashSet<string>(StringComparer.Ordinal) { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" };
        foreach (var d in "0123456789¹²³")
        {
            set.Add("COM" + d);
            set.Add("LPT" + d);
        }
        return set;
    }
}
