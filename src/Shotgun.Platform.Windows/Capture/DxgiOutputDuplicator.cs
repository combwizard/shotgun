using System.Diagnostics;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;

namespace Shotgun.Platform.Windows.Capture;

/// <summary>What a DXGI backend keeps alive between captures (V1.md 2.4: "keep duplications warm only if that pays off").</summary>
public enum DxgiKeepPolicy
{
    /// <summary>Everything is created for a capture and released after it (the default: FRICTION P4-7).</summary>
    Nothing,

    /// <summary>The D3D11 device stays; the duplication and the staging texture are per capture (+50 MB idle working set).</summary>
    Device,

    /// <summary>Device, duplication and staging texture stay between captures.</summary>
    Duplication,
}

/// <summary>Outcome of one output's DXGI capture.</summary>
/// <param name="Ok">The output's pixels are in the frame.</param>
/// <param name="AccessLost">DXGI_ERROR_ACCESS_LOST (mode change, secure desktop, fullscreen exclusive); the duplication was released.</param>
/// <param name="Failure">Why it failed (null on success).</param>
/// <param name="Detail">Timing breakdown.</param>
/// <param name="ConvertMs">Time of the pixel conversion (tone map on HDR, copy on SDR) when it succeeded.</param>
internal readonly record struct DxgiOutcome(bool Ok, bool AccessLost, string? Failure, bool Hdr, string Detail, double? ConvertMs = null);

/// <summary>
/// Desktop Duplication of one output: the duplication (BGRA8 on SDR, float16 on HDR via DuplicateOutput1) on its
/// adapter's shared D3D11 device (<see cref="DxgiDevicePool"/>), and a CPU-readable staging texture. One capture
/// acquires one frame with a desktop image, copies it to the staging texture, maps it and writes it upright into the
/// shared frame (tone-mapped on HDR); only the copy and the map hold the device lock, the conversion runs in
/// parallel with the other outputs. Not thread-safe itself: one capture at a time per output.
/// </summary>
internal sealed unsafe class DxgiOutputDuplicator : IDisposable
{
    private static readonly DXGI_FORMAT[] s_sdrFormats = [DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM];
    private static readonly DXGI_FORMAT[] s_hdrFormats = [DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT];

    private readonly DxgiDevicePool _pool;
    private DxgiDevice? _dev;
    private void* _output; // IDXGIOutput1 (DuplicateOutput) or IDXGIOutput5 (DuplicateOutput1)
    private bool _hasOutput5;
    private void* _dup;
    private bool _dupHdr;
    private void* _staging;
    private D3D11_TEXTURE2D_DESC _stagingDesc;
    private bool _stagingHoldsLastFrame;
    private bool _injectAccessLost;
    private bool _injectUnexpected;

    public DxgiOutputDuplicator(string deviceName, DxgiDevicePool pool)
    {
        DeviceName = deviceName;
        _pool = pool;
    }

    public string DeviceName { get; }

    /// <summary>How many duplications this output has created (the harness checks recreation after a loss).</summary>
    public int DuplicationsCreated { get; private set; }

    public bool HasDevice => _dev != null;

    public bool HasDuplication => _dup != null;

    /// <summary>
    /// Test hook (<c>--selftest-capture</c>): releases this output's real duplication now and makes the next capture
    /// report DXGI_ERROR_ACCESS_LOST, exactly as a mode change would. No display setting is touched.
    /// </summary>
    public void SimulateAccessLost()
    {
        ReleaseDuplication();
        _injectAccessLost = true;
    }

    /// <summary>
    /// Test hook (<c>--selftest-capture</c>): the next capture throws an exception that is not a
    /// <see cref="DxgiException"/> (a driver or interop bug), which must cost only this output, not the capture.
    /// </summary>
    public void SimulateUnexpectedError() => _injectUnexpected = true;

