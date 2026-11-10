using System.Runtime.InteropServices;
using Shotgun.Core.Capture;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;

namespace Shotgun.Core.Tests;

public sealed class HalfFloatTests
{
    [Fact]
    public void Decode_matches_System_Half_for_all_65536_patterns()
    {
        for (int i = 0; i < 65536; i++)
        {
            ushort bits = (ushort)i;
            float expected = (float)BitConverter.UInt16BitsToHalf(bits);
            float actual = HalfFloat.ToSingle(bits);
            if (float.IsNaN(expected)) Assert.True(float.IsNaN(actual), $"0x{bits:X4}");
            else Assert.Equal(BitConverter.SingleToUInt32Bits(expected), BitConverter.SingleToUInt32Bits(actual)); // also signed zeros
        }
    }

    [Fact]
    public void Known_values_and_round_trip()
    {
        Assert.Equal(1f, HalfFloat.ToSingle(0x3C00));
        Assert.Equal(-2f, HalfFloat.ToSingle(0xC000));
        Assert.Equal(65504f, HalfFloat.ToSingle(0x7BFF));
        Assert.Equal(MathF.Pow(2, -24), HalfFloat.ToSingle(0x0001)); // smallest subnormal
        Assert.True(float.IsPositiveInfinity(HalfFloat.ToSingle(HalfFloat.PositiveInfinityBits)));
        Assert.Equal((ushort)0x3C00, HalfFloat.FromSingle(1f));
        for (int i = 0; i < 0x7C00; i += 7) Assert.Equal((ushort)i, HalfFloat.FromSingle(HalfFloat.ToSingle((ushort)i)));
    }

    [Fact]
    public void Positive_finite_bit_order_is_numeric_order()
    {
        for (int i = 1; i < HalfFloat.PositiveInfinityBits; i++) Assert.True(HalfFloat.ToSingle((ushort)i) > HalfFloat.ToSingle((ushort)(i - 1)));
        Assert.True(HalfFloat.IsPositiveFinite(0x3C00));
        Assert.False(HalfFloat.IsPositiveFinite(0xBC00));
        Assert.False(HalfFloat.IsPositiveFinite(0x7E00)); // NaN
    }
}

public sealed class HdrToneMapperTests
{
    private static readonly double[] Whites = [80, 120, 200, 240, 480];

    /// <summary>scRGB float16 bits of an 8-bit sRGB value as Windows composes SDR content at <paramref name="white"/> nits.</summary>
    private static ushort ScRgb(int code, double white) =>
        HalfFloat.FromSingle((float)(HdrToneMapper.DecodeSrgb(code / 255.0) * white / HdrToneMapper.ScRgbReferenceNits));

    private static int R(uint argb) => (int)((argb >> 16) & 255);
    private static int G(uint argb) => (int)((argb >> 8) & 255);
    private static int B(uint argb) => (int)(argb & 255);

    [Fact]
    public void Sdr_grays_pass_through_within_one_code_at_every_white_level()
    {
        foreach (double w in Whites)
        {
            var m = new HdrToneMapper(w, 1000);
            for (int c = 0; c < 256; c++)
            {
                uint px = m.MapPixel(ScRgb(c, w), ScRgb(c, w), ScRgb(c, w));
                Assert.InRange(R(px), c - 1, c + 1);
                Assert.Equal(R(px), G(px));
                Assert.Equal(R(px), B(px));
                Assert.Equal(0xFFu, px >> 24);
            }
        }
    }

    [Fact]
    public void Sdr_colours_pass_through_within_one_code()
    {
        var rng = new Random(7);
        foreach (double w in Whites)
        {
            var m = new HdrToneMapper(w, 600);
            for (int i = 0; i < 40_000; i++)
            {
                int r = rng.Next(256), g = rng.Next(256), b = rng.Next(256);
                if (i < 6 * 256) (r, g, b) = (i % 6) switch { 0 => (i / 6, 0, 0), 1 => (0, i / 6, 0), 2 => (0, 0, i / 6), 3 => (255, i / 6, 0), 4 => (0, 255, i / 6), _ => (i / 6, 0, 255) };
                uint px = m.MapPixel(ScRgb(r, w), ScRgb(g, w), ScRgb(b, w));
                Assert.InRange(R(px), r - 1, r + 1);
                Assert.InRange(G(px), g - 1, g + 1);
                Assert.InRange(B(px), b - 1, b + 1);
            }
        }
    }

