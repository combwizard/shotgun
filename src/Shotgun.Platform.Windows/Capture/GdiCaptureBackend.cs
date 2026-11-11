using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.Intrinsics;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace Shotgun.Platform.Windows.Capture;

/// <summary>A way of reading the screen into a frozen frame (V1.md 2.4): GDI, DXGI Desktop Duplication, or both per output.</summary>
public interface ICaptureBackend
{
    /// <summary>"gdi", "dxgi" or "auto": the value of <c>--capture-backend</c> (or "synthetic").</summary>
    string Name { get; }

    /// <summary>What produced the last frame ("gdi", "dxgi", "mixed", "synthetic"), or null before the first one. A
    /// field read: it costs the capture path nothing.</summary>
    string? LastUsed { get; }

    /// <summary>Captures the whole virtual desktop described by <paramref name="monitors"/>. Thread-safe; blocking.</summary>
    /// <param name="tileReady">Optional: called on the capturing thread as soon as one tile (virtual-screen rect) of
    /// the frame is final, with the frame buffer; lets the caller start per-monitor work before the whole frame is done.</param>
    CapturedFrame CaptureVirtualScreen(IReadOnlyList<MonitorInfo> monitors, Action<PxRect, PixelBuffer>? tileReady = null);

    /// <summary>Runs the capture path once on a tiny region at startup (JIT, GDI and DWM read-back warm), discarding the pixels.</summary>
    void Warmup(MonitorInfo monitor);
}

/// <summary>
/// GDI capture: one BitBlt per monitor, each on its own thread with its own DCs (DWM read-back of the composed
/// desktop is the dominant cost and partly overlaps across monitors). The frame is one pagefile-backed section;
/// every worker creates its own DIB section over that same section (same full-frame stride), so each BitBlt
/// writes straight into its monitor's place in the shared frame: no per-monitor buffer, no copy. Each worker then
/// sets alpha to 255 on its own tile. Areas covered by no monitor are filled black. BitBlt never includes the
/// cursor. Monitors above 4 MP are split into two horizontal bands on two threads. For comparison runs only
/// (<see cref="Configure"/> with <see cref="CaptureComparisonSwitches"/>): SHOTGUN_CAPTURE_MODE=serial (tiles one after
/// another) or =single (one BitBlt of the whole virtual screen, the spike's method); SHOTGUN_CAPTURE_BANDS=N bands per
/// large monitor (default 2).
/// </summary>
public sealed unsafe class GdiCaptureBackend : ICaptureBackend
{
    private static volatile string s_mode = "parallel";

    /// <summary>Bands per monitor larger than <see cref="BandThresholdPixels"/> (a comparison switch can change it).</summary>
    internal static int s_bands = 2;

    /// <summary>Applies the comparison switches (once, at startup, before any capture; the defaults otherwise).</summary>
    public static void Configure(CaptureComparisonSwitches switches)
    {
        ArgumentNullException.ThrowIfNull(switches);
        s_mode = switches.GdiMode;
        Volatile.Write(ref s_bands, switches.GdiBands);
    }

    // Measured on the 4-monitor dev machine (FRICTION P1-25): splitting only the 3440x1440 primary (5 threads) beat
    // whole monitors (4 threads) and splitting every monitor (8 threads); 3 bands each (12 threads) was much worse.
    internal const long BandThresholdPixels = 4_000_000;

    public string Name => "gdi";

    /// <summary>Always GDI.</summary>
    public string? LastUsed => "gdi";

    /// <summary>A monitor as capture tiles: whole, or in horizontal bands when it is larger than the threshold.</summary>
    internal static IReadOnlyList<PxRect> SplitIntoBands(PxRect r, int bands) =>
        bands <= 1 || r.Area < BandThresholdPixels ? [r] : r.SplitIntoRows(bands);

    public CapturedFrame CaptureVirtualScreen(IReadOnlyList<MonitorInfo> monitors, Action<PxRect, PixelBuffer>? tileReady = null)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (monitors.Count == 0) throw new InvalidOperationException("no monitors");
        long t0 = Stopwatch.GetTimestamp();
        var bounds = MonitorLayout.VirtualBounds(monitors);
        // Mirrored displays report the same rect twice; capture each rect once.
        PxRect[] areas = s_mode == "single" ? [bounds] : monitors.Select(m => m.Bounds).Distinct().ToArray();
        // Large monitors are split into horizontal bands, each on its own thread (the slowest tile sets the pace).
        var tiles = areas.SelectMany(a => SplitIntoBands(a, s_mode == "parallel" ? s_bands : 1).Select(b => (Rect: b, Area: a))).ToArray();
        var remaining = areas.ToDictionary(a => a, a => tiles.Count(t => t.Area == a));
        var frame = SharedFrame.Create(bounds.Size);
        var errors = new Exception?[tiles.Length];
        var bltMs = new double[tiles.Length];
        var alphaMs = new double[tiles.Length];

