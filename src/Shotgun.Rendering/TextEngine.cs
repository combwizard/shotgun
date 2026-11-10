using System.Globalization;
using System.Runtime.InteropServices;
using Shotgun.Core.Imaging;
using Shotgun.Core.Settings;
using SkiaSharp;
using HB = HarfBuzzSharp;

namespace Shotgun.Rendering;

/// <summary>One shaped run: glyphs of one typeface, positioned relative to the layout origin (baseline included).</summary>
internal sealed record GlyphRun(SKTypeface Typeface, float Size, ushort[] Glyphs, SKPoint[] Positions);

/// <summary>A laid-out text: lines of glyph runs plus the caret information the editor needs.</summary>
internal sealed class TextLayout
{
    public TextLayout(IReadOnlyList<GlyphRun> runs, TextLayoutInfo info, SKRect inkBounds)
    {
        Runs = runs;
        Info = info;
        InkBounds = inkBounds;
    }

    public IReadOnlyList<GlyphRun> Runs { get; }

    public TextLayoutInfo Info { get; }

    /// <summary>Union of the glyphs' ink, relative to the layout origin (may extend outside the line boxes).</summary>
    public SKRect InkBounds { get; }
}

/// <summary>
/// Annotation text (V1.md 2.3): HarfBuzz shaping, Segoe UI Variable (Display, Semibold), and per-character fallback
/// through the system font manager for CJK, emoji and anything else the primary font lacks. Text is segmented into
/// text elements (grapheme clusters), each assigned a typeface; consecutive elements with the same typeface form a
/// run that HarfBuzz shapes in one go (ligatures, kerning, emoji ZWJ sequences, skin tones).
///
/// Skia draws named instances of variable fonts, but a HarfBuzz face built from the font tables shapes the default
/// instance (HarfBuzzSharp exposes no variation coordinates). So glyph ids, clusters and positioning adjustments
/// (kerning, mark offsets) come from HarfBuzz, and the base advance of every glyph from Skia for the instance it
/// actually draws: advance = Skia width + (HarfBuzz advance - HarfBuzz nominal advance).
///
/// HarfBuzz faces read individual tables on demand (cmap, GSUB, GPOS, hmtx...) instead of the whole font file, which
/// keeps a 20 MB CJK fallback font out of private memory. Layouts are cached (small LRU). Thread-safe.
/// </summary>
public sealed class TextEngine : ITextMeasurer, IDisposable
{
    public const string PrimaryFamily = "Segoe UI Variable Display";
    public const string FallbackPrimaryFamily = "Segoe UI";
    public const string EmojiFamily = "Segoe UI Emoji";
    private const int CacheSize = 64;

    private readonly object _lock = new();
    private readonly SKFontManager _fonts = SKFontManager.Default;
    private readonly SKFontStyle _style = new(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
    private readonly SKTypeface _primary;
    private readonly SKTypeface? _emoji;
    private readonly string[]? _bcp47;
    private readonly Dictionary<string, SKTypeface> _typefaces = new(StringComparer.Ordinal);
    private readonly Dictionary<SKTypeface, Shaper> _shapers = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string, float), TextLayout> _cache = [];
    private readonly LinkedList<(string, float)> _lru = new();
    private bool _disposed;

    public TextEngine()
    {
        _primary = _fonts.MatchFamily(PrimaryFamily, _style) ?? _fonts.MatchFamily(FallbackPrimaryFamily, _style) ?? SKTypeface.Default;
        _emoji = _fonts.MatchFamily(EmojiFamily, SKFontStyle.Normal);
        if (_emoji != null && !string.Equals(_emoji.FamilyName, EmojiFamily, StringComparison.OrdinalIgnoreCase)) _emoji = null;
        var lang = CultureInfo.CurrentUICulture.Name;
        _bcp47 = string.IsNullOrEmpty(lang) ? null : [lang];
        Remember(_primary);
    }

    /// <summary>Family the primary typeface resolved to (diagnostics).</summary>
    public string PrimaryFamilyName => _primary.FamilyName;

    public TextLayoutInfo Measure(string text, StrokeSize size, double unitScale) =>
        Layout(text, (float)Core.Editor.StyleMetrics.FontSize(size, unitScale)).Info;

