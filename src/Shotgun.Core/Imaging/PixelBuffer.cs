using System.Runtime.InteropServices;
using Shotgun.Core.Geometry;

namespace Shotgun.Core.Imaging;

/// <summary>
/// A BGRA 8888 image in native memory: top-down rows, tightly packed (<see cref="Stride"/> = Width * 4). Pixel
/// (x, y) is at <c>Address + y * Stride + x * 4</c>, bytes B, G, R, A. Captures and renderer output are opaque
/// (A = 255 everywhere, <see cref="IsOpaque"/>), so premultiplied and straight alpha are the same bytes.
/// Native memory keeps multi-megabyte frames off the GC heap and frees them the moment a capture ends.
/// </summary>
public sealed unsafe class PixelBuffer : IDisposable
{
    private byte* _pixels;
    private readonly long _length;
    private Action? _release; // external memory: how to give it back (null = NativeMemory)

    private PixelBuffer(int width, int height, bool clear)
    {
        Width = width;
        Height = height;
        _length = (long)width * height * 4;
        _pixels = (byte*)(clear ? NativeMemory.AllocZeroed((nuint)_length) : NativeMemory.Alloc((nuint)_length));
        GC.AddMemoryPressure(_length);
    }

    private PixelBuffer(int width, int height, byte* pixels, Action release)
    {
        Width = width;
        Height = height;
        _length = (long)width * height * 4;
        _pixels = pixels;
        _release = release;
        GC.AddMemoryPressure(_length);
    }

