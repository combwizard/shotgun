using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;

namespace Shotgun.Platform.Windows.Capture;

/// <summary>
/// The handful of DXGI / Direct3D 11 COM calls Desktop Duplication needs, as raw vtable calls (FRICTION P4-1).
/// CsWin32 generates COM interfaces as <c>[ComImport]</c> types, which need built-in COM marshalling; trimming
/// (the self-contained single file) turns that off, so they would fail at runtime. Every slot index below was read
/// from the Windows SDK headers (dxgi.h, dxgi1_2.h, dxgi1_5.h, dxgi1_6.h, d3d11.h, C vtable structs), counting
/// IUnknown's three methods. Pointers are owned by whoever obtained them and released with <see cref="Release"/>.
/// Structs, enums and HRESULTs do come from CsWin32 (they need no marshalling).
/// </summary>
internal static unsafe partial class DxgiInterop
{
    public static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    public static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    public static readonly Guid IID_IDXGIOutput5 = new("80a07424-ab52-42eb-833c-0c42fd282d98");
    public static readonly Guid IID_IDXGIOutput6 = new("068346e8-aaec-4b84-add7-137f513f77a1");
    public static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    public const uint D3D11_SDK_VERSION = 7;

    // ---------------------------------------------------------------- exports

    [LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(Guid* riid, void** factory);

    // Primitive parameter types only: the LibraryImport generator cannot see CsWin32's generated enums (one source
    // generator never sees another's output; FRICTION P4-2).
    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(void* adapter, int driverType, nint software, uint flags,
        int* featureLevels, uint featureLevelCount, uint sdkVersion, void** device, int* featureLevel, void** context);

    public static void* CreateFactory1()
    {
        void* f;
        var iid = IID_IDXGIFactory1;
        Check(CreateDXGIFactory1(&iid, &f), "CreateDXGIFactory1");
        return f;
    }

    /// <summary>A hardware D3D11 device on <paramref name="adapter"/> (BGRA support, no debug layer).</summary>
    public static (nint Device, nint Context, D3D_FEATURE_LEVEL Level) CreateDevice(void* adapter)
    {
        var levels = stackalloc D3D_FEATURE_LEVEL[] { D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_10_0 };
        void* device, context;
        D3D_FEATURE_LEVEL got;
        // With an explicit adapter the driver type must be UNKNOWN.
        Check(D3D11CreateDevice(adapter, (int)D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_UNKNOWN, 0, (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            (int*)levels, 4, D3D11_SDK_VERSION, &device, (int*)&got, &context), "D3D11CreateDevice");
        return ((nint)device, (nint)context, got);
    }

    // ---------------------------------------------------------------- IUnknown (slots 0-2)

    private static void** Vtbl(void* p) => *(void***)p;

    public static int QueryInterface(void* p, in Guid iid, out void* result)
    {
        void* r = null;
        int hr;
        fixed (Guid* g = &iid) hr = ((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Vtbl(p)[0])(p, g, &r);
        result = r;
        return hr;
    }

    public static void Release(void* p)
    {
        if (p != null) ((delegate* unmanaged[Stdcall]<void*, uint>)Vtbl(p)[2])(p);
    }

    public static void Release(nint p) => Release((void*)p);

    // ---------------------------------------------------------------- IDXGIFactory1

    /// <summary>IDXGIFactory1::EnumAdapters1 (slot 12). DXGI_ERROR_NOT_FOUND past the last adapter.</summary>
    public static int EnumAdapters1(void* factory, uint index, out void* adapter)
    {
        void* a = null;
        int hr = ((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Vtbl(factory)[12])(factory, index, &a);
        adapter = a;
        return hr;
    }

    /// <summary>IDXGIFactory1::IsCurrent (slot 13): false once adapters or outputs changed since the factory was made.</summary>
    public static bool IsCurrent(void* factory) => ((delegate* unmanaged[Stdcall]<void*, int>)Vtbl(factory)[13])(factory) != 0;

    // ---------------------------------------------------------------- IDXGIAdapter1

    /// <summary>IDXGIAdapter::EnumOutputs (slot 7).</summary>
    public static int EnumOutputs(void* adapter, uint index, out void* output)
    {
        void* o = null;
        int hr = ((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Vtbl(adapter)[7])(adapter, index, &o);
        output = o;
        return hr;
    }

    /// <summary>IDXGIAdapter1::GetDesc1 (slot 10).</summary>
    public static DXGI_ADAPTER_DESC1 GetAdapterDesc1(void* adapter)
    {
        DXGI_ADAPTER_DESC1 d;
        Check(((delegate* unmanaged[Stdcall]<void*, DXGI_ADAPTER_DESC1*, int>)Vtbl(adapter)[10])(adapter, &d), "IDXGIAdapter1::GetDesc1");
        return d;
    }

    // ---------------------------------------------------------------- IDXGIOutput*

    /// <summary>IDXGIOutput6::GetDesc1 (slot 27): colour space, bits per colour, luminance range.</summary>
    public static DXGI_OUTPUT_DESC1 GetOutputDesc1(void* output6)
    {
        DXGI_OUTPUT_DESC1 d;
        Check(((delegate* unmanaged[Stdcall]<void*, DXGI_OUTPUT_DESC1*, int>)Vtbl(output6)[27])(output6, &d), "IDXGIOutput6::GetDesc1");
        return d;
    }

    /// <summary>IDXGIOutput1::DuplicateOutput (slot 22).</summary>
    public static int DuplicateOutput(void* output1, void* device, out void* duplication)
    {
        void* d = null;
        int hr = ((delegate* unmanaged[Stdcall]<void*, void*, void**, int>)Vtbl(output1)[22])(output1, device, &d);
        duplication = d;
        return hr;
    }

    /// <summary>IDXGIOutput5::DuplicateOutput1 (slot 26): the first of <paramref name="formats"/> the output can deliver.</summary>
    public static int DuplicateOutput1(void* output5, void* device, ReadOnlySpan<DXGI_FORMAT> formats, out void* duplication)
    {
        void* d = null;
        int hr;
        fixed (DXGI_FORMAT* f = formats)
        {
            hr = ((delegate* unmanaged[Stdcall]<void*, void*, uint, uint, DXGI_FORMAT*, void**, int>)Vtbl(output5)[26])(output5, device, 0, (uint)formats.Length, f, &d);
        }
        duplication = d;
        return hr;
    }

    // ---------------------------------------------------------------- IDXGIOutputDuplication

    /// <summary>IDXGIOutputDuplication::GetDesc (slot 7).</summary>
    public static DXGI_OUTDUPL_DESC GetDuplicationDesc(void* dup)
    {
        DXGI_OUTDUPL_DESC d;
        ((delegate* unmanaged[Stdcall]<void*, DXGI_OUTDUPL_DESC*, void>)Vtbl(dup)[7])(dup, &d);
        return d;
    }

    /// <summary>IDXGIOutputDuplication::AcquireNextFrame (slot 8).</summary>
    public static int AcquireNextFrame(void* dup, uint timeoutMs, out DXGI_OUTDUPL_FRAME_INFO info, out void* resource)
    {
        DXGI_OUTDUPL_FRAME_INFO fi;
        void* r = null;
        int hr = ((delegate* unmanaged[Stdcall]<void*, uint, DXGI_OUTDUPL_FRAME_INFO*, void**, int>)Vtbl(dup)[8])(dup, timeoutMs, &fi, &r);
        info = fi;
        resource = r;
        return hr;
    }

    /// <summary>IDXGIOutputDuplication::MapDesktopSurface (slot 12): only when the desktop image is in system memory.</summary>
    public static int MapDesktopSurface(void* dup, out DXGI_MAPPED_RECT mapped)
    {
        DXGI_MAPPED_RECT m;
        int hr = ((delegate* unmanaged[Stdcall]<void*, DXGI_MAPPED_RECT*, int>)Vtbl(dup)[12])(dup, &m);
        mapped = m;
        return hr;
    }

    /// <summary>IDXGIOutputDuplication::UnMapDesktopSurface (slot 13).</summary>
    public static int UnMapDesktopSurface(void* dup) => ((delegate* unmanaged[Stdcall]<void*, int>)Vtbl(dup)[13])(dup);

    /// <summary>IDXGIOutputDuplication::ReleaseFrame (slot 14).</summary>
    public static int ReleaseFrame(void* dup) => ((delegate* unmanaged[Stdcall]<void*, int>)Vtbl(dup)[14])(dup);

    // ---------------------------------------------------------------- ID3D11Device / ID3D11DeviceContext / ID3D11Texture2D

    /// <summary>ID3D11Device::CreateTexture2D (slot 5), no initial data.</summary>
    public static int CreateTexture2D(void* device, in D3D11_TEXTURE2D_DESC desc, out void* texture)
    {
        void* t = null;
        int hr;
        fixed (D3D11_TEXTURE2D_DESC* d = &desc) hr = ((delegate* unmanaged[Stdcall]<void*, D3D11_TEXTURE2D_DESC*, void*, void**, int>)Vtbl(device)[5])(device, d, null, &t);
        texture = t;
        return hr;
    }

    /// <summary>ID3D11Texture2D::GetDesc (slot 10).</summary>
    public static D3D11_TEXTURE2D_DESC GetTextureDesc(void* texture)
    {
        D3D11_TEXTURE2D_DESC d;
        ((delegate* unmanaged[Stdcall]<void*, D3D11_TEXTURE2D_DESC*, void>)Vtbl(texture)[10])(texture, &d);
        return d;
    }

    /// <summary>ID3D11DeviceContext::Map (slot 14).</summary>
    public static int Map(void* context, void* resource, D3D11_MAP mapType, out D3D11_MAPPED_SUBRESOURCE mapped)
    {
        D3D11_MAPPED_SUBRESOURCE m;
        int hr = ((delegate* unmanaged[Stdcall]<void*, void*, uint, D3D11_MAP, uint, D3D11_MAPPED_SUBRESOURCE*, int>)Vtbl(context)[14])(context, resource, 0, mapType, 0, &m);
        mapped = m;
        return hr;
    }

    /// <summary>ID3D11DeviceContext::Unmap (slot 15).</summary>
    public static void Unmap(void* context, void* resource) =>
        ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)Vtbl(context)[15])(context, resource, 0);

    /// <summary>ID3D11DeviceContext::CopyResource (slot 47).</summary>
    public static void CopyResource(void* context, void* dst, void* src) =>
        ((delegate* unmanaged[Stdcall]<void*, void*, void*, void>)Vtbl(context)[47])(context, dst, src);

    /// <summary>ID3D11DeviceContext::Flush (slot 111).</summary>
    public static void Flush(void* context) => ((delegate* unmanaged[Stdcall]<void*, void>)Vtbl(context)[111])(context);

    /// <summary>ID3D11DeviceContext::ClearState (slot 110).</summary>
    public static void ClearState(void* context) => ((delegate* unmanaged[Stdcall]<void*, void>)Vtbl(context)[110])(context);

    public static readonly Guid IID_IDXGIDevice3 = new("6007896c-3244-4afd-bf18-a6d3beda5023");

    /// <summary>IDXGIDevice3::Trim (slot 17): lets the driver drop the memory it keeps for the device (ClearState first).</summary>
    public static void Trim(void* dxgiDevice3) => ((delegate* unmanaged[Stdcall]<void*, void>)Vtbl(dxgiDevice3)[17])(dxgiDevice3);

    // ---------------------------------------------------------------- HRESULTs

    public static readonly int AccessLost = HRESULT.DXGI_ERROR_ACCESS_LOST.Value;
    public static readonly int WaitTimeout = HRESULT.DXGI_ERROR_WAIT_TIMEOUT.Value;
    public static readonly int NotFound = HRESULT.DXGI_ERROR_NOT_FOUND.Value;
    public static readonly int Unsupported = HRESULT.DXGI_ERROR_UNSUPPORTED.Value;
    public static readonly int InvalidCall = HRESULT.DXGI_ERROR_INVALID_CALL.Value;
    public static readonly int SessionDisconnected = HRESULT.DXGI_ERROR_SESSION_DISCONNECTED.Value;
    public static readonly int DeviceRemoved = HRESULT.DXGI_ERROR_DEVICE_REMOVED.Value;
    public static readonly int NotCurrentlyAvailable = HRESULT.DXGI_ERROR_NOT_CURRENTLY_AVAILABLE.Value;
    public static readonly int AccessDenied = HRESULT.E_ACCESSDENIED.Value;

    public static string Describe(int hr)
    {
        string name = hr == AccessLost ? "DXGI_ERROR_ACCESS_LOST"
            : hr == WaitTimeout ? "DXGI_ERROR_WAIT_TIMEOUT"
            : hr == NotFound ? "DXGI_ERROR_NOT_FOUND"
            : hr == Unsupported ? "DXGI_ERROR_UNSUPPORTED"
            : hr == InvalidCall ? "DXGI_ERROR_INVALID_CALL"
            : hr == SessionDisconnected ? "DXGI_ERROR_SESSION_DISCONNECTED"
            : hr == DeviceRemoved ? "DXGI_ERROR_DEVICE_REMOVED"
            : hr == NotCurrentlyAvailable ? "DXGI_ERROR_NOT_CURRENTLY_AVAILABLE"
            : hr == AccessDenied ? "E_ACCESSDENIED"
            : "";
        return $"0x{hr:X8}{(name.Length > 0 ? " " + name : "")}";
    }

    public static void Check(int hr, string what)
    {
        if (hr < 0) throw new DxgiException(hr, what);
    }
}

/// <summary>A failed DXGI / D3D11 call, with its HRESULT.</summary>
public sealed class DxgiException : Exception
{
    public DxgiException() { }

    public DxgiException(string message) : base(message) { }

    public DxgiException(string message, Exception inner) : base(message, inner) { }

    internal DxgiException(int hr, string what) : base($"{what} failed: {DxgiInterop.Describe(hr)}") => HResult = hr;
}

/// <summary>DXGI_MAPPED_RECT (declared here: CsWin32 would pull it in only through IDXGISurface).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DXGI_MAPPED_RECT
{
    public int Pitch;
    public byte* pBits;
}
