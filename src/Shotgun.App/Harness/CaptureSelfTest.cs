using System.Diagnostics;
using System.Runtime.InteropServices;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Platform.Windows;
using Shotgun.Platform.Windows.Capture;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --selftest-capture (V1.md 2.4): both capture backends on the same static content, in-process only.
/// <list type="number">
/// <item>Output description: every monitor has a DXGI output with the same rectangle; HDR state, SDR white level and
/// rotation are reported; captures reuse the cached description.</item>
/// <item>Static content: on every monitor in turn the editor shows a synthetic test pattern 1:1 (toolbar cloaked,
/// square corners); GDI and DXGI capture the whole desktop, interleaved, three times each, DXGI both with a kept
/// device and with the shipped policy that keeps nothing (a new device and duplication every capture: the first-frame
/// wait of V1.md 2.4 on every one); inside our own window (DWM border ring excluded) GDI and DXGI must agree pixel for
/// pixel and DXGI must really have read that output (no GDI fallback). A rotated output is covered by the same
/// comparison (DXGI turns it upright, GDI is upright already).</item>
/// <item>Per-output timing of later captures, both backends.</item>
/// <item>Access-lost recovery, simulated by releasing our own duplication (no display setting is touched): the
/// capture falls back to GDI for that output with the right pixels, and the next capture uses a new duplication.
/// With kept duplications: an unchanged desktop is served from the kept frame, still pixel-exact. An unexpected
/// (non-DXGI) exception costs only that output's DXGI read: it falls back to GDI with the right pixels.</item>
/// <item>HDR end to end when an output is already in HDR (never switched on by a test): SDR content in our window
/// must come back within ±1 code value of the pattern. Otherwise reported as not verifiable here.</item>
/// <item>Tone-mapping cost on synthetic 3840 x 2160 float16 frames (SDR-only and highlight-heavy), and SDR passthrough
/// on the SDR-only one.</item>
/// </list>
/// Exit 0 when every check passes, 1 otherwise.
/// </summary>
internal static class CaptureSelfTest
{
    private static readonly PxSize ImageSize = new(640, 400);

    /// <summary>The pattern and the screen rectangle the editor shows it at.</summary>
    private sealed record Shown(PixelBuffer Pixels, PxRect Image)
    {
        public uint At(int x, int y) => Pixels.GetPixel(x - Image.X, y - Image.Y) & 0xFFFFFF;
    }

    private sealed record Pair(string Monitor, long Compared, long GdiVsDxgi, long GdiVsPattern, long DxgiVsPattern, int MaxDelta, string DxgiMethod);

    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        var checks = new List<string>();
        bool ok = true;
        void Check(string name, bool pass, string detail)
        {
            checks.Add($"{(pass ? "PASS" : "FAIL")} {name}: {detail}");
            Log.Info($"CAPTURE CHECK {(pass ? "PASS" : "FAIL")} {name}: {detail}");
            ok &= pass;
        }
        int exit = Program.ExitFailure;
        try
        {
            var mons = Monitors.Enumerate();
            var primary = MonitorLayout.Primary(mons);

            // ---- 1. outputs, HDR detection, cache
            DisplayOutputCache.Invalidate("selftest start");
            var outputs = DisplayOutputCache.Get(mons);
            int queries0 = DisplayOutputCache.QueryCount;
            r["outputs"] = outputs.Select(o => o.ToString()).ToList();
            int hdrCount = outputs.Count(o => o.IsHdr);
            r["hdr_outputs"] = hdrCount;
            var missing = mons.Where(m => !outputs.Any(o => string.Equals(o.DeviceName, m.DeviceName, StringComparison.OrdinalIgnoreCase) && o.DesktopBounds == m.Bounds)).Select(m => m.ShortName).ToList();
            Check("dxgi outputs", missing.Count == 0, missing.Count == 0 ? $"{outputs.Count} outputs, one per monitor with the same rectangle; {hdrCount} in HDR; rotations: {string.Join(", ", outputs.Select(o => o.Rotation))}" : "no matching DXGI output for " + string.Join(", ", missing));
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 20; i++) DisplayOutputs.Query();
            r["output_query_ms"] = sw.Elapsed.TotalMilliseconds / 20;
            sw.Restart();
            for (int i = 0; i < 20; i++) DisplayOutputs.QuerySdrWhiteLevels();
            r["sdr_white_query_ms"] = sw.Elapsed.TotalMilliseconds / 20;

