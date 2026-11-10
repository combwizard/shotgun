using System.Diagnostics;
using Shotgun.Core.Diagnostics;
using Windows.Win32.Foundation;

namespace Shotgun.Platform.Windows.Capture;

/// <summary>
/// One D3D11 device per adapter, shared by the duplications of all its outputs. A device costs 15-50 MB of private
/// memory and 15-180 ms to create (FRICTION P4-6), so outputs share it instead of owning one each. The immediate
/// context is not thread-safe: every context call goes through <see cref="Lock"/>, and the device is also marked
/// multithread-protected because DXGI uses it from AcquireNextFrame on the capture threads.
/// </summary>
internal sealed unsafe class DxgiDevice : IDisposable
{
    private static readonly Guid IID_ID3D11Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");

    private DxgiDevice(void* device, void* context, long luid, double createMs)
    {
        Device = device;
        Context = context;
        Luid = luid;
        CreateMs = createMs;
    }

    public void* Device { get; private set; }

    public void* Context { get; private set; }

    public long Luid { get; }

    public double CreateMs { get; }

    /// <summary>Held around every immediate-context call (CopyResource, Map, Unmap).</summary>
    public object Lock { get; } = new();

    public static DxgiDevice Create(void* adapter, long luid)
    {
        long t0 = Stopwatch.GetTimestamp();
        var (device, context, level) = DxgiInterop.CreateDevice(adapter);
        // ID3D11Multithread::SetMultithreadProtected(TRUE) (slot 5): the runtime then serializes its own use of the
        // context too. Missing before D3D 11.4: our lock alone covers our calls.
        if (DxgiInterop.QueryInterface((void*)context, IID_ID3D11Multithread, out var mt) >= 0 && mt != null)
        {
            ((delegate* unmanaged[Stdcall]<void*, int, int>)(*(void***)mt)[5])(mt, 1);
            DxgiInterop.Release(mt);
        }
        double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        Log.Info($"dxgi: D3D11 device (feature level {(int)level >> 12}.{((int)level >> 8) & 0xF}) created for adapter {luid:X} in {ms:F1} ms");
        return new DxgiDevice((void*)device, (void*)context, luid, ms);
    }

    public void Dispose()
    {
        lock (Lock)
        {
            DxgiInterop.Release(Context);
            Context = null;
            DxgiInterop.Release(Device);
            Device = null;
        }
    }
}

/// <summary>The shared devices, by adapter LUID. Thread-safe.</summary>
internal sealed unsafe class DxgiDevicePool : IDisposable
{
    private readonly Dictionary<long, DxgiDevice> _devices = [];

    public int Count
    {
        get
        {
            lock (_devices) return _devices.Count;
        }
    }

    public DxgiDevice Get(void* adapter)
    {
        var desc = DxgiInterop.GetAdapterDesc1(adapter);
        long luid = Key(desc.AdapterLuid);
        lock (_devices)
        {
            if (_devices.TryGetValue(luid, out var d)) return d;
            d = DxgiDevice.Create(adapter, luid);
            _devices[luid] = d;
            return d;
        }
    }

    /// <summary>Releases every device (duplications must have been released first).</summary>
    public void ReleaseAll()
    {
        lock (_devices)
        {
            foreach (var d in _devices.Values) d.Dispose();
            _devices.Clear();
        }
    }

    public void Dispose() => ReleaseAll();

    private static long Key(LUID l) => ((long)l.HighPart << 32) | l.LowPart;
}
