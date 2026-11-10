using System.Collections.Concurrent;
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
/// the smallest channel is 0, which keeps hue and luminance; (2) the largest channel m is passed through a curve f
/// that is the identity up to the knee <see cref="Knee"/> and above it rolls off smoothly (C1 at the knee,
/// monotonic) to reach 1.0 exactly at the output's peak luminance; the pixel is scaled by f(m) / m, so channel ratios
/// (hue and saturation) are kept, where per-channel clipping would turn a bright orange yellow; (3) sRGB encoding.
/// </para>
/// <para>
/// An sRGB image has no headroom above SDR white, so the roll-off has very little room: the knee is chosen so that
/// anything at or below SDR white leaves within ±1 code value of a straight sRGB encoding (it is 0.84 codes at
/// most, before rounding), and every highlight lands in the top code values. SDR pixels, the overwhelming majority
/// of a desktop, take a fast path: one table lookup per channel, indexed by the half's bit pattern.
/// </para>
/// </summary>
public sealed class HdrToneMapper
{
    /// <summary>Normalized linear level where the roll-off starts (see the class remarks for why so high).</summary>
    public const double Knee = 0.985;

    /// <summary>scRGB: 1.0 is 80 nits.</summary>
    public const double ScRgbReferenceNits = 80;

    /// <summary>Used when the output does not report a peak luminance (or reports one below its SDR white).</summary>
    public const double DefaultPeakNits = 1000;

    private const float LumaR = 0.2126f, LumaG = 0.7152f, LumaB = 0.0722f;

    private static readonly ConcurrentDictionary<(double, double), HdrToneMapper> s_cache = new();
    private static readonly Lazy<byte[]> s_encodeLinearHalf = new(BuildLinearEncodeTable);

    private readonly byte[] _fast;      // half bits -> sRGB code of (half * 80 / W); valid below _kneeBits
    private readonly ushort _kneeBits;  // first half pattern at or above the knee (in scRGB units)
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

        // The smallest half whose normalized value reaches the knee: everything below it is on the identity part of
        // the curve (and positive, finite: bit order is numeric order there).
        float kneeScRgb = (float)(Knee / _scale);
        ushort k = HalfFloat.FromSingle(kneeScRgb);
        while (k > 0 && HalfFloat.ToSingle((ushort)(k - 1)) * _scale >= Knee) k--;
        while (HalfFloat.ToSingle(k) * _scale < Knee) k++;
        _kneeBits = k;

        _fast = new byte[65536];
        for (int h = 0; h < _kneeBits; h++) _fast[h] = EncodeToByte(HalfFloat.ToSingle((ushort)h) * _scale);
    }

    /// <summary>A shared mapper for these levels (tables are built once per distinct pair).</summary>
    public static HdrToneMapper For(double sdrWhiteNits, double peakNits) =>
        s_cache.GetOrAdd((Math.Round(sdrWhiteNits, 2), Math.Round(peakNits, 1)), key => new HdrToneMapper(key.Item1, key.Item2));

    public double SdrWhiteNits { get; }

    public double PeakNits { get; }

    /// <summary>Peak luminance relative to SDR white (the input level that maps to 1.0).</summary>
    public double PeakRatio => _peak;

    /// <summary>
    /// The highlight curve on the normalized largest channel m (SDR white = 1): identity up to <see cref="Knee"/>,
    /// then an extended-Reinhard roll-off with slope 1 at the knee that reaches 1.0 at <see cref="PeakRatio"/>; 1.0
    /// beyond. Monotonic, never above 1, 0 for NaN or negative input.
    /// </summary>
    public double Curve(double m)
    {
        if (!(m > 0)) return 0; // NaN, zero, negative
        if (m <= Knee) return m;
        if (m >= _peak) return 1;
        double t = (m - Knee) / (1 - Knee);
        double T = (_peak - Knee) / (1 - Knee);
        double h = t * (1 + t / (T * T)) / (1 + t);
        return Math.Min(1, Knee + (1 - Knee) * h);
    }

    /// <summary>
    /// One pixel: linear scRGB in, linear sRGB in [0, 1] out (before encoding). Gamut mapping towards luminance,
    /// then the hue-preserving highlight curve. NaN becomes 0, +Infinity the peak.
    /// </summary>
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
        if (m <= Knee) return (r, g, b);
        float k = (float)(Curve(m) / m);
        return (MathF.Min(1, r * k), MathF.Min(1, g * k), MathF.Min(1, b * k));
    }

    /// <summary>One RGBA16F pixel (half bit patterns) to opaque 0xAARRGGBB.</summary>
    public uint MapPixel(ushort r, ushort g, ushort b)
    {
        if (r < _kneeBits && g < _kneeBits && b < _kneeBits)
        {
            return 0xFF000000u | (uint)_fast[r] << 16 | (uint)_fast[g] << 8 | _fast[b];
        }
        return MapSlow(r, g, b);
    }

    private uint MapSlow(ushort r, ushort g, ushort b)
    {
        var (lr, lg, lb) = MapLinear(HalfFloat.ToSingle(r), HalfFloat.ToSingle(g), HalfFloat.ToSingle(b));
        var enc = s_encodeLinearHalf.Value;
        return 0xFF000000u | (uint)enc[HalfFloat.FromSingle(lr)] << 16 | (uint)enc[HalfFloat.FromSingle(lg)] << 8 | enc[HalfFloat.FromSingle(lb)];
    }

    private static float Sanitize(float v) => float.IsNaN(v) ? 0 : float.IsPositiveInfinity(v) ? 65504f : float.IsNegativeInfinity(v) ? -65504f : v;

    /// <summary>
    /// Converts rows <paramref name="y0"/>..<paramref name="y1"/> (desktop orientation) of an RGBA16F surface into
    /// <paramref name="dst"/> at <paramref name="at"/>, turning a rotated surface upright.
    /// </summary>
    /// <param name="surface">First byte of the surface (8 bytes per pixel: R, G, B, A halves).</param>
    /// <param name="pitch">Bytes per surface row.</param>
    /// <param name="desktop">Upright size; the surface is <see cref="RotationMapping.SurfaceSize"/> of it.</param>
    public unsafe void ConvertRows(nint surface, int pitch, PxSize desktop, SurfaceRotation rotation, PixelBuffer dst, PxPoint at, int y0, int y1)
    {
        ArgumentNullException.ThrowIfNull(dst);
        SurfaceCopy.CheckTarget(dst, at, desktop, y0, y1);
        byte* sBase = (byte*)surface;
        byte* dBase = (byte*)dst.Address;
        for (int y = y0; y < y1; y++)
        {
            var (start, step) = RotationMapping.RowWalk(rotation, desktop, y, pitch, 8);
            byte* s = sBase + start;
            uint* d = (uint*)(dBase + (long)(at.Y + y) * dst.Stride + (long)at.X * 4);
            for (int x = 0; x < desktop.Width; x++, s += step)
            {
                ushort* px = (ushort*)s;
                d[x] = MapPixel(px[0], px[1], px[2]);
            }
        }
    }

    /// <summary><see cref="ConvertRows"/> for the whole surface, split into row bands over the thread pool.</summary>
    public void Convert(nint surface, int pitch, PxSize desktop, SurfaceRotation rotation, PixelBuffer dst, PxPoint at, int maxParallelism = -1)
    {
        SurfaceCopy.ForEachBand(desktop.Height, maxParallelism, (y0, y1) => ConvertRows(surface, pitch, desktop, rotation, dst, at, y0, y1));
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