    [Fact]
    public void Curve_is_identity_to_the_knee_monotonic_and_never_above_one()
    {
        var m = new HdrToneMapper(200, 1000);
        Assert.Equal(5.0, m.PeakRatio, 9);
        double prev = 0;
        for (int i = 0; i <= 200_000; i++)
        {
            double x = i * 8.0 / 200_000;
            double y = HdrToneMapper.Curve(x);
            if (x <= HdrToneMapper.Knee) Assert.Equal(x, y);
            Assert.True(y >= prev, $"not monotonic at {x}");
            Assert.InRange(y, 0, 1);
            prev = y;
        }
        Assert.Equal(1, HdrToneMapper.Curve(m.PeakRatio));
        Assert.Equal(1, HdrToneMapper.Curve(1e9));
        Assert.Equal(1.0, HdrToneMapper.Knee); // the knee is SDR white: nothing at or below it is bent
        Assert.Equal(1, HdrToneMapper.Curve(1.0));
    }

    [Fact]
    public void Sdr_white_255_comes_out_as_255_at_every_white_level()
    {
        foreach (double w in Whites)
        {
            foreach (double peak in new[] { 400.0, 1000, 4000 })
            {
                var m = new HdrToneMapper(w, peak);
                Assert.Equal(0xFFFFFFFFu, m.MapPixel(ScRgb(255, w), ScRgb(255, w), ScRgb(255, w)));
                Assert.Equal(254, R(m.MapPixel(ScRgb(254, w), ScRgb(254, w), ScRgb(254, w))));
                uint red = m.MapPixel(ScRgb(255, w), ScRgb(0, w), ScRgb(0, w));
                Assert.Equal(0xFFFF0000u, red);
            }
        }
    }

    [Fact]
    public void Curve_handles_nan_negative_and_infinity()
    {
        var m = new HdrToneMapper(200, 1000);
        Assert.Equal(0, HdrToneMapper.Curve(double.NaN));
        Assert.Equal(0, HdrToneMapper.Curve(-3));
        Assert.Equal(1, HdrToneMapper.Curve(double.PositiveInfinity));
    }

    [Fact]
    public void Highlights_keep_their_hue()
    {
        var m = new HdrToneMapper(200, 1000);
        var rng = new Random(3);
        for (int i = 0; i < 20_000; i++)
        {
            // Linear scRGB with the largest channel above SDR white (2.5 = 200 nits here).
            float scale = (float)(2.5 * (1.01 + rng.NextDouble() * 20));
            float r = (float)rng.NextDouble() * scale, g = (float)rng.NextDouble() * scale, b = (float)rng.NextDouble() * scale;
            float max = MathF.Max(r, MathF.Max(g, b));
            if (max <= 2.5f * 1.01f) continue;
            var (lr, lg, lb) = m.MapLinear(r, g, b);
            float omax = MathF.Max(lr, MathF.Max(lg, lb));
            Assert.InRange(omax, 0, 1);
            // Same channel ratios = same hue and saturation (linear RGB).
            Assert.True(Math.Abs(r / max - lr / omax) < 1e-5 && Math.Abs(g / max - lg / omax) < 1e-5 && Math.Abs(b / max - lb / omax) < 1e-5,
                $"ratios changed: ({r}, {g}, {b}) -> ({lr}, {lg}, {lb})");
        }
    }

    [Fact]
    public void A_bright_orange_stays_orange_where_channel_clipping_would_turn_it_yellow()
    {
        var m = new HdrToneMapper(200, 1000);
        // 8x SDR white in red, 4x in green: orange. Per-channel clipping would give (1, 1, 0) = yellow.
        uint px = m.MapPixel(HalfFloat.FromSingle(20f), HalfFloat.FromSingle(10f), HalfFloat.FromSingle(0f));
        Assert.Equal(255, R(px));
        Assert.InRange(G(px), 180, 195); // sRGB of 0.5 linear is 188
        Assert.Equal(0, B(px));
    }

    [Fact]
    public void Out_of_gamut_and_invalid_input_gives_valid_pixels()
    {
        var m = new HdrToneMapper(240, 1000);
        // Wide-gamut green (negative red and blue in scRGB): desaturated towards its luminance, no channel negative.
        var (r, g, b) = m.MapLinear(-0.2f, 2.0f, -0.1f);
        Assert.True(r >= 0 && g >= 0 && b >= 0 && g > r && g > b);
        Assert.False(float.IsNaN(r) || float.IsNaN(g) || float.IsNaN(b));
        // Every half pattern as every channel: no exception, opaque, and NaN / negatives never brighten.
        for (int h = 0; h < 65536; h += 3)
        {
            ushort u = (ushort)h;
            uint px = m.MapPixel(u, u, u);
            Assert.Equal(0xFFu, px >> 24);
            float v = HalfFloat.ToSingle(u);
            if (float.IsNaN(v) || v <= 0) Assert.Equal(0xFF000000u, px);
        }
        var (nr, ng, nb) = m.MapLinear(float.NaN, float.PositiveInfinity, float.NegativeInfinity);
        Assert.False(float.IsNaN(nr) || float.IsNaN(ng) || float.IsNaN(nb));
        Assert.True(nr >= 0 && ng >= 0 && nb >= 0 && ng <= 1);
    }

