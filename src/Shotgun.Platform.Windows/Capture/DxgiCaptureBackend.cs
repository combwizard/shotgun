using System.Collections.Concurrent;
using System.Diagnostics;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;

namespace Shotgun.Platform.Windows.Capture;

/// <summary>
/// <c>--capture-backend dxgi</c> and <c>auto</c> (V1.md 2.4): each output is read the way
/// <see cref="CaptureBackendSelection"/> plans it, DXGI Desktop Duplication or GDI BitBlt, all in parallel into one
/// shared frame with exactly the GDI backend's layout (physical pixels, upright, opaque, gaps black). A DXGI output that
/// fails (no first frame, access lost, any error) is captured with GDI in the same capture and the reason is logged;
/// a lost duplication is recreated on the next capture. When the plan has no DXGI output at all (auto on an all-SDR
/// desktop with GDI the faster backend) the GDI backend runs unchanged.
/// <para>Comparison switches (<see cref="CaptureComparisonSwitches"/>, automated runs only): SHOTGUN_DXGI_KEEP,
/// SHOTGUN_SDR_BACKEND, SHOTGUN_DXGI_FIRST_FRAME_MS.</para>
/// </summary>
public sealed class DxgiCaptureBackend : ICaptureBackend, IDisposable
{
    /// <summary>How long a new duplication may take to deliver its first frame before the output falls back to GDI.</summary>
    public const uint DefaultFirstFrameTimeoutMs = 100;

    private readonly GdiCaptureBackend _gdi = new();
    private readonly DxgiDevicePool _devices = new();
    private readonly ConcurrentDictionary<string, DxgiOutputDuplicator> _duplicators = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _captureLock = new();
    private int _accessLostCount;

    /// <param name="switches">Comparison switches (automated runs only); null = the defaults.</param>
    public DxgiCaptureBackend(CaptureBackendRequest request, CaptureMethod? sdrPreference = null, DxgiKeepPolicy? keep = null, CaptureComparisonSwitches? switches = null)
    {
        if (request == CaptureBackendRequest.Gdi) throw new ArgumentException("use GdiCaptureBackend for gdi", nameof(request));
        switches ??= CaptureComparisonSwitches.Defaults;
        Request = request;
        SdrPreference = sdrPreference ?? switches.SdrBackend ?? CaptureBackendSelection.DefaultSdrPreference;
        Keep = keep ?? switches.DxgiKeep switch
        {
            "duplication" => DxgiKeepPolicy.Duplication,
            "device" => DxgiKeepPolicy.Device,
            _ => DxgiKeepPolicy.Nothing, // a kept device breaks the idle memory budgets (FRICTION P4-7)
        };
        FirstFrameTimeoutMs = switches.FirstFrameTimeoutMs ?? DefaultFirstFrameTimeoutMs;
    }

    public CaptureBackendRequest Request { get; }

    public CaptureMethod SdrPreference { get; }

    public DxgiKeepPolicy Keep { get; }

    public uint FirstFrameTimeoutMs { get; }

    public string Name => CaptureBackendSelection.ToFlag(Request);

    private volatile string? _lastUsed;

    /// <summary>What read the last frame (the warm-up's included): "gdi", "dxgi" or "mixed"; null before the first.</summary>
    public string? LastUsed => _lastUsed;

    /// <summary>DXGI_ERROR_ACCESS_LOST seen so far (real or simulated), each answered by a GDI fallback and a recreate.</summary>
    public int AccessLostCount => Volatile.Read(ref _accessLostCount);

    /// <summary>State of every per-output duplicator created so far (harness).</summary>
    public IReadOnlyList<DxgiOutputState> OutputStates =>
        _duplicators.Values.Select(d => new DxgiOutputState(d.DeviceName, d.HasDevice, d.HasDuplication, d.DuplicationsCreated)).ToList();

    /// <summary>The per-output plan for this layout (cached DXGI description; queried on the first call).</summary>
    public IReadOnlyDictionary<string, CaptureMethod> PlanFor(IReadOnlyList<MonitorInfo> monitors)
    {
        var outputs = DisplayOutputCache.Get(monitors);
        return CaptureBackendSelection.Plan(Request, Caps(monitors, outputs), SdrPreference);
    }