    /// <summary>
    /// Captures the output into <paramref name="frame"/> at <paramref name="at"/> (frame-local position of the
    /// output's desktop rectangle).
    /// </summary>
    /// <param name="info">The output's DXGI description (HDR state, rotation, levels).</param>
    /// <param name="firstFrameTimeoutMs">How long AcquireNextFrame may wait for the first frame of a new duplication.</param>
    /// <param name="sdrWhite">Current SDR white level of an HDR output (re-read per capture: the slider sends no display change).</param>
    public DxgiOutcome Capture(PixelBuffer frame, PxPoint at, PxSize desktop, DisplayOutput info, DxgiKeepPolicy keep, uint firstFrameTimeoutMs,
        Func<double>? sdrWhite = null)
    {
        long t0 = Stopwatch.GetTimestamp();
        double tDevice = 0, tDup = 0, tAcquire = 0, tCopy = 0, tConvert = 0;
        long highlights = 0;
        bool hdr = info.IsHdr;
        string? failure = null;
        bool lost = false;
        try
        {
            if (_injectUnexpected)
            {
                _injectUnexpected = false;
                throw new InvalidOperationException("simulated unexpected error in the DXGI capture (not a DXGI_ERROR)");
            }
            if (_injectAccessLost)
            {
                _injectAccessLost = false;
                lost = true;
                failure = "DXGI_ERROR_ACCESS_LOST (simulated: our duplication was released)";
                return Done();
            }

            long ts = Stopwatch.GetTimestamp();
            EnsureDevice(info);
            tDevice = Ms(ts);

            ts = Stopwatch.GetTimestamp();
            bool fresh = false;
            if (_dup != null && _dupHdr != hdr) ReleaseDuplication(); // HDR was toggled: the format changes
            if (_dup == null)
            {
                int hr = CreateDuplication(hdr);
                if (hr < 0)
                {
                    failure = $"{(_hasOutput5 ? "DuplicateOutput1" : "DuplicateOutput")} failed: {DxgiInterop.Describe(hr)}";
                    lost = hr == DxgiInterop.AccessLost;
                    return Done();
                }
                fresh = true;
            }
            tDup = Ms(ts);

            var dd = DxgiInterop.GetDuplicationDesc(_dup);
            var rotation = RotationMapping.FromDxgi((int)dd.Rotation);
            var surfaceSize = RotationMapping.SurfaceSize(rotation, desktop);
            if (dd.ModeDesc.Width != surfaceSize.Width || dd.ModeDesc.Height != surfaceSize.Height)
            {
                failure = $"duplication mode {dd.ModeDesc.Width}x{dd.ModeDesc.Height} rotation {rotation} does not match the desktop {desktop}";
                ReleaseDuplication();
                return Done();
            }

            ts = Stopwatch.GetTimestamp();
            long acquireStart = ts;
            var source = new FrameSource(this);
            var acq = DuplicationAcquire.Run(source, fresh, firstFrameTimeoutMs, () => Ms(acquireStart));
            void* resource = source.Resource;
            var fi = source.Info;
            tAcquire = Ms(ts);
            if (acq.Hr == DxgiInterop.WaitTimeout)
            {
                if (!fresh && _stagingHoldsLastFrame && _staging != null)
                {
                    // Unchanged since the last capture (no present since): the staging texture is the current image.
                    if (!MapAndConvert(_staging, _stagingDesc, rotation, frame, at, desktop, hdr, info, sdrWhite, out tConvert, out highlights, out failure)) return Done();
                    return Done(note: "unchanged since the last capture (kept frame)");
                }
                failure = fresh
                    ? $"a new duplication had no desktop image within its {firstFrameTimeoutMs} ms budget: {acq.ElapsedMs:F1} ms elapsed, {acq.Calls} AcquireNextFrame call(s), {acq.EmptyFrames} empty frame(s), {acq.Timeouts} wait timeout(s)"
                    : "a kept duplication had no image (DXGI_ERROR_WAIT_TIMEOUT)";
                ReleaseDuplication();
                return Done();
            }
            if (acq.Hr < 0)
            {
                lost = acq.Hr == DxgiInterop.AccessLost;
                failure = $"AcquireNextFrame failed after {acq.ElapsedMs:F1} ms: {DxgiInterop.Describe(acq.Hr)}";
                ReleaseDuplication();
                return Done();
            }

            int waits = acq.EmptyFrames + acq.Timeouts;
            string frameNote = $"frame: accumulated {fi.AccumulatedFrames}{(waits > 0 ? $", after {acq.EmptyFrames} empty frame(s) and {acq.Timeouts} wait timeout(s) in {acq.ElapsedMs:F1} ms" : "")}";
            bool released = false;
            try
            {
                ts = Stopwatch.GetTimestamp();
                if (dd.DesktopImageInSystemMemory)
                {
                    int m = DxgiInterop.MapDesktopSurface(_dup, out var mapped);
                    if (m < 0)
                    {
                        failure = $"MapDesktopSurface failed: {DxgiInterop.Describe(m)}";
                        return Done();
                    }
                    try
                    {
                        tCopy = Ms(ts);
                        long tc = Stopwatch.GetTimestamp();
                        var fmt = hdr && _dupHdr ? DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT : DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM;
                        if (!Convert((nint)mapped.pBits, mapped.Pitch, fmt, rotation, frame, at, desktop, info, sdrWhite, out failure, out highlights)) return Done();
                        tConvert = Ms(tc);
                    }
                    finally
                    {
                        DxgiInterop.UnMapDesktopSurface(_dup);
                    }
                    return Done(note: frameNote + ", system-memory surface");
                }

                if (DxgiInterop.QueryInterface(resource, DxgiInterop.IID_ID3D11Texture2D, out var tex) < 0 || tex == null)
                {
                    failure = "the acquired resource is not an ID3D11Texture2D";
                    return Done();
                }
                try
                {
                    var desc = DxgiInterop.GetTextureDesc(tex);
                    if (!EnsureStaging(desc, out failure)) return Done();
                    lock (_dev!.Lock) DxgiInterop.CopyResource(_dev.Context, _staging, tex);
                }
                finally
                {
                    DxgiInterop.Release(tex);
                }
                // Map waits for the copy; the frame can go back to DWM as soon as its pixels are in the staging texture.
                int hm;
                D3D11_MAPPED_SUBRESOURCE map;
                lock (_dev.Lock) hm = DxgiInterop.Map(_dev.Context, _staging, D3D11_MAP.D3D11_MAP_READ, out map);
                tCopy = Ms(ts);
                DxgiInterop.ReleaseFrame(_dup);
                released = true;
                if (hm < 0)
                {
                    failure = $"Map of the staging texture failed: {DxgiInterop.Describe(hm)}";
                    return Done();
                }
                try
                {
                    long tc = Stopwatch.GetTimestamp();
                    if (!Convert((nint)map.pData, (int)map.RowPitch, _stagingDesc.Format, rotation, frame, at, desktop, info, sdrWhite, out failure, out highlights)) return Done();
                    tConvert = Ms(tc);
                }
                finally
                {
                    lock (_dev.Lock) DxgiInterop.Unmap(_dev.Context, _staging);
                }
                _stagingHoldsLastFrame = true;
                return Done(note: frameNote);
            }
            finally
            {
                if (!released && _dup != null) DxgiInterop.ReleaseFrame(_dup);
                DxgiInterop.Release(resource);
            }
        }
        catch (DxgiException ex)
        {
            failure = ex.Message;
            lost = ex.HResult == DxgiInterop.AccessLost;
            ReleaseDuplication();
            return Done();
        }
        finally
        {
            // Keep policy: what survives until the next capture.
            if (keep != DxgiKeepPolicy.Duplication || failure != null) ReleaseDuplication();
            if (keep == DxgiKeepPolicy.Nothing) ReleaseDevice(); // the backend then releases the pool's devices
        }

        DxgiOutcome Done(string? note = null)
        {
            string detail = $"device {tDevice:F1} + duplication {tDup:F1} + acquire {tAcquire:F1} + copy/map {tCopy:F1} + {(hdr ? "tone map" : "copy")} {tConvert:F1} = {Ms(t0):F1} ms" +
                            (hdr && failure == null ? $"; {highlights} px on the highlight path" : "") + (note != null ? $"; {note}" : "");
            return new DxgiOutcome(failure == null, lost, failure, hdr, detail, failure == null ? tConvert : null);
        }
    }