    [Fact]
    public void Brighter_input_never_gives_a_darker_gray()
    {
        var m = new HdrToneMapper(160, 800);
        int prev = 0;
        for (int h = 0; h < HalfFloat.PositiveInfinityBits; h++)
        {
            int v = R(m.MapPixel((ushort)h, (ushort)h, (ushort)h));
            Assert.True(v >= prev, $"half 0x{h:X4}");
            prev = v;
        }
        Assert.Equal(255, prev);
    }

    [Fact]
    public void Missing_or_bogus_peak_uses_a_default_above_white()
    {
        Assert.Equal(HdrToneMapper.DefaultPeakNits, new HdrToneMapper(200, 0).PeakNits);
        Assert.True(new HdrToneMapper(300, 250).PeakRatio > 1);
        Assert.Equal(HdrToneMapper.ScRgbReferenceNits, new HdrToneMapper(double.NaN, 1000).SdrWhiteNits);
        Assert.Same(HdrToneMapper.For(200, 1000), HdrToneMapper.For(200, 1000));
    }

    [Fact]
    public unsafe void Convert_writes_an_upright_rotated_frame_at_its_offset()
    {
        var desktop = new PxSize(5, 3);
        const double white = 200;
        foreach (SurfaceRotation rot in Enum.GetValues<SurfaceRotation>())
        {
            var surface = RotationMapping.SurfaceSize(rot, desktop);
            int pitch = surface.Width * 8 + 16; // padded rows, as Map returns them
            var bytes = new byte[pitch * surface.Height];
            // Each surface pixel gets a gray level that encodes its desktop position.
            for (int v = 0; v < surface.Height; v++)
            {
                for (int u = 0; u < surface.Width; u++)
                {
                    var d = RotationMapping.DesktopPixelFor(rot, desktop, new PxPoint(u, v));
                    ushort level = ScRgb(10 + d.Y * desktop.Width + d.X, white);
                    var px = MemoryMarshal.Cast<byte, ushort>(bytes.AsSpan(v * pitch + u * 8, 8));
                    px[0] = px[1] = px[2] = level;
                    px[3] = HalfFloat.FromSingle(1);
                }
            }
            using var dst = PixelBuffer.Allocate(new PxSize(9, 6));
            fixed (byte* p = bytes) new HdrToneMapper(white, 1000).Convert((nint)p, pitch, desktop, rot, dst, new PxPoint(2, 1), maxParallelism: 1);
            for (int y = 0; y < desktop.Height; y++)
            {
                for (int x = 0; x < desktop.Width; x++) Assert.InRange(R(dst.GetPixel(2 + x, 1 + y)), 9 + y * desktop.Width + x, 11 + y * desktop.Width + x);
            }
            Assert.Equal(0u, dst.GetPixel(0, 0)); // untouched outside the target
        }
    }
}

public sealed class RotationTests
{
    private static readonly PxSize Desktop = new(4, 3);

    [Fact]
    public void Quarter_turns_swap_the_size()
    {
        Assert.Equal(new PxSize(3, 4), RotationMapping.SurfaceSize(SurfaceRotation.Rotate90, Desktop));
        Assert.Equal(new PxSize(3, 4), RotationMapping.SurfaceSize(SurfaceRotation.Rotate270, Desktop));
        Assert.Equal(Desktop, RotationMapping.SurfaceSize(SurfaceRotation.Rotate180, Desktop));
        Assert.Equal(Desktop, RotationMapping.DesktopSize(SurfaceRotation.Rotate90, new PxSize(3, 4)));
    }

    [Fact]
    public void Dxgi_values_map_to_rotations()
    {
        Assert.Equal(SurfaceRotation.Identity, RotationMapping.FromDxgi(0));
        Assert.Equal(SurfaceRotation.Identity, RotationMapping.FromDxgi(1));
        Assert.Equal(SurfaceRotation.Rotate90, RotationMapping.FromDxgi(2));
        Assert.Equal(SurfaceRotation.Rotate180, RotationMapping.FromDxgi(3));
        Assert.Equal(SurfaceRotation.Rotate270, RotationMapping.FromDxgi(4));
    }