    private static IEnumerable<OutputCaptureCaps> Caps(IReadOnlyList<MonitorInfo> monitors, IReadOnlyList<DisplayOutput> outputs) =>
        monitors.Select(m =>
        {
            var o = outputs.FirstOrDefault(d => string.Equals(d.DeviceName, m.DeviceName, StringComparison.OrdinalIgnoreCase));
            // DXGI only where its output is the same rectangle as the monitor (it always is, unless the layout is changing).
            return new OutputCaptureCaps(m.DeviceName, o?.IsHdr == true, o != null && o.DesktopBounds == m.Bounds);
        });

    public CapturedFrame CaptureVirtualScreen(IReadOnlyList<MonitorInfo> monitors, Action<PxRect, PixelBuffer>? tileReady = null)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (monitors.Count == 0) throw new InvalidOperationException("no monitors");
        long t0 = Stopwatch.GetTimestamp();
        var outputs = DisplayOutputCache.Get(monitors);
        var plan = CaptureBackendSelection.Plan(Request, Caps(monitors, outputs), SdrPreference);
        double tPlan = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (plan.Values.All(m => m == CaptureMethod.Gdi))
        {
            var g = _gdi.CaptureVirtualScreen(monitors, tileReady);
            Log.Info($"capture {Name}: every output planned GDI (plan {tPlan:F2} ms)");
            _lastUsed = "gdi";
            return new CapturedFrame(g.Pixels, g.Bounds, g.Monitors, "gdi") { Outputs = g.Outputs, DurationMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds };
        }