    /// <summary>
    /// This duplication as <see cref="IDuplicationFrames"/> for <see cref="DuplicationAcquire.Run"/> (the waiting rules
    /// live there and are unit-tested). Holds the last acquired frame's info and resource. (Forcing a present with an
    /// invisible window of our own was tried and made no difference: FRICTION P4-5.)
    /// </summary>
    private sealed class FrameSource(DxgiOutputDuplicator owner) : IDuplicationFrames
    {
        public DXGI_OUTDUPL_FRAME_INFO Info;
        public void* Resource;

        public int Acquire(uint timeoutMs, out bool hasImage)
        {
            int hr = DxgiInterop.AcquireNextFrame(owner._dup, timeoutMs, out var fi, out var resource);
            Info = fi;
            Resource = hr >= 0 ? resource : null;
            hasImage = hr >= 0 && fi.LastPresentTime != 0;
            return hr;
        }

        public void ReleaseEmpty()
        {
            DxgiInterop.ReleaseFrame(owner._dup);
            DxgiInterop.Release(Resource);
            Resource = null;
        }
    }

    private bool MapAndConvert(void* staging, D3D11_TEXTURE2D_DESC desc, SurfaceRotation rotation, PixelBuffer frame, PxPoint at, PxSize desktop, bool hdr,
        DisplayOutput info, Func<double>? sdrWhite, out double convertMs, out long highlightPixels, out string? failure)
    {
        convertMs = 0;
        highlightPixels = 0;
        int hm;
        D3D11_MAPPED_SUBRESOURCE map;
        lock (_dev!.Lock) hm = DxgiInterop.Map(_dev.Context, staging, D3D11_MAP.D3D11_MAP_READ, out map);
        if (hm < 0)
        {
            failure = $"Map of the kept staging texture failed: {DxgiInterop.Describe(hm)}";
            return false;
        }
        try
        {
            long tc = Stopwatch.GetTimestamp();
            bool ok = Convert((nint)map.pData, (int)map.RowPitch, desc.Format, rotation, frame, at, desktop, info, sdrWhite, out failure, out highlightPixels);
            convertMs = Ms(tc);
            return ok;
        }
        finally
        {
            lock (_dev.Lock) DxgiInterop.Unmap(_dev.Context, staging);
        }
    }

