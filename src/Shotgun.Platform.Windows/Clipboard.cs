using System.Runtime.InteropServices;
using Shotgun.Core.Imaging;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Memory;

namespace Shotgun.Platform.Windows;

/// <summary>
/// Writes exactly two formats (V1.md 1.5): registered "PNG" (the encoded bytes, unchanged) and CF_DIBV5 (32 bpp
/// BI_BITFIELDS, bottom-up, sRGB) flattened on white. No HTML, no CF_BITMAP: Windows synthesizes CF_DIB / CF_BITMAP
/// from CF_DIBV5 on request. Must be called on the UI thread (OLE clipboard ownership).
/// </summary>
public static unsafe class ClipboardWriter
{
    internal const uint CfDibV5 = 17;
    private const uint BiBitfields = 3;
    private const uint LcsSrgb = 0x73524742;
    private const uint LcsGmImages = 4;

    public static uint PngFormat { get; } = PInvoke.RegisterClipboardFormat("PNG");

    public static void SetPngAndDibV5(nint ownerHwnd, ReadOnlySpan<byte> png, PixelBuffer pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        // Build both payloads before opening the clipboard, so it is held open as briefly as possible.
        var pngMem = AllocCopy(png);
        HGLOBAL dibMem;
        try
        {
            dibMem = BuildDibV5(pixels);
        }
        catch
        {
            PInvoke.GlobalFree(pngMem);
            throw;
        }

        if (!Open(ownerHwnd))
        {
            PInvoke.GlobalFree(pngMem);
            PInvoke.GlobalFree(dibMem);
            throw new InvalidOperationException($"OpenClipboard failed (another application holds it): {Marshal.GetLastPInvokeError()}");
        }
        try
        {
            PInvoke.EmptyClipboard();
            // After a successful SetClipboardData the system owns the memory.
            bool okPng = !PInvoke.SetClipboardData(PngFormat, new HANDLE(pngMem.Value)).IsNull;
            if (!okPng) PInvoke.GlobalFree(pngMem);
            bool okDib = !PInvoke.SetClipboardData(CfDibV5, new HANDLE(dibMem.Value)).IsNull;
            if (!okDib) PInvoke.GlobalFree(dibMem);
            if (!okPng || !okDib) throw new InvalidOperationException($"SetClipboardData failed (png={okPng}, dibv5={okDib})");
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }

    internal static bool Open(nint ownerHwnd)
    {
        // Another process may hold the clipboard for a moment; retry briefly (bounded: at most ~100 ms).
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (PInvoke.OpenClipboard(new HWND(ownerHwnd))) return true;
            Thread.Sleep(10);
        }
        return false;
    }

    private static HGLOBAL AllocCopy(ReadOnlySpan<byte> data)
    {
        var mem = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, (nuint)data.Length);
        if (mem.IsNull) throw new InvalidOperationException($"GlobalAlloc({data.Length}) failed");
        var p = (byte*)PInvoke.GlobalLock(mem);
        data.CopyTo(new Span<byte>(p, data.Length));
        PInvoke.GlobalUnlock(mem);
        return mem;
    }

    private static HGLOBAL BuildDibV5(PixelBuffer px)
    {
        int width = px.Width, height = px.Height, rowBytes = width * 4;
        long imageSize = (long)rowBytes * height;
        int headerSize = sizeof(BITMAPV5HEADER);
        var mem = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE, (nuint)(headerSize + imageSize));
        if (mem.IsNull) throw new InvalidOperationException($"GlobalAlloc(DIBV5, {headerSize + imageSize}) failed");
        var dst = (byte*)PInvoke.GlobalLock(mem);
        var hdr = (BITMAPV5HEADER*)dst;
        *hdr = default;
        hdr->bV5Size = (uint)headerSize;
        hdr->bV5Width = width;
        hdr->bV5Height = height; // positive = bottom-up, the most widely understood layout
        hdr->bV5Planes = 1;
        hdr->bV5BitCount = 32;
        hdr->bV5Compression = (BI_COMPRESSION)BiBitfields;
        hdr->bV5SizeImage = (uint)imageSize;
        hdr->bV5XPelsPerMeter = 3780;
        hdr->bV5YPelsPerMeter = 3780;
        hdr->bV5RedMask = 0x00FF0000;
        hdr->bV5GreenMask = 0x0000FF00;
        hdr->bV5BlueMask = 0x000000FF;
        hdr->bV5AlphaMask = 0xFF000000;
        hdr->bV5CSType = LcsSrgb;
        hdr->bV5Intent = LcsGmImages;
        byte* pixels = dst + headerSize;
        var src = (byte*)px.Address;
        for (int y = 0; y < height; y++)
        {
            var s = (uint*)(src + (long)y * px.Stride);
            var d = (uint*)(pixels + (long)(height - 1 - y) * rowBytes);
            if (px.IsOpaque)
            {
                Buffer.MemoryCopy(s, d, rowBytes, rowBytes);
            }
            else
            {
                // Premultiplied BGRA over white: c' = c + (255 - a); result opaque.
                for (int x = 0; x < width; x++)
                {
                    uint c = s[x];
                    uint inv = 255 - (c >> 24);
                    uint b = Math.Min(255u, (c & 0xFF) + inv), g = Math.Min(255u, ((c >> 8) & 0xFF) + inv), r = Math.Min(255u, ((c >> 16) & 0xFF) + inv);
                    d[x] = 0xFF000000u | (r << 16) | (g << 8) | b;
                }
            }
        }
        PInvoke.GlobalUnlock(mem);
        return mem;
    }
}

/// <summary>Clipboard inspection for the self-test (reads only; never logs contents).</summary>
public static unsafe class ClipboardReader
{
    /// <summary>Names of the formats currently on the clipboard.</summary>
    public static IReadOnlyList<string> ListFormats(nint ownerHwnd)
    {
        var names = new List<string>();
        if (!ClipboardWriter.Open(ownerHwnd)) return names;
        try
        {
            uint f = 0;
            char* buf = stackalloc char[128];
            while ((f = PInvoke.EnumClipboardFormats(f)) != 0)
            {
                int n = PInvoke.GetClipboardFormatName(f, buf, 128);
                names.Add(n > 0 ? new string(buf, 0, n) : f switch
                {
                    1 => "CF_TEXT",
                    2 => "CF_BITMAP",
                    8 => "CF_DIB",
                    13 => "CF_UNICODETEXT",
                    16 => "CF_LOCALE",
                    17 => "CF_DIBV5",
                    _ => $"#{f}",
                });
            }
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
        return names;
    }

    /// <summary>The registered "PNG" format's bytes, or null.</summary>
    public static byte[]? GetPng(nint ownerHwnd) => GetBytes(ownerHwnd, ClipboardWriter.PngFormat);

    /// <summary>The raw CF_DIBV5 block (header + pixels), or null.</summary>
    public static byte[]? GetDibV5(nint ownerHwnd) => GetBytes(ownerHwnd, ClipboardWriter.CfDibV5);

    private static byte[]? GetBytes(nint ownerHwnd, uint format)
    {
        if (!ClipboardWriter.Open(ownerHwnd)) return null;
        try
        {
            var h = PInvoke.GetClipboardData(format);
            if (h.IsNull) return null;
            var mem = new HGLOBAL(h.Value);
            var size = (int)PInvoke.GlobalSize(mem);
            var p = (byte*)PInvoke.GlobalLock(mem);
            if (p == null) return null;
            try
            {
                return new ReadOnlySpan<byte>(p, size).ToArray();
            }
            finally
            {
                PInvoke.GlobalUnlock(mem);
            }
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }
}
