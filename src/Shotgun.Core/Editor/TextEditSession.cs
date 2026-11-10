using System.Globalization;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;

namespace Shotgun.Core.Editor;

/// <summary>
/// The text being typed into a text annotation (V1.md 1.4: caret, Unicode, IME, Enter commits, Shift+Enter new line).
/// UI-agnostic: the editor feeds it typed text, IME composition (preedit) and editing keys; the controller previews
/// <see cref="ToAnnotation"/> through the renderer. The caret always sits on a text-element (grapheme cluster)
/// boundary, so emoji sequences and combining marks move and delete as one character.
/// </summary>
public sealed class TextEditSession
{
    public TextEditSession(long id, PointD origin, AnnotationStyle style, TextAnnotation? original)
    {
        ArgumentNullException.ThrowIfNull(style);
        Id = id;
        Origin = origin;
        Style = style;
        Original = original;
        Text = original?.Text ?? "";
        Caret = Text.Length;
    }

    public long Id { get; }

    public PointD Origin { get; }

    public AnnotationStyle Style { get; set; }

    /// <summary>The annotation being edited (double-click with Select), or null for a new one.</summary>
    public TextAnnotation? Original { get; }

    /// <summary>Committed characters (without the IME composition).</summary>
    public string Text { get; private set; }

    /// <summary>Caret index into <see cref="Text"/>.</summary>
    public int Caret { get; private set; }

    /// <summary>IME composition shown at the caret, not yet committed ("" when none).</summary>
    public string Preedit { get; private set; } = "";

    /// <summary>Caret position inside the composition.</summary>
    public int PreeditCursor { get; private set; }

    /// <summary>What is shown: the text with the composition inserted at the caret.</summary>
    public string DisplayText => Preedit.Length == 0 ? Text : Text.Insert(Caret, Preedit);

    /// <summary>Caret index into <see cref="DisplayText"/>.</summary>
    public int DisplayCaret => Caret + PreeditCursor;

    public TextAnnotation ToAnnotation() => new(Id, Style, Origin, DisplayText);

    /// <summary>Inserts typed or committed IME text at the caret (control characters other than '\n' are dropped; CR/LF normalised).</summary>
    public void Insert(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var clean = Sanitize(text);
        Preedit = "";
        PreeditCursor = 0;
        if (clean.Length == 0) return;
        Text = Text.Insert(Caret, clean);
        Caret += clean.Length;
    }

    public void NewLine() => Insert("\n");

    /// <summary>
    /// Turns the IME composition into typed text (at the caret), as if the IME had committed it: what the user sees
    /// is what is kept when the edit ends while a composition is open.
    /// </summary>
    public void CompletePreedit()
    {
        if (Preedit.Length == 0) return;
        Insert(Preedit);
    }

    /// <summary>Sets (or clears, with null / "") the IME composition.</summary>
    public void SetPreedit(string? text, int? cursor)
    {
        Preedit = Sanitize(text ?? "").Replace("\n", "", StringComparison.Ordinal);
        PreeditCursor = Math.Clamp(cursor ?? Preedit.Length, 0, Preedit.Length);
    }

    public void Backspace(bool word = false)
    {
        if (Caret == 0) return;
        int from = word ? PreviousWord(Caret) : PreviousBoundary(Caret);
        Text = Text.Remove(from, Caret - from);
        Caret = from;
    }

    public void Delete(bool word = false)
    {
        if (Caret >= Text.Length) return;
        int to = word ? NextWord(Caret) : NextBoundary(Caret);
        Text = Text.Remove(Caret, to - Caret);
    }

    public void MoveLeft(bool word = false) => Caret = word ? PreviousWord(Caret) : PreviousBoundary(Caret);

    public void MoveRight(bool word = false) => Caret = word ? NextWord(Caret) : NextBoundary(Caret);

    public void Home() => Caret = Caret == 0 ? 0 : Text.LastIndexOf('\n', Caret - 1) + 1;

    public void End()
    {
        int nl = Text.IndexOf('\n', Caret);
        Caret = nl < 0 ? Text.Length : nl;
    }

    /// <summary>Moves the caret one line up (-1) or down (+1), keeping its x as well as the layout allows.</summary>
    public void MoveVertical(int direction, TextLayoutInfo layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (Preedit.Length != 0) return;
        int line = layout.LineOf(Caret);
        int target = line + Math.Sign(direction);
        if (target < 0)
        {
            Caret = 0;
            return;
        }
        if (target >= layout.Lines.Count)
        {
            Caret = Text.Length;
            return;
        }
        var (x, _, _) = layout.Caret(Caret);
        var tl = layout.Lines[target];
        Caret = Math.Min(layout.HitTest(new PointD(x, tl.Top + tl.Height / 2)), Text.Length);
    }

    /// <summary>Places the caret at a layout-relative point (click inside the text being edited).</summary>
    public void PlaceCaret(PointD local, TextLayoutInfo layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (Preedit.Length != 0) return;
        Caret = Math.Clamp(layout.HitTest(local), 0, Text.Length);
    }

    private int PreviousBoundary(int index)
    {
        if (index <= 0) return 0;
        int prev = 0;
        int i = 0;
        while (i < index)
        {
            prev = i;
            i += Math.Max(1, StringInfo.GetNextTextElementLength(Text, i));
        }
        return prev;
    }

    private int NextBoundary(int index) =>
        index >= Text.Length ? Text.Length : Math.Min(Text.Length, index + Math.Max(1, StringInfo.GetNextTextElementLength(Text, index)));

    private int PreviousWord(int index)
    {
        int i = index;
        while (i > 0 && char.IsWhiteSpace(Text[i - 1]) && Text[i - 1] != '\n') i = PreviousBoundary(i);
        if (i > 0 && Text[i - 1] == '\n') return i == index ? i - 1 : i;
        while (i > 0 && !char.IsWhiteSpace(Text[i - 1])) i = PreviousBoundary(i);
        return i;
    }

    private int NextWord(int index)
    {
        int i = index;
        if (i < Text.Length && Text[i] == '\n') return i + 1;
        while (i < Text.Length && !char.IsWhiteSpace(Text[i])) i = NextBoundary(i);
        while (i < Text.Length && char.IsWhiteSpace(Text[i]) && Text[i] != '\n') i = NextBoundary(i);
        return i;
    }

    private const char LineSeparator = (char)0x2028, ParagraphSeparator = (char)0x2029;

    private static string Sanitize(string s)
    {
        if (s.Length == 0) return s;
        s = s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (!s.Any(c => (char.IsControl(c) && c != '\n') || c is LineSeparator or ParagraphSeparator)) return s;
        return new string(s.Where(c => !(char.IsControl(c) && c != '\n')).Select(c => c is LineSeparator or ParagraphSeparator ? '\n' : c).ToArray());
    }
}