    /// <summary>Lays out <paramref name="text"/> at <paramref name="size"/> px. Cached; the result is immutable.</summary>
    internal TextLayout Layout(string text, float size)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var key = (text, size);
            if (_cache.TryGetValue(key, out var hit))
            {
                _lru.Remove(key);
                _lru.AddFirst(key);
                return hit;
            }
            var layout = Build(text, size);
            _cache[key] = layout;
            _lru.AddFirst(key);
            if (_lru.Count > CacheSize)
            {
                var old = _lru.Last!.Value;
                _lru.RemoveLast();
                _cache.Remove(old);
            }
            return layout;
        }
    }

    /// <summary>Line height and baseline offset for a size (primary font metrics; every line has the same height).</summary>
    internal (float LineHeight, float Ascent) LineMetrics(float size)
    {
        using var font = NewFont(_primary, size);
        var m = font.Metrics;
        float ascent = -m.Ascent, descent = m.Descent;
        return (MathF.Ceiling(ascent + descent + Math.Max(0, m.Leading)), ascent);
    }

    private TextLayout Build(string text, float size)
    {
        var (lineHeight, ascent) = LineMetrics(size);
        var runs = new List<GlyphRun>();
        var lines = new List<TextLineInfo>();
        var ink = SKRect.Empty;
        double maxWidth = 0;
        int lineStart = 0;
        int lineIndex = 0;
        while (true)
        {
            int nl = text.IndexOf('\n', lineStart);
            int lineEnd = nl < 0 ? text.Length : nl;
            float top = lineIndex * lineHeight, baseline = top + ascent;
            var (caretIdx, caretX, width) = LayOutLine(text, lineStart, lineEnd, size, baseline, runs, ref ink);
            lines.Add(new TextLineInfo(lineStart, lineEnd - lineStart, top, lineHeight, width, caretIdx, caretX));
            maxWidth = Math.Max(maxWidth, width);
            lineIndex++;
            if (nl < 0) break;
            lineStart = nl + 1;
        }
        var info = new TextLayoutInfo(lines, maxWidth, lineIndex * lineHeight) { Ink = ink.IsEmpty ? null : (ink.Left, ink.Top, ink.Right, ink.Bottom) };
        return new TextLayout(runs, info, ink);
    }

    /// <summary>Shapes one line into runs; returns its caret stops and advance width.</summary>
    private (List<int> CaretIdx, List<double> CaretX, double Width) LayOutLine(string text, int start, int end, float size, float baseline, List<GlyphRun> runs, ref SKRect ink)
    {
        var caretIdx = new List<int> { start };
        var caretX = new List<double> { 0 };
        float pen = 0;
        int i = start;
        while (i < end)
        {
            // Collect consecutive text elements that resolve to the same typeface.
            var tf = TypefaceFor(text, i, end, out int elemLen);
            var boundaries = new List<int> { i + elemLen };
            int runEnd = i + elemLen;
            while (runEnd < end)
            {
                var next = TypefaceFor(text, runEnd, end, out int len);
                if (!ReferenceEquals(next, tf)) break;
                runEnd += len;
                boundaries.Add(runEnd);
            }
            float runStartPen = pen;
            pen = ShapeRun(text, i, runEnd, tf, size, baseline, pen, runs, ref ink, out var clusterX);
            // Caret x at each text-element boundary: the pen position after every glyph whose cluster precedes it.
            foreach (int b in boundaries)
            {
                caretIdx.Add(b);
                caretX.Add(b >= runEnd ? pen : runStartPen + clusterX(b));
            }
            i = runEnd;
        }
        return (caretIdx, caretX, pen);
    }

    private float ShapeRun(string text, int start, int end, SKTypeface tf, float size, float baseline, float pen, List<GlyphRun> runs, ref SKRect ink, out Func<int, float> caretOffset)
    {
        var shaper = ShaperFor(tf);
        using var buffer = new HB.Buffer();
        buffer.AddUtf16(text, start, end - start);
        buffer.GuessSegmentProperties();
        shaper.Font.Shape(buffer);
        var infos = buffer.GetGlyphInfoSpan();
        var positions = buffer.GetGlyphPositionSpan();
        int n = infos.Length;
        var glyphs = new ushort[n];
        for (int g = 0; g < n; g++) glyphs[g] = (ushort)infos[g].Codepoint;
        using var font = NewFont(tf, size);
        var widths = new float[n];
        var bounds = new SKRect[n];
        font.GetGlyphWidths(glyphs, widths, bounds);
        float k = size / shaper.UnitsPerEm;
        var pts = new SKPoint[n];
        var clusters = new int[n];
        var advances = new float[n];
        float x = pen;
        for (int g = 0; g < n; g++)
        {
            pts[g] = new SKPoint(x + positions[g].XOffset * k, baseline - positions[g].YOffset * k);
            int nominal = shaper.Font.GetHorizontalGlyphAdvance(infos[g].Codepoint);
            float adv = widths[g] + (positions[g].XAdvance - nominal) * k;
            advances[g] = adv;
            clusters[g] = (int)infos[g].Cluster;
            x += adv;
        }
        if (n > 0)
        {
            for (int g = 0; g < n; g++)
            {
                if (bounds[g].IsEmpty) continue;
                var b = bounds[g];
                b.Offset(pts[g]);
                ink = ink.IsEmpty ? b : SKRect.Union(ink, b);
            }
            runs.Add(new GlyphRun(tf, size, glyphs, pts));
        }
        float runPen = pen;
        caretOffset = boundary =>
        {
            // Sum of advances of glyphs whose cluster lies before the boundary (LTR runs).
            float off = 0;
            for (int g = 0; g < n; g++)
            {
                if (clusters[g] < boundary) off += advances[g];
            }
            return off;
        };
        return x;
    }

    /// <summary>The typeface for the text element at <paramref name="index"/>; <paramref name="length"/> = its length in chars.</summary>
    private SKTypeface TypefaceFor(string text, int index, int end, out int length)
    {
        length = Math.Max(1, Math.Min(end - index, StringInfo.GetNextTextElementLength(text, index)));
        bool emoji = false;
        bool primaryHasAll = true;
        int first = -1;
        for (int j = index; j < index + length; j++)
        {
            int cp = CodePointAt(text, j, out bool pair);
            if (pair) j++;
            if (first < 0) first = cp;
            if (cp is 0xFE0F or 0x200D or 0x20E3 || cp is >= 0x1F000 and <= 0x1FAFF || cp is >= 0xE0020 and <= 0xE007F) emoji = true;
            if (IsInvisibleJoiner(cp)) continue;
            if (_primary.GetGlyph(cp) == 0) primaryHasAll = false;
        }
        if (emoji && _emoji != null && first >= 0 && _emoji.GetGlyph(first) != 0) return _emoji;
        if (primaryHasAll || first < 0) return _primary;
        var fallback = _fonts.MatchCharacter(_primary.FamilyName, _style, _bcp47, first);
        if (fallback == null) return _primary;
        return Remember(fallback);
    }

    /// <summary>Code point at <paramref name="index"/>; a lone surrogate is returned as itself.</summary>
    private static int CodePointAt(string s, int index, out bool pair)
    {
        pair = index + 1 < s.Length && char.IsHighSurrogate(s[index]) && char.IsLowSurrogate(s[index + 1]);
        return pair ? char.ConvertToUtf32(s[index], s[index + 1]) : s[index];
    }

    private static bool IsInvisibleJoiner(int cp) => cp is 0x200C or 0x200D or 0xFE0E or 0xFE0F || cp is >= 0x1F3FB and <= 0x1F3FF || cp is >= 0xE0020 and <= 0xE007F;

    /// <summary>One SKTypeface per family + style, so shapers are shared.</summary>
    private SKTypeface Remember(SKTypeface tf)
    {
        var key = $"{tf.FamilyName}|{tf.FontWeight}|{tf.FontWidth}|{tf.FontSlant}";
        if (_typefaces.TryGetValue(key, out var known))
        {
            if (!ReferenceEquals(known, tf)) tf.Dispose();
            return known;
        }
        _typefaces[key] = tf;
        return tf;
    }

    private Shaper ShaperFor(SKTypeface tf)
    {
        if (!_shapers.TryGetValue(tf, out var s))
        {
            s = new Shaper(tf);
            _shapers[tf] = s;
        }
        return s;
    }

    internal static SKFont NewFont(SKTypeface tf, float size) => new(tf, size)
    {
        Subpixel = true,
        Edging = SKFontEdging.Antialias, // greyscale: LCD subpixel AA would put colour fringes into the exported image
        Hinting = SKFontHinting.None,
        LinearMetrics = true,
    };

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var s in _shapers.Values) s.Dispose();
            _shapers.Clear();
            foreach (var t in _typefaces.Values) t.Dispose();
            _typefaces.Clear();
            _emoji?.Dispose();
            _cache.Clear();
        }
    }

    /// <summary>A HarfBuzz font over one typeface, built from its tables on demand.</summary>
    private sealed class Shaper : IDisposable
    {
        private readonly HB.Face _face;

        public Shaper(SKTypeface tf)
        {
            _face = new HB.Face((_, tag) =>
            {
                if (!tf.TryGetTableData((uint)tag, out var data) || data == null || data.Length == 0) return null;
                var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
                return new HB.Blob(handle.AddrOfPinnedObject(), data.Length, HB.MemoryMode.ReadOnly, () => handle.Free());
            });
            UnitsPerEm = tf.UnitsPerEm > 0 ? tf.UnitsPerEm : 2048;
            _face.UnitsPerEm = UnitsPerEm;
            Font = new HB.Font(_face);
            Font.SetFunctionsOpenType();
            Font.SetScale(UnitsPerEm, UnitsPerEm);
        }

        public HB.Font Font { get; }

        public int UnitsPerEm { get; }

        public void Dispose()
        {
            Font.Dispose();
            _face.Dispose();
        }
    }
}