            var gdi = new GdiCaptureBackend();
            using var dxgi = new DxgiCaptureBackend(CaptureBackendRequest.Dxgi, CaptureMethod.Dxgi, DxgiKeepPolicy.Device);
            // The policy the exe ships with (P4-7): nothing kept, so every capture creates its duplications fresh.
            using var dxgiFresh = new DxgiCaptureBackend(CaptureBackendRequest.Dxgi, CaptureMethod.Dxgi, DxgiKeepPolicy.Nothing);
            await Task.Run(() =>
            {
                gdi.Warmup(primary);
                dxgi.Warmup(primary);
            });
            r["dxgi_devices"] = dxgi.DeviceCount;

            // ---- 2. static content on every monitor, both backends, interleaved
            var pairs = new List<Pair>();
            var freshPairs = new List<Pair>();
            var timing = new Dictionary<string, List<double>>();
            void Time(CapturedFrame f, string backend)
            {
                foreach (var o in f.Outputs)
                {
                    string key = $"{backend} {ShortName(o.DeviceName)}";
                    if (!timing.TryGetValue(key, out var l)) timing[key] = l = [];
                    l.Add(o.Ms);
                }
                string total = $"{backend} total";
                if (!timing.TryGetValue(total, out var t)) timing[total] = t = [];
                t.Add(f.DurationMs);
            }
            foreach (var mon in mons)
            {
                await WithPatternWindowAsync(host, mon, async (interior, pattern) =>
                {
                    for (int k = 0; k < 3; k++)
                    {
                        using var g = await Task.Run(() => gdi.CaptureVirtualScreen(mons));
                        using var d = await Task.Run(() => dxgi.CaptureVirtualScreen(mons));
                        using var n = await Task.Run(() => dxgiFresh.CaptureVirtualScreen(mons));
                        Time(g, "gdi");
                        Time(d, "dxgi");
                        Time(n, "dxgi-keep-nothing");
                        var rep = d.Outputs.First(o => o.DeviceName == mon.DeviceName);
                        pairs.Add(Compare(mon, interior, pattern, g, d, rep.Method.ToString()));
                        var repFresh = n.Outputs.First(o => o.DeviceName == mon.DeviceName);
                        freshPairs.Add(Compare(mon, interior, pattern, g, n, repFresh.Method.ToString()) with { DxgiMethod = repFresh.Method == CaptureMethod.Dxgi ? "Dxgi" : $"{repFresh.Method} ({repFresh.FallbackReason})" });
                        if (k == 2) LogWholeMonitorDiff(mon, g, d);
                    }
                });
            }
            foreach (var group in pairs.GroupBy(p => p.Monitor))
            {
                var list = group.ToList();
                bool same = list.All(p => p.GdiVsDxgi == 0 && p.DxgiMethod == "Dxgi");
                Check($"pixel identity {group.Key}", same,
                    $"{list.Count} pairs, {list[0].Compared} px of our window each: GDI vs DXGI differ in {string.Join("/", list.Select(p => p.GdiVsDxgi))} px (max delta {list.Max(p => p.MaxDelta)}); " +
                    $"vs the pattern: GDI {string.Join("/", list.Select(p => p.GdiVsPattern))}, DXGI {string.Join("/", list.Select(p => p.DxgiVsPattern))}; DXGI read it with {string.Join("/", list.Select(p => p.DxgiMethod))}");
            }
            foreach (var group in freshPairs.GroupBy(p => p.Monitor))
            {
                var list = group.ToList();
                bool same = list.All(p => p.GdiVsDxgi == 0 && p.DxgiMethod == "Dxgi");
                Check($"pixel identity, keep nothing (shipped) {group.Key}", same,
                    $"{list.Count} pairs: GDI vs fresh DXGI differ in {string.Join("/", list.Select(p => p.GdiVsDxgi))} px; DXGI read it with {string.Join("/", list.Select(p => p.DxgiMethod))}");
            }
            r["pixel_identity_keep_nothing"] = freshPairs.Select(p => $"{p.Monitor}: gdi vs dxgi {p.GdiVsDxgi}, dxgi vs pattern {p.DxgiVsPattern}, dxgi method {p.DxgiMethod}").ToList();
            r["gdi_fallbacks_in_pairs"] = pairs.Concat(freshPairs).Count(p => p.DxgiMethod != "Dxgi");
            r["pixel_identity"] = pairs.Select(p => $"{p.Monitor}: compared {p.Compared}, gdi vs dxgi {p.GdiVsDxgi}, gdi vs pattern {p.GdiVsPattern}, dxgi vs pattern {p.DxgiVsPattern}, max delta {p.MaxDelta}, dxgi method {p.DxgiMethod}").ToList();
            r["gdi_vs_dxgi_differing_pixels"] = pairs.Sum(p => p.GdiVsDxgi);
            r["compared_pixels"] = pairs.Sum(p => p.Compared);