    /// <param name="highlightPixels">HDR: pixels that took the tone map's per-pixel (highlight or out-of-gamut) path.</param>
    private static bool Convert(nint bits, int pitch, DXGI_FORMAT format, SurfaceRotation rotation, PixelBuffer frame, PxPoint at, PxSize desktop,
        DisplayOutput info, Func<double>? sdrWhite, out string? failure, out long highlightPixels)
    {
        failure = null;
        highlightPixels = 0;
        switch (format)
        {
            case DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM:
                SurfaceCopy.CopyBgra8(bits, pitch, desktop, rotation, frame, at, maxParallelism: 4);
                return true;
            case DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT:
                double white = sdrWhite?.Invoke() ?? info.SdrWhiteNits;
                highlightPixels = HdrToneMapper.For(white, info.MaxLuminanceNits).Convert(bits, pitch, desktop, rotation, frame, at);
                return true;
            default:
                failure = $"unexpected duplication format {format}";
                return false;
        }
    }

    private void EnsureDevice(DisplayOutput info)
    {
        if (_dev != null && _dev.Device != null) return;
        if (_output != null) ReleaseDevice(); // the pool released our device (display change): start over
        void* factory = DxgiInterop.CreateFactory1();
        void* adapter = null, output = null;
        try
        {
            // The output by device name (indices can shift after a display change).
            if (!Find(factory, info, out adapter, out output)) throw new DxgiException($"no DXGI output named {DeviceName}");
            _dev = _pool.Get(adapter);
            if (DxgiInterop.QueryInterface(output, DxgiInterop.IID_IDXGIOutput5, out var o5) >= 0 && o5 != null)
            {
                _output = o5;
                _hasOutput5 = true;
            }
            else
            {
                DxgiInterop.Check(DxgiInterop.QueryInterface(output, DxgiInterop.IID_IDXGIOutput1, out var o1), "QueryInterface(IDXGIOutput1)");
                _output = o1;
                _hasOutput5 = false;
            }
        }
        catch
        {
            ReleaseDevice();
            throw;
        }
        finally
        {
            DxgiInterop.Release(output);
            DxgiInterop.Release(adapter);
            DxgiInterop.Release(factory);
        }
    }

