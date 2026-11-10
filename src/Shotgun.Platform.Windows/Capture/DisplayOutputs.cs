using System.Diagnostics;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dxgi.Common;

namespace Shotgun.Platform.Windows.Capture;

/// <summary>One display output as DXGI and DisplayConfig see it (V1.md 2.4, HDR detection).</summary>
/// <param name="DeviceName">GDI device name; the same string <see cref="MonitorInfo.DeviceName"/> carries.</param>
/// <param name="DesktopBounds">The output's desktop rectangle (virtual-screen pixels, upright).</param>
/// <param name="Rotation">Scan-out orientation relative to the desktop.</param>
/// <param name="ColorSpace">DXGI_COLOR_SPACE_TYPE from IDXGIOutput6::GetDesc1 (-1 when IDXGIOutput6 is missing).</param>
/// <param name="IsHdr">ColorSpace is RGB_FULL_G2084_NONE_P2020: the output runs in HDR (advanced colour).</param>
/// <param name="BitsPerColor">Bits per colour channel of the output signal.</param>
/// <param name="MaxLuminanceNits">Peak luminance the output reports (0 when unknown).</param>
/// <param name="SdrWhiteNits">SDR white level from DisplayConfig (80 when unavailable; only meaningful for HDR outputs).</param>
/// <param name="AdapterIndex">DXGI adapter index (EnumAdapters1).</param>
/// <param name="OutputIndex">DXGI output index on that adapter (EnumOutputs).</param>
public sealed record DisplayOutput(string DeviceName, PxRect DesktopBounds, SurfaceRotation Rotation, int ColorSpace, bool IsHdr,
    uint BitsPerColor, double MaxLuminanceNits, double SdrWhiteNits, int AdapterIndex, int OutputIndex)
{
    public override string ToString() =>
        $"{(DeviceName.StartsWith(@"\\.\", StringComparison.Ordinal) ? DeviceName[4..] : DeviceName)} {DesktopBounds} rotation {Rotation} " +
        $"{(IsHdr ? $"HDR (SDR white {SdrWhiteNits:F0} nits, peak {MaxLuminanceNits:F0} nits)" : "SDR")} colour space {ColorSpace}, {BitsPerColor} bpc, adapter {AdapterIndex} output {OutputIndex}";
}

/// <summary>
/// Enumerates the attached DXGI outputs with their HDR state and SDR white level. A full query costs a few ms (DXGI
/// factory, adapters, outputs, QueryDisplayConfig), so <see cref="DisplayOutputCache"/> keeps the result until the
/// display configuration changes (WM_DISPLAYCHANGE, a monitor layout change, or a lost duplication).
/// </summary>
public static unsafe class DisplayOutputs
{
    public const int ColorSpaceHdr10 = (int)DXGI_COLOR_SPACE_TYPE.DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020;

    /// <summary>Default SDR white level (Windows' 80 nits reference; the "SDR content brightness" slider at 0).</summary>
    public const double DefaultSdrWhiteNits = 80;

    public static IReadOnlyList<DisplayOutput> Query()
    {
        long t0 = Stopwatch.GetTimestamp();
        var whites = QuerySdrWhiteLevels();
        var list = new List<DisplayOutput>();
        void* factory = DxgiInterop.CreateFactory1();
        try
        {
            for (uint a = 0; ; a++)
            {
                if (DxgiInterop.EnumAdapters1(factory, a, out var adapter) < 0) break; // DXGI_ERROR_NOT_FOUND ends the list
                try
                {
                    for (uint o = 0; ; o++)
                    {
                        if (DxgiInterop.EnumOutputs(adapter, o, out var output) < 0) break;
                        try
                        {
                            var info = Describe(output, (int)a, (int)o, whites);
                            if (info != null) list.Add(info);
                        }
                        finally
                        {
                            DxgiInterop.Release(output);
                        }
                    }
                }
                finally
                {
                    DxgiInterop.Release(adapter);
                }
            }
        }
        finally
        {
            DxgiInterop.Release(factory);
        }
        Log.Info($"display outputs queried in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F2} ms: {list.Count} attached, {list.Count(d => d.IsHdr)} in HDR");
        return list;
    }

    private static DisplayOutput? Describe(void* output, int adapter, int index, IReadOnlyDictionary<string, double> whites)
    {
        if (DxgiInterop.QueryInterface(output, DxgiInterop.IID_IDXGIOutput6, out var o6) < 0 || o6 == null)
        {
            // Before Windows 10 1803 there is no IDXGIOutput6: no HDR information, so the output counts as SDR.
            return null;
        }
        try
        {
            var d = DxgiInterop.GetOutputDesc1(o6);
            if (!d.AttachedToDesktop) return null;
            string name = d.DeviceName.ToString();
            var r = d.DesktopCoordinates;
            int cs = (int)d.ColorSpace;
            return new DisplayOutput(name, PxRect.FromEdges(r.left, r.top, r.right, r.bottom), RotationMapping.FromDxgi((int)d.Rotation), cs, cs == ColorSpaceHdr10,
                d.BitsPerColor, d.MaxLuminance, whites.TryGetValue(name, out var w) ? w : DefaultSdrWhiteNits, adapter, index);
        }
        finally
        {
            DxgiInterop.Release(o6);
        }
    }