            // ---- 3. per-output timing (later captures)
            r["timing_median_ms"] = timing.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}: median {Median(kv.Value):F1} ms (min {kv.Value.Min():F1}, max {kv.Value.Max():F1}, n {kv.Value.Count})").ToList();
            r["gdi_total_median_ms"] = Median(timing["gdi total"]);
            r["dxgi_total_median_ms"] = Median(timing["dxgi total"]);
            Check("cached output description", DisplayOutputCache.QueryCount == queries0, $"{DisplayOutputCache.QueryCount - queries0} extra queries over {pairs.Count} DXGI captures");

            // ---- 4. access lost: simulated by releasing our own duplication
            await WithPatternWindowAsync(host, primary, async (interior, pattern) =>
            {
                foreach (var keep in new[] { DxgiKeepPolicy.Device, DxgiKeepPolicy.Duplication })
                {
                    using var b = new DxgiCaptureBackend(CaptureBackendRequest.Dxgi, CaptureMethod.Dxgi, keep);
                    using (var f0 = await Task.Run(() => b.CaptureVirtualScreen(mons)))
                    {
                        Check($"access lost ({keep}): first capture", Rep(f0, primary).Method == CaptureMethod.Dxgi && Differs(f0, interior, pattern) == 0, Rep(f0, primary).Detail);
                    }
                    int created = b.OutputStates.First(s => s.DeviceName == primary.DeviceName).DuplicationsCreated;
                    Require(b.SimulateAccessLost(primary.DeviceName), "no duplicator for the primary");
                    using (var f1 = await Task.Run(() => b.CaptureVirtualScreen(mons)))
                    {
                        var rep = Rep(f1, primary);
                        Check($"access lost ({keep}): falls back to GDI for that capture",
                            rep.Method == CaptureMethod.Gdi && rep.Planned == CaptureMethod.Dxgi && rep.FallbackReason?.Contains("ACCESS_LOST", StringComparison.Ordinal) == true && Differs(f1, interior, pattern) == 0 && b.AccessLostCount == 1,
                            $"{rep.Method} (planned {rep.Planned}): {rep.FallbackReason}; pixels vs pattern differ in {Differs(f1, interior, pattern)}; access lost count {b.AccessLostCount}; others: {string.Join(", ", f1.Outputs.Where(o => o.DeviceName != primary.DeviceName).Select(o => o.Method))}");
                    }
                    using (var f2 = await Task.Run(() => b.CaptureVirtualScreen(mons)))
                    {
                        var rep = Rep(f2, primary);
                        int now = b.OutputStates.First(s => s.DeviceName == primary.DeviceName).DuplicationsCreated;
                        Check($"access lost ({keep}): next capture recreates the duplication", rep.Method == CaptureMethod.Dxgi && now > created && Differs(f2, interior, pattern) == 0,
                            $"{rep.Method}, duplications created {created} -> {now}; {rep.Detail}");
                    }
                    if (keep == DxgiKeepPolicy.Device)
                    {
                        // An exception that is not a DXGI_ERROR (a driver or interop bug) costs that output its DXGI read only.
                        Require(b.SimulateUnexpectedError(primary.DeviceName), "no duplicator for the primary");
                        using (var fu = await Task.Run(() => b.CaptureVirtualScreen(mons)))
                        {
                            var rep = Rep(fu, primary);
                            Check("unexpected exception: that output falls back to GDI, the capture survives",
                                rep.Method == CaptureMethod.Gdi && rep.Planned == CaptureMethod.Dxgi && rep.FallbackReason?.Contains("unexpected", StringComparison.Ordinal) == true && Differs(fu, interior, pattern) == 0,
                                $"{rep.Method} (planned {rep.Planned}): {rep.FallbackReason}; pixels vs pattern differ in {Differs(fu, interior, pattern)}");
                        }
                        using (var fv = await Task.Run(() => b.CaptureVirtualScreen(mons)))
                        {
                            var rep = Rep(fv, primary);
                            Check("unexpected exception: the next capture uses DXGI again", rep.Method == CaptureMethod.Dxgi && Differs(fv, interior, pattern) == 0, rep.Detail);
                        }
                    }
                    if (keep == DxgiKeepPolicy.Duplication)
                    {
                        // Kept duplication, static desktop: served from a new frame or from the kept one; exact either way.
                        await Task.Delay(300);
                        using var f3 = await Task.Run(() => b.CaptureVirtualScreen(mons));
                        var rep = Rep(f3, primary);
                        Check("kept duplication: an unchanged desktop is still exact", rep.Method == CaptureMethod.Dxgi && Differs(f3, interior, pattern) == 0, rep.Detail);
                    }
                }
            });

            // ---- 5. HDR end to end (only if an output is already in HDR)
            var hdrMons = mons.Where(m => outputs.Any(o => o.IsHdr && string.Equals(o.DeviceName, m.DeviceName, StringComparison.OrdinalIgnoreCase))).ToList();
            if (hdrMons.Count == 0)
            {
                r["hdr_end_to_end"] = "not verified: no output is in HDR (tests never switch HDR on); tone mapping is covered by the unit tests";
                Log.Info("capture selftest: no HDR output; HDR end to end not verifiable here");
            }
            foreach (var mon in hdrMons)
            {
                await WithPatternWindowAsync(host, mon, async (interior, pattern) =>
                {
                    using var d = await Task.Run(() => dxgi.CaptureVirtualScreen(mons));
                    var rep = Rep(d, mon);
                    var (n, maxDelta) = DiffWithin(d, interior, pattern, 1);
                    Check($"hdr {mon.ShortName}: SDR content passes the tone map within ±1", rep.Method == CaptureMethod.Dxgi && rep.Hdr && n == 0, $"{n} pixels beyond ±1 (max delta {maxDelta}); {rep.Detail}");
                });
            }

            // ---- 6. tone-mapping cost at 4K (synthetic float16 frames)
            ToneMapBench(r, Check);

            r["checks"] = checks;
            r["ok"] = ok;
            exit = ok ? Program.ExitOk : Program.ExitFailure;
            Log.Info($"CAPTURE SELFTEST {(ok ? "PASSED" : "FAILED")}: {checks.Count(c => c.StartsWith("PASS", StringComparison.Ordinal))}/{checks.Count} checks");
        }
        catch (Exception ex)
        {
            r["ok"] = false;
            r["error"] = ex.ToString();
            r["checks"] = checks;
            Log.Error("CAPTURE SELFTEST FAILED (exception)", ex);
        }
        r.WriteTo(host.Options.ChildResult);
        host.Quit(exit);
    }

    private static OutputCaptureReport Rep(CapturedFrame f, MonitorInfo m) => f.Outputs.First(o => o.DeviceName == m.DeviceName);

    /// <summary>
    /// Shows <see cref="TestPattern"/> 1:1 in the real editor window on <paramref name="mon"/> (toolbar cloaked, square
    /// corners, so only our own pixels are compared), runs <paramref name="body"/> with the on-screen rectangle of the
    /// image minus the DWM border ring and the pattern itself, then closes the editor.
    /// </summary>
    private static async Task WithPatternWindowAsync(AppHost host, MonitorInfo mon, Func<PxRect, Shown, Task> body)
    {
        var selection = new PxRect(mon.Bounds.X + (mon.Bounds.Width - ImageSize.Width) / 2, mon.Bounds.Y + (mon.Bounds.Height - ImageSize.Height) / 2, ImageSize.Width, ImageSize.Height);
        using var expected = TestPattern.Create(selection);
        var pixels = expected.Copy(new PxRect(PxPoint.Origin, ImageSize));
        var request = new CaptureRequest("capture-selftest", Timing.Now, Automated: true);
        var capture = new CaptureResult(pixels, selection, mon, host.CurrentMonitors, DateTimeOffset.Now, "capture-selftest", request) { ConfirmedTimestamp = Timing.Now };
        var context = new CaptureContext(capture.CapturedAt, selection, mon, 1, "capture-selftest");
        using var session = new EditorSession(capture, host.Renderer, host.Encoder, new OutputStage([]), context);
        using var cts = new CancellationTokenSource();
        var presented = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPresented(double a, double b) => presented.TrySetResult();
        host.Editor.EditorPresented += OnPresented;
        var edit = host.Editor.EditAsync(session, cts.Token);
        try
        {
            await WithTimeout(presented.Task, 10000, $"pattern window on {mon.ShortName}");
        }
        finally
        {
            host.Editor.EditorPresented -= OnPresented;
        }
        var ed = host.Editor.Open ?? throw new HarnessException("editor not open");
        try
        {
            Require(ed.View.IsOneToOne, $"{mon.ShortName}: pattern window not 1:1");
            Dwm.Cloak(ed.ToolbarHwnd, true);
            Dwm.SetCornerPreference(ed.Hwnd, CornerPreference.DoNotRound);
            var d = new EditorDriver(ed);
            await d.FrameAsync();
            Dwm.Flush();
            await Task.Delay(200);
            Dwm.Flush();
            var client = Dwm.GetClientScreenRect(ed.Hwnd);
            var off = ed.View.ImageOffsetDevice;
            var image = new PxRect(client.X + off.X, client.Y + off.Y, ImageSize.Width, ImageSize.Height);
            var interior = image.Intersect(client.Inflate(-1)); // the DWM border ring is DWM's, not ours (FRICTION P2-11)
            Require(mon.Bounds.Contains(interior) && interior.Area > ImageSize.Width * ImageSize.Height / 2, $"{mon.ShortName}: pattern window not where expected ({image}, client {client})");
            // Desktop Duplication only gets a frame when DWM presents the output, and DWM presents only what changes: on
            // a desktop where nothing moves a new duplication gets nothing at all and falls back to GDI (FRICTION P5-9).
            // While the captures run, our own window re-renders its (unchanged) pixels every frame, so its output is
            // presented and a fresh duplication's first image arrives within its budget; no pixel changes.
            using var keepPresenting = new CancellationTokenSource();
            var presenter = KeepPresentingAsync(d, keepPresenting.Token);
            try
            {
                await body(interior, new Shown(expected, image));
            }
            finally
            {
                keepPresenting.Cancel();
                await presenter;
            }
        }
        finally
        {
            Dwm.SetCornerPreference(ed.Hwnd, CornerPreference.Round);
            Dwm.Cloak(ed.ToolbarHwnd, false);
            cts.Cancel();
            await WithTimeout(edit, 5000, "pattern window closed");
            await Task.Delay(100);
        }
    }

    /// <summary>Re-renders our own editor view every frame (same pixels) until cancelled, so DWM keeps presenting its output.</summary>
    private static async Task KeepPresentingAsync(EditorDriver d, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.WhenAny(d.FrameAsync(), Task.Delay(50, CancellationToken.None));
        }
    }

    private static Pair Compare(MonitorInfo mon, PxRect interior, Shown pattern, CapturedFrame g, CapturedFrame d, string method)
    {
        long n = 0, gp = 0, dp = 0;
        int maxDelta = 0;
        for (int y = interior.Y; y < interior.Bottom; y++)
        {
            for (int x = interior.X; x < interior.Right; x++)
            {
                uint a = g.PixelAt(x, y), b = d.PixelAt(x, y), p = pattern.At(x, y);
                if (a != b)
                {
                    n++;
                    maxDelta = Math.Max(maxDelta, MaxChannelDelta(a, b));
                }
                if (a != p) gp++;
                if (b != p) dp++;
            }
        }
        return new Pair(mon.ShortName, interior.Area, n, gp, dp, maxDelta, method);
    }

    private static long Differs(CapturedFrame f, PxRect interior, Shown pattern) => DiffWithin(f, interior, pattern, 0).Count;

    private static (long Count, int MaxDelta) DiffWithin(CapturedFrame f, PxRect interior, Shown pattern, int tolerance)
    {
        long n = 0;
        int max = 0;
        for (int y = interior.Y; y < interior.Bottom; y++)
        {
            for (int x = interior.X; x < interior.Right; x++)
            {
                int dlt = MaxChannelDelta(f.PixelAt(x, y), pattern.At(x, y));
                max = Math.Max(max, dlt);
                if (dlt > tolerance) n++;
            }
        }
        return (n, max);
    }

    private static int MaxChannelDelta(uint a, uint b)
    {
        int m = 0;
        for (int s = 0; s < 24; s += 8) m = Math.Max(m, Math.Abs((int)((a >> s) & 255) - (int)((b >> s) & 255)));
        return m;
    }

    /// <summary>Whole-monitor GDI vs DXGI difference, for the log only (the rest of the desktop is the user's and may change).</summary>
    private static void LogWholeMonitorDiff(MonitorInfo mon, CapturedFrame g, CapturedFrame d)
    {
        long n = 0;
        int max = 0;
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
        for (int y = mon.Bounds.Y; y < mon.Bounds.Bottom; y++)
        {
            for (int x = mon.Bounds.X; x < mon.Bounds.Right; x++)
            {
                uint a = g.PixelAt(x, y), b = d.PixelAt(x, y);
                if (a == b) continue;
                n++;
                max = Math.Max(max, MaxChannelDelta(a, b));
                x0 = Math.Min(x0, x);
                y0 = Math.Min(y0, y);
                x1 = Math.Max(x1, x);
                y1 = Math.Max(y1, y);
            }
        }
        Log.Info($"capture selftest {mon.ShortName}: whole monitor (live desktop, informational) GDI vs DXGI differ in {n} px, max delta {max}" +
                 (n > 0 ? $", within {PxRect.FromEdges(x0 - mon.Bounds.X, y0 - mon.Bounds.Y, x1 - mon.Bounds.X + 1, y1 - mon.Bounds.Y + 1)} (monitor-local)" : ""));
    }

    /// <summary>Tone-mapping cost on synthetic 4K float16 frames, plus SDR passthrough on the SDR-only one.</summary>
    private static unsafe void ToneMapBench(HarnessResult r, Action<string, bool, string> check)
    {
        var size = new PxSize(3840, 2160);
        const double white = 240, peak = 1000;
        var mapper = HdrToneMapper.For(white, peak);
        int pitch = size.Width * 8;
        nint sdr = (nint)NativeMemory.Alloc((nuint)((long)pitch * size.Height));
        nint hdr = (nint)NativeMemory.Alloc((nuint)((long)pitch * size.Height));
        using var source = TestPattern.Create(new PxRect(PxPoint.Origin, size));
        using var dst = PixelBuffer.Allocate(size, clear: false);
        try
        {
            // SDR-only: the pattern as Windows composes SDR content on an HDR output (linear, scaled to the white level).
            var toScRgb = new ushort[256];
            for (int c = 0; c < 256; c++) toScRgb[c] = HalfFloat.FromSingle((float)(HdrToneMapper.DecodeSrgb(c / 255.0) * white / HdrToneMapper.ScRgbReferenceNits));
            var rng = new Random(11);
            for (int y = 0; y < size.Height; y++)
            {
                var s = (ushort*)((byte*)sdr + (long)y * pitch);
                var h = (ushort*)((byte*)hdr + (long)y * pitch);
                for (int x = 0; x < size.Width; x++)
                {
                    uint px = source.GetPixel(x, y);
                    s[x * 4] = toScRgb[(px >> 16) & 255];
                    s[x * 4 + 1] = toScRgb[(px >> 8) & 255];
                    s[x * 4 + 2] = toScRgb[px & 255];
                    s[x * 4 + 3] = HalfFloat.FromSingle(1);
                    // Highlight-heavy: 30 % of pixels above SDR white (up to 12x), 5 % out of gamut.
                    double u = rng.NextDouble();
                    float k = u < 0.3 ? (float)(1 + rng.NextDouble() * 11) : 1f;
                    float neg = u > 0.95 ? -0.05f : 0f;
                    h[x * 4] = HalfFloat.FromSingle(HalfFloat.ToSingle(s[x * 4]) * k + neg);
                    h[x * 4 + 1] = HalfFloat.FromSingle(HalfFloat.ToSingle(s[x * 4 + 1]) * k);
                    h[x * 4 + 2] = HalfFloat.FromSingle(HalfFloat.ToSingle(s[x * 4 + 2]) * k);
                    h[x * 4 + 3] = s[x * 4 + 3];
                }
            }
            double Time(nint src, int par)
            {
                var times = new List<double>();
                for (int i = 0; i < 6; i++)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    mapper.Convert(src, pitch, size, SurfaceRotation.Identity, dst, PxPoint.Origin, par);
                    times.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                }
                return Median(times.Skip(1).ToList()) ?? double.NaN; // the first run includes JIT
            }
            double sdrPar = Time(sdr, -1), sdrOne = Time(sdr, 1), hdrPar = Time(hdr, -1), hdrOne = Time(hdr, 1);
            r["tonemap_4k_sdr_ms"] = sdrPar;
            r["tonemap_4k_sdr_single_thread_ms"] = sdrOne;
            r["tonemap_4k_highlights_ms"] = hdrPar;
            r["tonemap_4k_highlights_single_thread_ms"] = hdrOne;
            mapper.Convert(sdr, pitch, size, SurfaceRotation.Identity, dst, PxPoint.Origin);
            long off = 0;
            int max = 0;
            for (int y = 0; y < size.Height; y++)
            {
                for (int x = 0; x < size.Width; x++)
                {
                    int dlt = MaxChannelDelta(dst.GetPixel(x, y), source.GetPixel(x, y));
                    max = Math.Max(max, dlt);
                    if (dlt > 1) off++;
                }
            }
            check("tone map 4K", off == 0 && sdrPar < 50 && hdrPar < 100,
                $"SDR-only {sdrPar:F1} ms ({sdrOne:F1} single-threaded), 30 % highlights {hdrPar:F1} ms ({hdrOne:F1} single-threaded) on {Environment.ProcessorCount} logical CPUs; SDR passthrough: {off} px beyond ±1 (max delta {max})");
        }
        finally
        {
            NativeMemory.Free((void*)sdr);
            NativeMemory.Free((void*)hdr);
        }
    }

    private static string ShortName(string device) => device.StartsWith(@"\\.\", StringComparison.Ordinal) ? device[4..] : device;
}