        lock (_captureLock) // duplicators are single-capture objects
        {
            try
            {
                return CaptureMixed(monitors, outputs, plan, tileReady, t0, tPlan);
            }
            finally
            {
                // Releasing a D3D11 device takes ~20 ms: never on the hotkey -> overlay path (FRICTION P4-8).
                if (Keep == DxgiKeepPolicy.Nothing) _ = Task.Run(ReleaseDevicesIfIdle);
            }
        }
    }

    private CapturedFrame CaptureMixed(IReadOnlyList<MonitorInfo> monitors, IReadOnlyList<DisplayOutput> outputs, IReadOnlyDictionary<string, CaptureMethod> plan,
        Action<PxRect, PixelBuffer>? tileReady, long t0, double tPlan)
    {
        var bounds = MonitorLayout.VirtualBounds(monitors);
        // Mirrored displays report the same rect twice; capture each rect once (with the first monitor that has it).
        var areas = monitors.GroupBy(m => m.Bounds).Select(g => g.First()).ToArray();
        var work = new List<(MonitorInfo Monitor, PxRect Rect, CaptureMethod Method)>();
        foreach (var m in areas)
        {
            if (plan[m.DeviceName] == CaptureMethod.Dxgi) work.Add((m, m.Bounds, CaptureMethod.Dxgi));
            else foreach (var band in GdiCaptureBackend.SplitIntoBands(m.Bounds, GdiCaptureBackend.s_bands)) work.Add((m, band, CaptureMethod.Gdi));
        }
        // DXGI items first: they run longest when a duplication has to be created, so they start first.
        work.Sort((a, b) => b.Method.CompareTo(a.Method));
        var remaining = areas.ToDictionary(a => a.Bounds, a => work.Count(w => w.Monitor.Bounds == a.Bounds));
        var frame = GdiCaptureBackend.SharedFrame.Create(bounds.Size);
        var errors = new Exception?[work.Count];
        var reports = new ConcurrentDictionary<string, OutputCaptureReport>(StringComparer.OrdinalIgnoreCase);
        var gdiMs = new ConcurrentDictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);

        void Worker(int i)
        {
            try
            {
                var (mon, rect, method) = work[i];
                var local = rect.Offset(-bounds.X, -bounds.Y);
                if (method == CaptureMethod.Dxgi)
                {
                    reports[mon.DeviceName] = CaptureDxgiOrFallBack(frame, mon, local, outputs);
                }
                else
                {
                    long ts = Stopwatch.GetTimestamp();
                    GdiCaptureBackend.BlitIntoSection(frame, rect, local.Position);
                    GdiCaptureBackend.ForceOpaque(frame.Pixels, local);
                    var list = gdiMs.GetOrAdd(mon.DeviceName, _ => []);
                    lock (list) list.Add(Stopwatch.GetElapsedTime(ts).TotalMilliseconds);
                }
                bool areaDone;
                lock (remaining) areaDone = --remaining[mon.Bounds] == 0;
                if (areaDone) tileReady?.Invoke(mon.Bounds, frame.Pixels);
            }
            catch (Exception ex)
            {
                errors[i] = ex;
            }
        }

        var threads = new List<Thread>();
        try
        {
            for (int i = 1; i < work.Count; i++)
            {
                int index = i;
                var t = new Thread(() => Worker(index), maxStackSize: 256 * 1024) { IsBackground = true, Name = $"capture-{index}" };
                t.Start();
                threads.Add(t);
            }
            Worker(0);
            foreach (var gap in MonitorLayout.UncoveredRects(bounds, monitors)) frame.Pixels.Fill(gap.Offset(-bounds.X, -bounds.Y), 0xFF000000u);
            foreach (var t in threads) t.Join();
        }
        catch
        {
            foreach (var t in threads) t.Join();
            frame.Pixels.Dispose();
            throw;
        }
        var failed = errors.OfType<Exception>().ToArray();
        if (failed.Length > 0)
        {
            frame.Pixels.Dispose();
            throw new AggregateException("capture failed", failed);
        }
        frame.Pixels.IsOpaque = true;

        foreach (var (name, list) in gdiMs)
        {
            reports[name] = new OutputCaptureReport(name, CaptureMethod.Gdi, CaptureMethod.Gdi, list.Max(), false, null, $"BitBlt+alpha {string.Join(" + ", list.Select(v => v.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)))} ms");
        }
        // A mirrored monitor shares the report of the monitor its rectangle was captured with.
        var ordered = monitors.Select(m => reports.TryGetValue(m.DeviceName, out var r) ? r
            : reports[areas.First(a => a.Bounds == m.Bounds).DeviceName] with { DeviceName = m.DeviceName }).ToList();
        int dx = ordered.Count(r => r.Method == CaptureMethod.Dxgi), gd = ordered.Count - dx;
        string backend = gd == 0 ? "dxgi" : dx == 0 ? "gdi" : "mixed";
        double total = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        Log.Info($"capture {Name}: {bounds} in {total:F2} ms ({work.Count} threads, plan {tPlan:F2} ms, keep {Keep}); " +
                 string.Join("; ", ordered.Select(r => $"{ShortName(r.DeviceName)} {r.Method}{(r.Method != r.Planned ? $" (planned {r.Planned}: {r.FallbackReason})" : "")} {r.Ms:F1} ms [{r.Detail}]")));
        _lastUsed = backend;
        return new CapturedFrame(frame.Pixels, bounds, monitors, backend) { Outputs = ordered, DurationMs = total };
    }

    private OutputCaptureReport CaptureDxgiOrFallBack(GdiCaptureBackend.SharedFrame frame, MonitorInfo mon, PxRect local, IReadOnlyList<DisplayOutput> outputs)
    {
        long ts = Stopwatch.GetTimestamp();
        var info = outputs.First(o => string.Equals(o.DeviceName, mon.DeviceName, StringComparison.OrdinalIgnoreCase));
        var dup = _duplicators.GetOrAdd(mon.DeviceName, n => new DxgiOutputDuplicator(n, _devices));
        Func<double>? white = info.IsHdr ? () => DisplayOutputs.CurrentSdrWhite(info.DeviceName, info.SdrWhiteNits) : null;
        DxgiOutcome outcome;
        try
        {
            outcome = dup.Capture(frame.Pixels, local.Position, local.Size, info, Keep, FirstFrameTimeoutMs, white);
        }
        catch (Exception ex)
        {
            // Not a DXGI_ERROR (those come back as an outcome): an interop or driver bug. It costs this output its DXGI
            // capture, never the whole capture; the duplication is dropped and created again next time.
            try
            {
                dup.ReleaseDuplication();
            }
            catch (Exception rel)
            {
                Log.Warn($"capture dxgi {ShortName(mon.DeviceName)}: releasing the duplication after an error failed", rel);
            }
            outcome = new DxgiOutcome(false, false, $"unexpected {ex.GetType().Name}: {ex.Message}", info.IsHdr, "threw");
            Log.Error($"capture dxgi {ShortName(mon.DeviceName)}: unexpected exception", ex);
        }
        if (outcome.Ok)
        {
            return new OutputCaptureReport(mon.DeviceName, CaptureMethod.Dxgi, CaptureMethod.Dxgi, Stopwatch.GetElapsedTime(ts).TotalMilliseconds, outcome.Hdr, null, outcome.Detail)
            {
                ConvertMs = outcome.ConvertMs,
            };
        }

        if (outcome.AccessLost)
        {
            Interlocked.Increment(ref _accessLostCount);
            DisplayOutputCache.Invalidate($"access lost on {ShortName(mon.DeviceName)}");
        }
        Log.Warn($"capture dxgi {ShortName(mon.DeviceName)}: {outcome.Failure}; this capture falls back to GDI for it{(outcome.AccessLost ? ", the duplication is recreated next time" : "")} [{outcome.Detail}]");
        long tg = Stopwatch.GetTimestamp();
        GdiCaptureBackend.BlitIntoSection(frame, mon.Bounds, local.Position);
        GdiCaptureBackend.ForceOpaque(frame.Pixels, local);
        double gdi = Stopwatch.GetElapsedTime(tg).TotalMilliseconds;
        return new OutputCaptureReport(mon.DeviceName, CaptureMethod.Gdi, CaptureMethod.Dxgi, Stopwatch.GetElapsedTime(ts).TotalMilliseconds, false,
            outcome.Failure, $"{outcome.Detail}; GDI fallback {gdi:F1} ms");
    }

    /// <summary>
    /// Startup: queries the outputs once and, for every output the plan sends to DXGI, creates its device and runs one
    /// full capture into a throw-away frame (JIT, driver and duplication paths warm), then applies the keep policy.
    /// With no DXGI output planned it warms the GDI path instead.
    /// </summary>
    public void Warmup(MonitorInfo monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        long t0 = Stopwatch.GetTimestamp();
        var monitors = Monitors.Enumerate();
        var plan = PlanFor(monitors);
        _gdi.Warmup(monitor);
        var dxgi = monitors.Where(m => plan.TryGetValue(m.DeviceName, out var p) && p == CaptureMethod.Dxgi).ToList();
        if (dxgi.Count > 0)
        {
            using var f = CaptureVirtualScreen(monitors); // with an HDR output this also builds its tone-map tables
        }
        Log.Info($"capture {Name} warm-up in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F1} ms: plan {string.Join(", ", plan.Select(p => $"{ShortName(p.Key)} {p.Value}"))}; keep {Keep}");
    }

    /// <summary>WM_DISPLAYCHANGE: forget the output description and every duplication (they are lost anyway).</summary>
    public void OnDisplayChanged()
    {
        DisplayOutputCache.Invalidate("display change");
        lock (_captureLock)
        {
            foreach (var d in _duplicators.Values) d.ReleaseDevice();
            _devices.ReleaseAll();
        }
    }

    private void ReleaseDevicesIfIdle()
    {
        lock (_captureLock) // after this capture, before the next one creates them again
        {
            if (Keep == DxgiKeepPolicy.Nothing) _devices.ReleaseAll();
        }
    }

    /// <summary>D3D11 devices currently alive (one per adapter in use).</summary>
    public int DeviceCount => _devices.Count;

    /// <summary>Test hook: the next DXGI capture of <paramref name="deviceName"/> throws a non-DXGI exception.</summary>
    public bool SimulateUnexpectedError(string deviceName)
    {
        lock (_captureLock)
        {
            if (!_duplicators.TryGetValue(deviceName, out var d)) return false;
            d.SimulateUnexpectedError();
            return true;
        }
    }

    /// <summary>Test hook: the next DXGI capture of <paramref name="deviceName"/> sees DXGI_ERROR_ACCESS_LOST (our own duplication is released now).</summary>
    public bool SimulateAccessLost(string deviceName)
    {
        lock (_captureLock)
        {
            if (!_duplicators.TryGetValue(deviceName, out var d)) return false;
            d.SimulateAccessLost();
            return true;
        }
    }

    public void Dispose()
    {
        lock (_captureLock)
        {
            foreach (var d in _duplicators.Values) d.Dispose();
            _duplicators.Clear();
            _devices.Dispose();
        }
    }

    private static string ShortName(string device) => device.StartsWith(@"\\.\", StringComparison.Ordinal) ? device[4..] : device;
}

/// <summary>What a DXGI output keeps between captures, and how many duplications it has created.</summary>
public sealed record DxgiOutputState(string DeviceName, bool HasDevice, bool HasDuplication, int DuplicationsCreated);