        void Worker(int i)
        {
            try
            {
                var (rect, area) = tiles[i];
                var local = rect.Offset(-bounds.X, -bounds.Y);
                bltMs[i] = BlitIntoSection(frame, rect, local.Position);
                long ta = Stopwatch.GetTimestamp();
                ForceOpaque(frame.Pixels, local);
                alphaMs[i] = Stopwatch.GetElapsedTime(ta).TotalMilliseconds;
                bool areaDone;
                lock (remaining) areaDone = --remaining[area] == 0;
                if (areaDone) tileReady?.Invoke(area, frame.Pixels); // the whole monitor is final
            }
            catch (Exception ex)
            {
                errors[i] = ex;
            }
        }

        try
        {
            var threads = new List<Thread>();
            if (s_mode != "parallel")
            {
                for (int i = 0; i < tiles.Length; i++) Worker(i);
            }
            else
            {
                for (int i = 1; i < tiles.Length; i++)
                {
                    int index = i;
                    var t = new Thread(() => Worker(index), maxStackSize: 256 * 1024) { IsBackground = true, Name = $"capture-{index}" };
                    t.Start();
                    threads.Add(t);
                }
                Worker(0); // the calling (worker) thread takes the first monitor
            }
            foreach (var gap in MonitorLayout.UncoveredRects(bounds, monitors)) frame.Pixels.Fill(gap.Offset(-bounds.X, -bounds.Y), 0xFF000000u);
            foreach (var t in threads) t.Join();
        }
        catch
        {
            frame.Pixels.Dispose();
            throw;
        }