    private static bool Find(void* factory, DisplayOutput info, out void* adapter, out void* output)
    {
        for (uint a = 0; DxgiInterop.EnumAdapters1(factory, a, out var ad) >= 0; a++)
        {
            for (uint o = 0; DxgiInterop.EnumOutputs(ad, o, out var op) >= 0; o++)
            {
                if (DxgiInterop.QueryInterface(op, DxgiInterop.IID_IDXGIOutput6, out var o6) >= 0 && o6 != null)
                {
                    var d = DxgiInterop.GetOutputDesc1(o6);
                    DxgiInterop.Release(o6);
                    if (string.Equals(d.DeviceName.ToString(), info.DeviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        adapter = ad;
                        output = op;
                        return true;
                    }
                }
                DxgiInterop.Release(op);
            }
            DxgiInterop.Release(ad);
        }
        adapter = output = null;
        return false;
    }

    private int CreateDuplication(bool hdr)
    {
        void* dup;
        int hr = _hasOutput5
            ? DxgiInterop.DuplicateOutput1(_output, _dev!.Device, hdr ? s_hdrFormats : s_sdrFormats, out dup)
            : DxgiInterop.DuplicateOutput(_output, _dev!.Device, out dup);
        if (hr < 0) return hr;
        _dup = dup;
        _dupHdr = hdr && _hasOutput5;
        _stagingHoldsLastFrame = false;
        DuplicationsCreated++;
        return hr;
    }

    private bool EnsureStaging(D3D11_TEXTURE2D_DESC src, out string? failure)
    {
        failure = null;
        if (_staging != null && _stagingDesc.Width == src.Width && _stagingDesc.Height == src.Height && _stagingDesc.Format == src.Format) return true;
        ReleaseStaging();
        var d = new D3D11_TEXTURE2D_DESC
        {
            Width = src.Width,
            Height = src.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = src.Format,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_STAGING,
            BindFlags = 0,
            CPUAccessFlags = D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ,
            MiscFlags = 0,
        };
        int hr = DxgiInterop.CreateTexture2D(_dev!.Device, d, out var t);
        if (hr < 0)
        {
            failure = $"CreateTexture2D (staging {src.Width}x{src.Height} {src.Format}) failed: {DxgiInterop.Describe(hr)}";
            return false;
        }
        _staging = t;
        _stagingDesc = d;
        return true;
    }

    private void ReleaseStaging()
    {
        DxgiInterop.Release(_staging);
        _staging = null;
        _stagingHoldsLastFrame = false;
    }

    public void ReleaseDuplication()
    {
        ReleaseStaging();
        DxgiInterop.Release(_dup);
        _dup = null;
    }

    /// <summary>Releases the duplication and the output and lets go of the shared device (the pool owns it).</summary>
    public void ReleaseDevice()
    {
        ReleaseDuplication();
        DxgiInterop.Release(_output);
        _output = null;
        _dev = null;
    }

    public void Dispose() => ReleaseDevice();

    private static double Ms(long from) => Stopwatch.GetElapsedTime(from).TotalMilliseconds;

    public override string ToString() => $"dxgi {DeviceName}: device {HasDevice}, duplication {HasDuplication}, created {DuplicationsCreated}";
}
