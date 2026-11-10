namespace Shotgun.Core.Imaging;

/// <summary>
/// IEEE 754 binary16 ("half", DXGI_FORMAT_R16G16B16A16_FLOAT channels) decoding. Pure bit arithmetic, so it is
/// exact for every one of the 65,536 patterns and needs no lookup table; the unit tests compare it with
/// <see cref="Half"/> for all of them.
/// </summary>
public static class HalfFloat
{
    /// <summary>Sign bit of a half.</summary>
    public const ushort SignBit = 0x8000;

    /// <summary>Bits of +Infinity; every positive pattern above it is a NaN.</summary>
    public const ushort PositiveInfinityBits = 0x7C00;

    /// <summary>Decodes one half (bit pattern) to a float: normals, subnormals, signed zeros, infinities and NaNs.</summary>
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

    /// <summary>Bit pattern of the half nearest to <paramref name="value"/> (round to nearest even, as <see cref="Half"/>).</summary>
    public static ushort FromSingle(float value) => BitConverter.HalfToUInt16Bits((Half)value);

    /// <summary>True for a positive, finite, non-NaN half (including +0). For these, bit order equals numeric order.</summary>
    public static bool IsPositiveFinite(ushort bits) => bits < PositiveInfinityBits;
}