        var failed = errors.OfType<Exception>().ToArray();
        if (failed.Length > 0)
        {
            frame.Pixels.Dispose();
            throw new AggregateException("GDI capture failed", failed);
        }
        frame.Pixels.IsOpaque = true;
        double total = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        Log.Info($"capture gdi: {bounds} in {total:F2} ms ({(s_mode == "parallel" ? $"{tiles.Length} threads" : s_mode)}; per tile BitBlt+alpha ms: " +
                 string.Join(", ", tiles.Select((t, i) => $"{t.Rect.Size} {bltMs[i]:F1}+{alphaMs[i]:F1}")) + ")");
        var reports = monitors.Select(m =>
        {
            var parts = tiles.Select((t, i) => (t, i)).Where(x => x.t.Area == m.Bounds).ToList();
            double ms = parts.Count == 0 ? 0 : parts.Max(x => bltMs[x.i] + alphaMs[x.i]);
            return new OutputCaptureReport(m.DeviceName, CaptureMethod.Gdi, CaptureMethod.Gdi, ms, false, null,
                $"BitBlt {string.Join(" + ", parts.Select(x => $"{bltMs[x.i]:F1}"))} ms over {parts.Count} band(s), alpha {parts.Sum(x => alphaMs[x.i]):F1} ms");
        }).ToList();
        return new CapturedFrame(frame.Pixels, bounds, monitors, Name) { Outputs = reports, DurationMs = total };
    }

    public void Warmup(MonitorInfo monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        long t0 = Stopwatch.GetTimestamp();
        var r = new PxRect(monitor.Bounds.X, monitor.Bounds.Y, Math.Min(64, monitor.Bounds.Width), Math.Min(64, monitor.Bounds.Height));
        var frame = SharedFrame.Create(r.Size);
        try
        {
            BlitIntoSection(frame, r, PxPoint.Origin);
            ForceOpaque(frame.Pixels, new PxRect(PxPoint.Origin, r.Size));
        }
        finally
        {
            frame.Pixels.Dispose();
        }
        Log.Info($"capture gdi warm-up ({r.Size}, mode {s_mode}) in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F1} ms");
    }

    /// <summary>A pagefile-backed section mapped once for the frame; GDI DIB sections are created over the same section.</summary>
    internal sealed class SharedFrame
    {
        private SharedFrame(MemoryMappedFile file, PixelBuffer pixels)
        {
            File = file;
            Pixels = pixels;
        }

        public MemoryMappedFile File { get; }

        public PixelBuffer Pixels { get; }

        public static SharedFrame Create(PxSize size)
        {
            long bytes = (long)size.Width * size.Height * 4;
            var file = MemoryMappedFile.CreateNew(null, bytes, MemoryMappedFileAccess.ReadWrite);
            MemoryMappedViewAccessor? view = null;
            try
            {
                view = file.CreateViewAccessor(0, bytes, MemoryMappedFileAccess.ReadWrite);
                byte* p = null;
                view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
                var v = view;
                // Not reported as GC memory pressure: the frame lives for one capture and is always disposed by the
                // capture source; reporting tens of MB per capture made the next allocation on the confirm -> editor
                // path trigger a blocking gen-2 collection (FRICTION P2-17).
                var pixels = PixelBuffer.FromExternal((nint)(p + view.PointerOffset), size, () =>
                {
                    v.SafeMemoryMappedViewHandle.ReleasePointer();
                    v.Dispose();
                    file.Dispose();
                }, trackGcPressure: false);
                return new SharedFrame(file, pixels);
            }
            catch
            {
                view?.Dispose();
                file.Dispose();
                throw;
            }
        }
    }

    /// <summary>BitBlt of one monitor into its place in the shared frame (no copy). Returns the BitBlt ms.</summary>
    internal static double BlitIntoSection(SharedFrame frame, PxRect screenRect, PxPoint at)
    {
        var size = frame.Pixels.Size;
        var sectionHandle = frame.File.SafeMemoryMappedFileHandle;
        bool addRef = false;
        HDC screenDc = default;
        HDC memDc = default;
        // Every handle is released in the one finally below, whichever step fails (a failed GetDC used to leave the
        // section's reference taken, and a failed CreateCompatibleDC went unchecked into CreateDIBSection).
        try
        {
            sectionHandle.DangerousAddRef(ref addRef);
            screenDc = PInvoke.GetDC(HWND.Null);
            if (screenDc.IsNull) throw new InvalidOperationException("GetDC(NULL) failed");
            memDc = PInvoke.CreateCompatibleDC(screenDc);
            if (memDc.IsNull) throw new InvalidOperationException("CreateCompatibleDC failed");
            var bmi = new BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
            bmi.bmiHeader.biWidth = size.Width;
            bmi.bmiHeader.biHeight = -size.Height; // top-down, the frame's full stride
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0; // BI_RGB
            void* bits;
            var dib = PInvoke.CreateDIBSection(memDc, &bmi, DIB_USAGE.DIB_RGB_COLORS, &bits, new HANDLE(sectionHandle.DangerousGetHandle()), 0);
            if (dib.IsNull || bits == null) throw new InvalidOperationException($"CreateDIBSection over the frame section failed for {size}");
            try
            {
                var old = PInvoke.SelectObject(memDc, (HGDIOBJ)dib.Value);
                long tb = Stopwatch.GetTimestamp();
                // SRCCOPY without CAPTUREBLT: with DWM composition layered windows are included anyway, and
                // CAPTUREBLT can make the cursor flicker on some systems.
                bool ok = PInvoke.BitBlt(memDc, at.X, at.Y, screenRect.Width, screenRect.Height, screenDc, screenRect.X, screenRect.Y, ROP_CODE.SRCCOPY);
                PInvoke.GdiFlush();
                double blt = Stopwatch.GetElapsedTime(tb).TotalMilliseconds;
                PInvoke.SelectObject(memDc, old);
                if (!ok) throw new InvalidOperationException($"BitBlt failed for {screenRect}");
                return blt;
            }
            finally
            {
                PInvoke.DeleteObject((HGDIOBJ)dib.Value); // unmaps this DIB's view; the section and the frame view stay
            }
        }
        finally
        {
            if (!memDc.IsNull) PInvoke.DeleteDC(memDc);
            if (!screenDc.IsNull) _ = PInvoke.ReleaseDC(HWND.Null, screenDc);
            if (addRef) sectionHandle.DangerousRelease();
        }
    }

    /// <summary>GDI leaves alpha 0 in 32-bpp DIBs; set it to 255 in place for one tile (8 pixels per op with AVX2).</summary>
    internal static void ForceOpaque(PixelBuffer frame, PxRect local)
    {
        var basePtr = (byte*)frame.Address;
        for (int y = local.Y; y < local.Bottom; y++)
        {
            var row = (uint*)(basePtr + (long)y * frame.Stride + (long)local.X * 4);
            int i = 0, n = local.Width;
            if (Vector256.IsHardwareAccelerated)
            {
                var alpha = Vector256.Create(0xFF000000u);
                for (; i <= n - 8; i += 8) Vector256.Store(Vector256.Load(row + i) | alpha, row + i);
            }
            for (; i < n; i++) row[i] |= 0xFF000000u;
        }
    }

    /// <summary>
    /// BitBlt of one physical screen rectangle into <paramref name="dst"/> at <paramref name="at"/> (alpha set to
    /// 255). Returns (BitBlt ms, copy ms). Used by the capture workers and by <see cref="ScreenReader"/>.
    /// </summary>
    internal static (double BltMs, double CopyMs) BlitInto(PxRect screenRect, PixelBuffer dst, PxPoint at)
    {
        int w = screenRect.Width, h = screenRect.Height;
        var screenDc = PInvoke.GetDC(HWND.Null);
        if (screenDc.IsNull) throw new InvalidOperationException("GetDC(NULL) failed");
        var memDc = PInvoke.CreateCompatibleDC(screenDc);
        try
        {
            var bmi = new BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -h; // top-down
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0; // BI_RGB
            void* bits;
            var dib = PInvoke.CreateDIBSection(memDc, &bmi, DIB_USAGE.DIB_RGB_COLORS, &bits, HANDLE.Null, 0);
            if (dib.IsNull || bits == null) throw new InvalidOperationException($"CreateDIBSection failed for {w}x{h}");
            try
            {
                var old = PInvoke.SelectObject(memDc, (HGDIOBJ)dib.Value);
                long tb = Stopwatch.GetTimestamp();
                // SRCCOPY without CAPTUREBLT: with DWM composition layered windows are included anyway, and
                // CAPTUREBLT can make the cursor flicker on some systems.
                bool ok = PInvoke.BitBlt(memDc, 0, 0, w, h, screenDc, screenRect.X, screenRect.Y, ROP_CODE.SRCCOPY);
                PInvoke.GdiFlush();
                double blt = Stopwatch.GetElapsedTime(tb).TotalMilliseconds;
                PInvoke.SelectObject(memDc, old);
                if (!ok) throw new InvalidOperationException($"BitBlt failed for {screenRect}");

                long tc = Stopwatch.GetTimestamp();
                var dstBase = (byte*)dst.Address;
                for (int y = 0; y < h; y++)
                {
                    var s = (uint*)((byte*)bits + (long)y * w * 4);
                    var d = (uint*)(dstBase + (long)(at.Y + y) * dst.Stride + (long)at.X * 4);
                    CopyOpaque(s, d, w);
                }
                return (blt, Stopwatch.GetElapsedTime(tc).TotalMilliseconds);
            }
            finally
            {
                PInvoke.DeleteObject((HGDIOBJ)dib.Value);
            }
        }
        finally
        {
            PInvoke.DeleteDC(memDc);
            _ = PInvoke.ReleaseDC(HWND.Null, screenDc);
        }
    }

    /// <summary>GDI leaves alpha 0 in 32-bpp DIBs; copy a row and force alpha to 255 (8 pixels per op with AVX2).</summary>
    private static void CopyOpaque(uint* src, uint* dst, int count)
    {
        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            var alpha = Vector256.Create(0xFF000000u);
            for (; i <= count - 8; i += 8) Vector256.Store(Vector256.Load(src + i) | alpha, dst + i);
        }
        for (; i < count; i++) dst[i] = src[i] | 0xFF000000u;
    }
}

/// <summary>Reads back an arbitrary screen rectangle (harness verification of what is actually on screen).</summary>
public static class ScreenReader
{
    public static PixelBuffer Grab(PxRect screenRect)
    {
        var buf = PixelBuffer.Allocate(screenRect.Size, clear: false);
        try
        {
            GdiCaptureBackend.BlitInto(screenRect, buf, PxPoint.Origin);
            buf.IsOpaque = true;
            return buf;
        }
        catch
        {
            buf.Dispose();
            throw;
        }
    }
}