    /// <summary>SDR white level (nits) per GDI device name, from DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL.</summary>
    public static IReadOnlyDictionary<string, double> QuerySdrWhiteLevels()
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, adapterId, targetId) in ActivePaths())
        {
            if (SdrWhiteLevel(adapterId, targetId) is { } nits) result[name] = nits;
        }
        return result;
    }

    /// <summary>The SDR white level of one display target, in nits; null if the query fails.</summary>
    internal static double? SdrWhiteLevel(LUID adapterId, uint targetId)
    {
        var white = new DISPLAYCONFIG_SDR_WHITE_LEVEL();
        white.header.type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL;
        white.header.size = (uint)sizeof(DISPLAYCONFIG_SDR_WHITE_LEVEL);
        white.header.adapterId = adapterId;
        white.header.id = targetId;
        if (PInvoke.DisplayConfigGetDeviceInfo(&white.header) != 0) return null;
        // "SDRWhiteLevel: the SDR white level in nits is SDRWhiteLevel / 1000 * 80" (wingdi.h).
        return white.SDRWhiteLevel * 80.0 / 1000.0;
    }

    /// <summary>Active display paths: GDI source name, the target's adapter and id.</summary>
    private static List<(string Name, LUID Adapter, uint Target)> ActivePaths()
    {
        var list = new List<(string, LUID, uint)>();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (PInvoke.GetDisplayConfigBufferSizes(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != WIN32_ERROR.ERROR_SUCCESS) return list;
            var paths = new DISPLAYCONFIG_PATH_INFO[np];
            var modes = new DISPLAYCONFIG_MODE_INFO[nm];
            var err = PInvoke.QueryDisplayConfig(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes);
            if (err == WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER) continue; // the configuration changed between the two calls
            if (err != WIN32_ERROR.ERROR_SUCCESS) return list;
            for (int i = 0; i < np; i++)
            {
                var p = paths[i];
                var src = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                src.header.type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                src.header.size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME);
                src.header.adapterId = p.sourceInfo.adapterId;
                src.header.id = p.sourceInfo.id;
                if (PInvoke.DisplayConfigGetDeviceInfo(&src.header) != 0) continue;
                list.Add((src.viewGdiDeviceName.ToString(), p.targetInfo.adapterId, p.targetInfo.id));
            }
            return list;
        }
        return list;
    }

    /// <summary>A cheap per-capture re-read of the SDR white level of one HDR output (the slider sends no display change).</summary>
    public static double CurrentSdrWhite(string deviceName, double fallback)
    {
        foreach (var (name, adapterId, targetId) in ActivePaths())
        {
            if (string.Equals(name, deviceName, StringComparison.OrdinalIgnoreCase)) return SdrWhiteLevel(adapterId, targetId) ?? fallback;
        }
        return fallback;
    }
}

/// <summary>
/// The last <see cref="DisplayOutputs.Query"/> result, re-queried only after <see cref="Invalidate"/> (display change,
/// HDR switched, lost duplication) or when the monitor layout no longer matches. Thread-safe.
/// <para>Every invalidation bumps a generation, and a query stores its result only if no invalidation happened while
/// it ran: a query that started before an HDR switch and finished after the invalidation for it used to store its
/// stale description (the layout key, device names and rectangles, does not change when only HDR does), and the
/// next captures kept using it.</para>
/// </summary>
public static class DisplayOutputCache
{
    private static readonly object s_lock = new();
    private static IReadOnlyList<DisplayOutput>? s_outputs;
    private static string s_layoutKey = "";
    private static long s_generation;
    private static int s_queries;

    /// <summary>The query behind the cache (tests replace it to interleave an invalidation with a query in progress).</summary>
    internal static Func<IReadOnlyList<DisplayOutput>> Query { get; set; } = DisplayOutputs.Query;

    /// <summary>How many full queries have run (the harness checks that captures reuse the cache).</summary>
    public static int QueryCount => Volatile.Read(ref s_queries);

    /// <summary>Bumped by every <see cref="Invalidate"/>.</summary>
    public static long Generation
    {
        get
        {
            lock (s_lock) return s_generation;
        }
    }

    public static void Invalidate(string why)
    {
        bool had;
        lock (s_lock)
        {
            s_generation++;
            had = s_outputs != null;
            s_outputs = null;
        }
        if (had) Log.Info($"display outputs: cache invalidated ({why})");
    }

    /// <summary>The outputs for this monitor layout (queried now if the cache is empty or the layout changed).</summary>
    public static IReadOnlyList<DisplayOutput> Get(IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        string key = string.Join("|", monitors.Select(m => $"{m.DeviceName}:{m.Bounds}"));
        long generation;
        lock (s_lock)
        {
            if (s_outputs != null && key == s_layoutKey) return s_outputs;
            generation = s_generation;
        }
        IReadOnlyList<DisplayOutput> fresh;
        try
        {
            fresh = Query();
        }
        catch (Exception ex) when (ex is DxgiException or DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Warn("display outputs: DXGI query failed; every output counts as SDR without DXGI", ex);
            fresh = [];
        }
        Interlocked.Increment(ref s_queries);
        bool stored = false;
        lock (s_lock)
        {
            if (s_generation == generation)
            {
                s_outputs = fresh;
                s_layoutKey = key;
                stored = true;
            }
        }
        if (stored) foreach (var o in fresh) Log.Info("display output " + o);
        else Log.Info("display outputs: invalidated while querying; this result is used once and not cached");
        return fresh;
    }

    /// <summary>Tests: back to an empty cache and the real query.</summary>
    internal static void ResetForTests()
    {
        lock (s_lock)
        {
            s_outputs = null;
            s_layoutKey = "";
            s_generation++;
        }
        Query = DisplayOutputs.Query;
    }
}