    [Fact]
    public void Corners_follow_the_desktop_duplication_sample()
    {
        // Desktop top-left (0, 0) is shown by: identity -> surface top-left, 90 -> bottom-left, 180 -> bottom-right, 270 -> top-right.
        Assert.Equal(new PxPoint(0, 0), RotationMapping.SurfacePixelFor(SurfaceRotation.Identity, Desktop, PxPoint.Origin));
        Assert.Equal(new PxPoint(0, 3), RotationMapping.SurfacePixelFor(SurfaceRotation.Rotate90, Desktop, PxPoint.Origin));
        Assert.Equal(new PxPoint(3, 2), RotationMapping.SurfacePixelFor(SurfaceRotation.Rotate180, Desktop, PxPoint.Origin));
        Assert.Equal(new PxPoint(2, 0), RotationMapping.SurfacePixelFor(SurfaceRotation.Rotate270, Desktop, PxPoint.Origin));
        // The sample's ROTATE90 dirty-rect mapping: surface (u, v) lands at desktop (W - 1 - v, u).
        Assert.Equal(new PxPoint(Desktop.Width - 1 - 2, 1), RotationMapping.DesktopPixelFor(SurfaceRotation.Rotate90, Desktop, new PxPoint(1, 2)));
    }

    [Fact]
    public void Mapping_is_a_bijection_and_its_inverse_round_trips()
    {
        foreach (SurfaceRotation rot in Enum.GetValues<SurfaceRotation>())
        {
            var surface = RotationMapping.SurfaceSize(rot, Desktop);
            var seen = new HashSet<PxPoint>();
            for (int y = 0; y < Desktop.Height; y++)
            {
                for (int x = 0; x < Desktop.Width; x++)
                {
                    var d = new PxPoint(x, y);
                    var s = RotationMapping.SurfacePixelFor(rot, Desktop, d);
                    Assert.True(new PxRect(PxPoint.Origin, surface).Contains(s), $"{rot} {d} -> {s}");
                    Assert.True(seen.Add(s));
                    Assert.Equal(d, RotationMapping.DesktopPixelFor(rot, Desktop, s));
                }
            }
        }
    }

    [Fact]
    public unsafe void Bgra8_copy_is_upright_opaque_and_matches_the_mapping_for_every_rotation()
    {
        foreach (SurfaceRotation rot in Enum.GetValues<SurfaceRotation>())
        {
            var surface = RotationMapping.SurfaceSize(rot, Desktop);
            int pitch = surface.Width * 4 + 8;
            var bytes = new byte[pitch * surface.Height];
            for (int v = 0; v < surface.Height; v++)
            {
                for (int u = 0; u < surface.Width; u++)
                {
                    var d = RotationMapping.DesktopPixelFor(rot, Desktop, new PxPoint(u, v));
                    BitConverter.TryWriteBytes(bytes.AsSpan(v * pitch + u * 4, 4), (uint)(0x00010203 * (1 + d.Y * Desktop.Width + d.X))); // alpha 0, as GDI and some surfaces leave it
                }
            }
            using var dst = PixelBuffer.Allocate(new PxSize(10, 8));
            fixed (byte* p = bytes) SurfaceCopy.CopyBgra8((nint)p, pitch, Desktop, rot, dst, new PxPoint(3, 2), maxParallelism: 1);
            for (int y = 0; y < Desktop.Height; y++)
            {
                for (int x = 0; x < Desktop.Width; x++) Assert.Equal(0xFF000000u | (uint)(0x00010203 * (1 + y * Desktop.Width + x)), dst.GetPixel(3 + x, 2 + y));
            }
            Assert.Equal(0u, dst.GetPixel(2, 2));
        }
    }

    [Fact]
    public unsafe void Parallel_bands_give_the_same_pixels_as_one_pass()
    {
        var desktop = new PxSize(300, 517);
        var bytes = new byte[desktop.Width * 4 * desktop.Height];
        new Random(1).NextBytes(bytes);
        using var a = PixelBuffer.Allocate(desktop);
        using var b = PixelBuffer.Allocate(desktop);
        fixed (byte* p = bytes)
        {
            SurfaceCopy.CopyBgra8((nint)p, desktop.Width * 4, desktop, SurfaceRotation.Rotate180, a, PxPoint.Origin, maxParallelism: 1);
            SurfaceCopy.CopyBgra8((nint)p, desktop.Width * 4, desktop, SurfaceRotation.Rotate180, b, PxPoint.Origin);
        }
        Assert.True(a.ContentEquals(b));
    }

