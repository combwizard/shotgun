using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Shotgun.Core.Geometry;

namespace Shotgun.Core.Imaging;

/// <summary>
/// HDR (scRGB float16, the format Desktop Duplication delivers for an HDR output) to 8-bit sRGB (V1.md 2.4).
/// <para>
/// Input is linear scRGB: Rec. 709 primaries, 1.0 = 80 nits, values above 1 brighter, negative values outside the
/// sRGB gamut. Windows composes SDR content on an HDR output at the SDR white level W (nits), so SDR white arrives as
/// W / 80. Each pixel is normalized by 80 / W, which turns SDR content back into linear sRGB in [0, 1].
/// </para>
/// <para>
/// Then, per pixel: (1) out-of-gamut colours (a negative channel) are desaturated towards their own luminance until
/// the smallest channel is 0, which keeps hue and luminance; (2) the largest channel m goes through a curve f that is
/// the identity up to SDR white (<see cref="Knee"/> = 1) and 1 above it; the pixel is scaled by f(m) / m, so a
/// highlight keeps its channel ratios (hue and saturation) where per-channel clipping would turn a bright orange
/// yellow; (3) sRGB encoding.
/// </para>
/// <para>
/// An sRGB image has no headroom above SDR white: there is nothing to roll off into. A knee below white (0.985 before)
/// only bent SDR content itself, and SDR white, the most common pixel of a desktop, came out as 254 instead of 255.
/// With the knee at white, SDR content is a straight sRGB encoding (exact up to rounding) and every highlight is the
/// brightest colour of its hue.
/// </para>
/// <para>
/// SDR white is W / 80 only as closely as a half can hold it, and the nearest half can lie above it: at 264 nits
/// 3.3 is held as 3.2988 or 3.3008, depending on how the GPU rounds (one tested GPU delivers 3.2988). Pixels up to
/// <see cref="SdrLimit"/> (white plus <see cref="WhiteTolerance"/>) are therefore SDR content, encoded as they are
/// and clamped at white, not highlights to rescale. All of these, the overwhelming majority of a desktop, take the
/// fast path: one table lookup per channel, indexed by the half's bit pattern. Only real highlights and
/// out-of-gamut colours take the per-pixel path.
/// </para>
/// <para>
/// The conversion loop runs on up to one thread per row band, millions of pixels per capture. It is compiled fully
/// optimized on first use and never re-tiered (<see cref="MethodImplOptions.AggressiveOptimization"/>), and its
/// per-pixel work calls nothing that tiers on its own: a per-pixel call into a method that was being call-counted or
/// PGO-instrumented made every capture after the first about 10x slower, with 15 threads updating the same counters
/// (FRICTION P6-3, issue #32).
/// </para>
/// </summary>
public sealed class HdrToneMapper
{
    /// <summary>Normalized linear level above which the largest channel is held at 1: SDR white (see the class remarks).</summary>
    public const double Knee = 1.0;

    /// <summary>
    /// Relative precision margin above SDR white that still counts as SDR white: 2^-10, one half step at the top of a
    /// binade (a half holds W / 80 to within half of that).
    /// </summary>
    public const double WhiteTolerance = 1.0 / 1024;

    /// <summary>Largest normalized level that is SDR content (passed through, clamped at 1): <see cref="Knee"/> plus <see cref="WhiteTolerance"/>.</summary>
    public const float SdrLimit = 1f + 1f / 1024;

    /// <summary>scRGB: 1.0 is 80 nits.</summary>
    public const double ScRgbReferenceNits = 80;

    /// <summary>Used when the output does not report a peak luminance (or reports one below its SDR white).</summary>
    public const double DefaultPeakNits = 1000;

    private const float LumaR = 0.2126f, LumaG = 0.7152f, LumaB = 0.0722f;

    private static readonly ConcurrentDictionary<(double, double), HdrToneMapper> s_cache = new();
    private static readonly Lazy<byte[]> s_encodeLinearHalf = new(BuildLinearEncodeTable);

    private readonly byte[] _fast;      // half bits -> sRGB code of min(1, half * 80 / W); valid below _limitBits
    private readonly byte[] _encode;    // linear half bits -> sRGB code (shared by every mapper)
    private readonly ushort _limitBits; // first half pattern above SdrLimit (in scRGB units): the per-pixel path starts here
    private readonly float _scale;      // 80 / W
    private readonly double _peak;      // P, peak / W (> 1)