    /// <summary>
    /// Wraps memory owned elsewhere (e.g. a mapped section that GDI wrote into), tightly packed BGRA of
    /// <paramref name="size"/>. <paramref name="release"/> runs exactly once, on Dispose (or finalization).
    /// </summary>
    public static PixelBuffer FromExternal(nint pixels, PxSize size, Action release)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (pixels == 0) throw new ArgumentNullException(nameof(pixels));
        if (size.Width <= 0 || size.Height <= 0) throw new ArgumentOutOfRangeException(nameof(size), size, "size must be positive");
        return new PixelBuffer(size.Width, size.Height, (byte*)pixels, release);
    }

    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;
    public PxSize Size => new(Width, Height);
    public long Length => _length;

    /// <summary>True when every pixel has alpha 255. Set by producers that guarantee it (capture, renderer).</summary>
    public bool IsOpaque { get; set; }

    public bool IsDisposed => _pixels == null;

    public nint Address
    {
        get
        {
            ObjectDisposedException.ThrowIf(_pixels == null, this);
            return (nint)_pixels;
        }
    }

    public Span<byte> Span
    {
        get
        {
            ObjectDisposedException.ThrowIf(_pixels == null, this);
            return new Span<byte>(_pixels, checked((int)_length));
        }
    }

    /// <summary>Allocates a buffer. <paramref name="clear"/> = false leaves the contents undefined (caller fills it).</summary>
    public static PixelBuffer Allocate(PxSize size, bool clear = true)
    {
        if (size.Width <= 0 || size.Height <= 0) throw new ArgumentOutOfRangeException(nameof(size), size, "size must be positive");
        if ((long)size.Width * size.Height * 4 > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(size), size, "image too large");
        return new PixelBuffer(size.Width, size.Height, clear);
    }

    /// <summary>Copies tightly packed BGRA bytes into a new buffer.</summary>
    public static PixelBuffer FromBgra(ReadOnlySpan<byte> bgra, PxSize size, bool isOpaque)
    {
        var b = Allocate(size, clear: false);
        if (bgra.Length != b._length) throw new ArgumentException($"expected {b._length} bytes, got {bgra.Length}", nameof(bgra));
        bgra.CopyTo(b.Span);
        b.IsOpaque = isOpaque;
        return b;
    }

    public Span<byte> Row(int y)
    {
        ObjectDisposedException.ThrowIf(_pixels == null, this);
        if ((uint)y >= (uint)Height) throw new ArgumentOutOfRangeException(nameof(y));
        return new Span<byte>(_pixels + (long)y * Stride, Stride);
    }

    /// <summary>Pixel as 0xAARRGGBB.</summary>
    public uint GetPixel(int x, int y)
    {
        ObjectDisposedException.ThrowIf(_pixels == null, this);
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) throw new ArgumentOutOfRangeException(nameof(x), $"({x},{y}) outside {Size}");
        return *(uint*)(_pixels + (long)y * Stride + (long)x * 4);
    }

    /// <summary>Sets a pixel from 0xAARRGGBB.</summary>
    public void SetPixel(int x, int y, uint argb)
    {
        ObjectDisposedException.ThrowIf(_pixels == null, this);
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) throw new ArgumentOutOfRangeException(nameof(x), $"({x},{y}) outside {Size}");
        *(uint*)(_pixels + (long)y * Stride + (long)x * 4) = argb;
    }

    /// <summary>Copies <paramref name="region"/> (buffer coordinates, must lie inside) into a new buffer.</summary>
    public PixelBuffer Copy(PxRect region)
    {
        if (!new PxRect(0, 0, Width, Height).Contains(region)) throw new ArgumentOutOfRangeException(nameof(region), region, $"outside {Size}");
        var dst = Allocate(region.Size, clear: false);
        CopyTo(region, dst, PxPoint.Origin);
        dst.IsOpaque = IsOpaque;
        return dst;
    }

    /// <summary>Copies a region of this buffer into <paramref name="dst"/> at <paramref name="at"/>. Both must fit.</summary>
    public void CopyTo(PxRect region, PixelBuffer dst, PxPoint at)
    {
        ArgumentNullException.ThrowIfNull(dst);
        ObjectDisposedException.ThrowIf(_pixels == null, this);
        ObjectDisposedException.ThrowIf(dst._pixels == null, dst);
        if (!new PxRect(0, 0, Width, Height).Contains(region)) throw new ArgumentOutOfRangeException(nameof(region), region, $"outside {Size}");
        if (!new PxRect(0, 0, dst.Width, dst.Height).Contains(new PxRect(at, region.Size))) throw new ArgumentOutOfRangeException(nameof(at), at, $"does not fit {dst.Size}");
        long rowBytes = (long)region.Width * 4;
        for (int y = 0; y < region.Height; y++)
        {
            byte* s = _pixels + (long)(region.Y + y) * Stride + (long)region.X * 4;
            byte* d = dst._pixels + (long)(at.Y + y) * dst.Stride + (long)at.X * 4;
            Buffer.MemoryCopy(s, d, rowBytes, rowBytes);
        }
    }

    /// <summary>Fills a region (buffer coordinates, clipped) with one 0xAARRGGBB value.</summary>
    public void Fill(PxRect region, uint argb)
    {
        ObjectDisposedException.ThrowIf(_pixels == null, this);
        var r = region.Intersect(new PxRect(0, 0, Width, Height));
        for (int y = r.Y; y < r.Bottom; y++)
        {
            new Span<uint>(_pixels + (long)y * Stride + (long)r.X * 4, r.Width).Fill(argb);
        }
    }

    /// <summary>Same size and identical bytes.</summary>
    public bool ContentEquals(PixelBuffer other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Width == other.Width && Height == other.Height && Span.SequenceEqual(other.Span);
    }

    /// <summary>Number of pixels whose B, G, R or A differ (images must be the same size).</summary>
    public long CountDifferentPixels(PixelBuffer other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (Width != other.Width || Height != other.Height) throw new ArgumentException($"size {other.Size} != {Size}", nameof(other));
        var a = MemoryMarshal.Cast<byte, uint>(Span);
        var b = MemoryMarshal.Cast<byte, uint>(other.Span);
        long n = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i]) n++;
        }
        return n;
    }

    public void Dispose()
    {
        Free();
        GC.SuppressFinalize(this);
    }

    ~PixelBuffer() => Free();

    private void Free()
    {
        var p = _pixels;
        if (p == null) return;
        _pixels = null;
        var release = Interlocked.Exchange(ref _release, null);
        if (release != null) release();
        else NativeMemory.Free(p);
        GC.RemoveMemoryPressure(_length);
    }

    public override string ToString() => $"PixelBuffer {Size}{(IsOpaque ? " opaque" : "")}";
}
