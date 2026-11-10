using System.Runtime.CompilerServices;

namespace Shotgun.Core.Imaging;

/// <summary>
/// IEEE 754 binary16 ("half", DXGI_FORMAT_R16G16B16A16_FLOAT channels) decoding and encoding. Pure bit arithmetic,
/// inlined into the tone-mapping loop (no per-pixel call into the runtime's <see cref="Half"/> conversion, which tiers
/// on its own: FRICTION P6-3). The unit tests compare decoding with <see cref="Half"/> for all 65,536 patterns and
/// encoding for every one of the 2^32 float patterns.
/// </summary>
public static class HalfFloat
{
    /// <summary>Sign bit of a half.</summary>
    public const ushort SignBit = 0x8000;

    /// <summary>Bits of +Infinity; every positive pattern above it is a NaN.</summary>
    public const ushort PositiveInfinityBits = 0x7C00;

    /// <summary>Decodes one half (bit pattern) to a float: normals, subnormals, signed zeros, infinities and NaNs.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ToSingle(ushort bits)
    {
        uint sign = (uint)(bits & 0x8000) << 16;
        uint exp = (uint)(bits >> 10) & 0x1F;
        uint mant = bits & 0x3FFu;
        uint f;
        if (exp == 0x1F)
        {
            f = sign | 0x7F800000u | (mant << 13); // Inf, or NaN with the payload kept
        }
        else if (exp != 0)
        {
            f = sign | ((exp + (127 - 15)) << 23) | (mant << 13);
        }
        else if (mant == 0)
        {
            f = sign; // signed zero
        }
        else
        {
            // Subnormal: value = mant * 2^-24. Normalize the mantissa into the float's implicit-1 form.
            int shift = System.Numerics.BitOperations.LeadingZeroCount(mant) - 21; // leading zeros within the 10-bit field
            mant = (mant << shift) & 0x3FFu;
            f = sign | ((uint)(127 - 15 + 1 - shift) << 23) | (mant << 13);
        }
        return BitConverter.UInt32BitsToSingle(f);
    }

    /// <summary>
    /// Bit pattern of the half nearest to <paramref name="value"/>: round to nearest, ties to even, overflow to
    /// infinity, the same bits as <see cref="Half"/>'s conversion for every float that is not a NaN (a NaN stays a quiet
    /// NaN with the top of its payload).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort FromSingle(float value)
    {
        uint f = BitConverter.SingleToUInt32Bits(value);
        uint sign = (f >> 16) & 0x8000u;
        uint abs = f & 0x7FFFFFFFu;
        if (abs >= 0x7F800000u) return (ushort)(sign | 0x7C00u | (abs > 0x7F800000u ? 0x200u | ((abs >> 13) & 0x3FFu) : 0u)); // Inf, NaN
        if (abs >= 0x477FF000u) return (ushort)(sign | 0x7C00u); // 65520 and up round to infinity
        if (abs >= 0x38800000u)
        {
            // Normal half (2^-14 and up): rebias the exponent by -112, keep 10 of the 23 mantissa bits, round to nearest
            // even. A carry out of the mantissa correctly bumps the exponent.
            uint v = abs - 0x38000000u;
            v += 0x0FFFu + ((v >> 13) & 1u);
            return (ushort)(sign | (v >> 13));
        }
        if (abs >= 0x33000000u)
        {
            // Subnormal half: value / 2^-24 = significand * 2^(e - 126), shift 14..24, round to nearest even.
            int e = (int)(abs >> 23);
            uint m = (abs & 0x7FFFFFu) | 0x800000u;
            int shift = 126 - e;
            uint h = m >> shift;
            uint rem = m & ((1u << shift) - 1);
            uint mid = 1u << (shift - 1);
            if (rem > mid || (rem == mid && (h & 1u) != 0)) h++;
            return (ushort)(sign | h);
        }
        return (ushort)sign; // below half the smallest subnormal: signed zero
    }

    /// <summary>True for a positive, finite, non-NaN half (including +0). For these, bit order equals numeric order.</summary>
    public static bool IsPositiveFinite(ushort bits) => bits < PositiveInfinityBits;
}