    public HdrToneMapper(double sdrWhiteNits, double peakNits)
    {
        if (!double.IsFinite(sdrWhiteNits) || sdrWhiteNits <= 0) sdrWhiteNits = ScRgbReferenceNits;
        SdrWhiteNits = sdrWhiteNits;
        if (!double.IsFinite(peakNits) || peakNits <= sdrWhiteNits * 1.05) peakNits = Math.Max(DefaultPeakNits, sdrWhiteNits * 4);
        PeakNits = peakNits;
        _peak = peakNits / sdrWhiteNits;
        _scale = (float)(ScRgbReferenceNits / sdrWhiteNits);
        _encode = s_encodeLinearHalf.Value;

        // Every positive finite half whose normalized value is SDR content (bit order is numeric order there). The test
        // is MapLinear's own float expression, so the table and the per-pixel path agree on the boundary.
        _fast = new byte[65536];
        ushort k = 0;
        for (; k < HalfFloat.PositiveInfinityBits; k++)
        {
            float v = HalfFloat.ToSingle(k) * _scale;
            if (!(v <= SdrLimit)) break;
            _fast[k] = EncodeToByte(v); // clamps at 1: everything within the margin above white is 255
        }
        _limitBits = k;
    }

    /// <summary>A shared mapper for these levels (tables are built once per distinct pair).</summary>
    public static HdrToneMapper For(double sdrWhiteNits, double peakNits) =>
        s_cache.GetOrAdd((Math.Round(sdrWhiteNits, 2), Math.Round(peakNits, 1)), key => new HdrToneMapper(key.Item1, key.Item2));

    public double SdrWhiteNits { get; }

    public double PeakNits { get; }

    /// <summary>Peak luminance relative to SDR white (the input level that maps to 1.0).</summary>
    public double PeakRatio => _peak;

    /// <summary>True when a channel with these half bits takes the table (fast) path; a pixel does when all three do.</summary>
    public bool IsFastChannel(ushort half) => half < _limitBits;

    /// <summary>
    /// The highlight curve on the normalized largest channel m (SDR white = 1): identity up to <see cref="Knee"/>, 1.0
    /// above it. Monotonic, never above 1, 0 for NaN or negative input. (<see cref="PeakRatio"/> is reported for
    /// diagnostics; an 8-bit sRGB result has no levels above white to spread highlights over.)
    /// </summary>
    public static double Curve(double m)
    {
        if (!(m > 0)) return 0; // NaN, zero, negative
        return m <= Knee ? m : 1;
    }

    /// <summary>
    /// One pixel: linear scRGB in, linear sRGB in [0, 1] out (before encoding). Gamut mapping towards luminance,
    /// then the hue-preserving highlight curve. NaN becomes 0, +Infinity the peak. A pixel whose largest channel is
    /// at most <see cref="SdrLimit"/> is SDR content: passed through, clamped at 1.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public (float R, float G, float B) MapLinear(float r, float g, float b)
    {
        r = Sanitize(r) * _scale;
        g = Sanitize(g) * _scale;
        b = Sanitize(b) * _scale;
        float min = MathF.Min(r, MathF.Min(g, b));
        if (min < 0)
        {
            float y = LumaR * r + LumaG * g + LumaB * b;
            if (!(y > 0)) return (0, 0, 0);
            float s = y / (y - min); // pulls the smallest channel to exactly 0
            r = MathF.Max(0, y + (r - y) * s);
            g = MathF.Max(0, y + (g - y) * s);
            b = MathF.Max(0, y + (b - y) * s);
        }
        float m = MathF.Max(r, MathF.Max(g, b));
        if (m <= SdrLimit) return (MathF.Min(1, r), MathF.Min(1, g), MathF.Min(1, b));
        float k = (float)(1.0 / m); // Curve(m) / m, written out: m is above the knee here (no call per pixel)
        return (MathF.Min(1, r * k), MathF.Min(1, g * k), MathF.Min(1, b * k));
    }

    /// <summary>One RGBA16F pixel (half bit patterns) to opaque 0xAARRGGBB.</summary>
    public uint MapPixel(ushort r, ushort g, ushort b)
    {
        if (r < _limitBits && g < _limitBits && b < _limitBits)
        {
            return 0xFF000000u | (uint)_fast[r] << 16 | (uint)_fast[g] << 8 | _fast[b];
        }
        return MapSlow(r, g, b);
    }