    [Fact]
    public unsafe void A_surface_that_does_not_fit_is_rejected()
    {
        using var dst = PixelBuffer.Allocate(new PxSize(4, 3));
        var bytes = new byte[64];
        nint addr;
        fixed (byte* p = bytes) addr = (nint)p; // only the bounds are checked; nothing is read
        Assert.Throws<ArgumentOutOfRangeException>(() => SurfaceCopy.CopyBgra8(addr, 16, new PxSize(4, 3), SurfaceRotation.Identity, dst, new PxPoint(1, 0)));
    }
}

public sealed class CaptureBackendSelectionTests
{
    private static readonly OutputCaptureCaps Sdr = new(@"\\.\SDR", IsHdr: false, DxgiAvailable: true);
    private static readonly OutputCaptureCaps Hdr = new(@"\\.\HDR", IsHdr: true, DxgiAvailable: true);
    private static readonly OutputCaptureCaps NoDxgi = new(@"\\.\NODXGI", IsHdr: true, DxgiAvailable: false);

    [Fact]
    public void Auto_uses_dxgi_for_hdr_and_the_preference_for_sdr()
    {
        Assert.Equal(CaptureMethod.Dxgi, CaptureBackendSelection.Choose(CaptureBackendRequest.Auto, Hdr, CaptureMethod.Gdi));
        Assert.Equal(CaptureMethod.Dxgi, CaptureBackendSelection.Choose(CaptureBackendRequest.Auto, Hdr, CaptureMethod.Dxgi));
        Assert.Equal(CaptureMethod.Gdi, CaptureBackendSelection.Choose(CaptureBackendRequest.Auto, Sdr, CaptureMethod.Gdi));
        Assert.Equal(CaptureMethod.Dxgi, CaptureBackendSelection.Choose(CaptureBackendRequest.Auto, Sdr, CaptureMethod.Dxgi));
    }

    [Fact]
    public void Forced_backends_and_unavailable_dxgi()
    {
        foreach (var o in new[] { Sdr, Hdr, NoDxgi })
        {
            Assert.Equal(CaptureMethod.Gdi, CaptureBackendSelection.Choose(CaptureBackendRequest.Gdi, o, CaptureMethod.Dxgi));
            Assert.Equal(o.DxgiAvailable ? CaptureMethod.Dxgi : CaptureMethod.Gdi, CaptureBackendSelection.Choose(CaptureBackendRequest.Dxgi, o, CaptureMethod.Gdi));
        }
        Assert.Equal(CaptureMethod.Gdi, CaptureBackendSelection.Choose(CaptureBackendRequest.Auto, NoDxgi, CaptureMethod.Dxgi));
    }

    [Fact]
    public void Plan_covers_every_output_and_says_when_dxgi_is_needed()
    {
        var plan = CaptureBackendSelection.Plan(CaptureBackendRequest.Auto, [Sdr, Hdr, NoDxgi], CaptureMethod.Gdi);
        Assert.Equal(3, plan.Count);
        Assert.Equal(CaptureMethod.Gdi, plan[@"\\.\sdr"]); // device names compare case-insensitively
        Assert.Equal(CaptureMethod.Dxgi, plan[@"\\.\HDR"]);
        Assert.Equal(CaptureMethod.Gdi, plan[@"\\.\NODXGI"]);
        Assert.True(CaptureBackendSelection.NeedsDxgi(CaptureBackendRequest.Auto, [Sdr, Hdr], CaptureMethod.Gdi));
        Assert.False(CaptureBackendSelection.NeedsDxgi(CaptureBackendRequest.Auto, [Sdr], CaptureMethod.Gdi));
        Assert.False(CaptureBackendSelection.NeedsDxgi(CaptureBackendRequest.Gdi, [Hdr], CaptureMethod.Dxgi));
    }

    [Fact]
    public void Flags_parse_and_print()
    {
        foreach (var r in Enum.GetValues<CaptureBackendRequest>()) Assert.Equal(r, CaptureBackendSelection.Parse(CaptureBackendSelection.ToFlag(r)));
        Assert.Equal(CaptureBackendRequest.Dxgi, CaptureBackendSelection.Parse("DXGI"));
        Assert.Throws<FormatException>(() => CaptureBackendSelection.Parse("wgc"));
    }
}