    // Out of line (keeps the conversion loop small) and never re-tiered: see the class remarks.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private uint MapSlow(ushort r, ushort g, ushort b)
    {
        var (lr, lg, lb) = MapLinear(HalfFloat.ToSingle(r), HalfFloat.ToSingle(g), HalfFloat.ToSingle(b));
        var enc = _encode;
        return 0xFF000000u | (uint)enc[HalfFloat.FromSingle(lr)] << 16 | (uint)enc[HalfFloat.FromSingle(lg)] << 8 | enc[HalfFloat.FromSingle(lb)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Sanitize(float v) => float.IsNaN(v) ? 0 : float.IsPositiveInfinity(v) ? 65504f : float.IsNegativeInfinity(v) ? -65504f : v;

    /// <summary>
    /// Converts rows <paramref name="y0"/>..<paramref name="y1"/> (desktop orientation) of an RGBA16F surface into
    /// <paramref name="dst"/> at <paramref name="at"/>, turning a rotated surface upright. Returns how many pixels took
    /// the per-pixel (highlight or out-of-gamut) path.
    /// </summary>
    /// <param name="surface">First byte of the surface (8 bytes per pixel: R, G, B, A halves).</param>
    /// <param name="pitch">Bytes per surface row.</param>
    /// <param name="desktop">Upright size; the surface is <see cref="RotationMapping.SurfaceSize"/> of it.</param>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public unsafe long ConvertRows(nint surface, int pitch, PxSize desktop, SurfaceRotation rotation, PixelBuffer dst, PxPoint at, int y0, int y1)
    {
        ArgumentNullException.ThrowIfNull(dst);
        SurfaceCopy.CheckTarget(dst, at, desktop, y0, y1);
        byte* sBase = (byte*)surface;
        byte* dBase = (byte*)dst.Address;
        long slow = 0;
        ushort limit = _limitBits;
        fixed (byte* fast = _fast)
        {
            for (int y = y0; y < y1; y++)
            {
                var (start, step) = RotationMapping.RowWalk(rotation, desktop, y, pitch, 8);
                byte* s = sBase + start;
                uint* d = (uint*)(dBase + (long)(at.Y + y) * dst.Stride + (long)at.X * 4);
                for (int x = 0; x < desktop.Width; x++, s += step)
                {
                    ushort* px = (ushort*)s;
                    ushort r = px[0], g = px[1], b = px[2];
                    if (r < limit && g < limit && b < limit)
                    {
                        d[x] = 0xFF000000u | (uint)fast[r] << 16 | (uint)fast[g] << 8 | fast[b];
                    }
                    else
                    {
                        slow++;
                        d[x] = MapSlow(r, g, b);
                    }
                }
            }
        }
        return slow;
    }

    /// <summary>
    /// <see cref="ConvertRows"/> for the whole surface, split into row bands over the thread pool. Returns how many
    /// pixels took the per-pixel (highlight or out-of-gamut) path.
    /// </summary>
    public long Convert(nint surface, int pitch, PxSize desktop, SurfaceRotation rotation, PixelBuffer dst, PxPoint at, int maxParallelism = -1)
    {
        long slow = 0;
        SurfaceCopy.ForEachBand(desktop.Height, maxParallelism, (y0, y1) =>
        {
            long n = ConvertRows(surface, pitch, desktop, rotation, dst, at, y0, y1);
            if (n != 0) Interlocked.Add(ref slow, n);
        });
        return slow;
    }

    /// <summary>sRGB transfer function (IEC 61966-2-1), linear [0, 1] to encoded [0, 1]; clamps.</summary>
    public static double EncodeSrgb(double c)
    {
        if (!(c > 0)) return 0;
        if (c >= 1) return 1;
        return c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
    }

    /// <summary>Inverse sRGB transfer function, encoded [0, 1] to linear.</summary>
    public static double DecodeSrgb(double e) => e <= 0.04045 ? e / 12.92 : Math.Pow((e + 0.055) / 1.055, 2.4);

    public static byte EncodeToByte(double linear) => (byte)Math.Clamp((int)Math.Round(EncodeSrgb(linear) * 255, MidpointRounding.AwayFromZero), 0, 255);

    private static byte[] BuildLinearEncodeTable()
    {
        var t = new byte[65536];
        for (int h = 0; h < 65536; h++)
        {
            float v = HalfFloat.ToSingle((ushort)h);
            t[h] = float.IsNaN(v) ? (byte)0 : EncodeToByte(v);
        }
        return t;
    }
}
