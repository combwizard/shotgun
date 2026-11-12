using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shotgun.App.Output;
using Shotgun.Core.Settings;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Core.Output.Spool;
using Shotgun.Core.Pipeline;
using Shotgun.Core.Profiles;
using Shotgun.Platform.Windows;
using Shotgun.Rendering;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --selftest-output (V1.md 3.5), in-process, with the editor off ("open editor after capture" = off, so each
/// selection goes straight to the outputs) and a switchable fake target in front of the save folder:
/// <list type="number">
/// <item>Clipboard timing for a 4K image on the UI thread (must be under 20 ms).</item>
/// <item>Success to a local folder: clipboard + spool + move, same bytes, spool empty, toast with thumbnail and path
/// at the bottom right, auto-hide after 4 s, hover pauses it.</item>
/// <item>File name pattern and sanitizing end to end (hostile pattern, reserved name, counter, monitor).</item>
/// <item>Collisions: -1, -2, -3, the existing file untouched.</item>
/// <item>Unreachable target (the fake hangs like a dead SMB server): the move times out after 10 s, the image stays
/// in the spool with its sidecar, toast "saved locally", tray count; the UI thread is never blocked over 50 ms.</item>
/// <item>The target becomes reachable (swapped): the scheduled retry delivers it; toast.</item>
/// <item>A real file-system failure (a file where the folder should be), then "Retry now" once it is fixed.</item>
/// <item>Optional (--real-unc): one real, unresolvable UNC path (\\shotgun-test.invalid\share), once.</item>
/// <item>Startup retry and crash recovery in a child process with its own profile and a prepared spool.</item>
/// </list>
/// Throughout, a dispatcher heartbeat measures UI-thread blocking and checks that the toast never becomes the
/// foreground window.
/// </summary>
internal static class OutputSelfTest
{
    private const double MaxUiGapMs = 50;
    private const double ClipboardBudgetMs = 20;

    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        int exit = Program.ExitFailure;
        int foregroundHits = 0;
        var gaps = new List<(string Phase, double Ms)>();
        var toasts = new List<ToastContent>();
        void OnToast(ToastContent t)
        {
            lock (toasts) toasts.Add(t);
        }
        host.Toasts.Presented += OnToast;
        using var hb = new UiHeartbeat(() =>
        {
            if (host.Toasts.IsCreated && host.Toasts.Window.Current != null && Dwm.Foreground() == host.Toasts.Window.Hwnd) foregroundHits++;
        });
        try
        {
            var root = host.Profile.IsolatedRoot ?? throw new HarnessException("no isolated profile");
            var targets = Path.Combine(root, "targets");
            var fake = host.FakeTarget ?? throw new HarnessException("no fake target");
            host.UpdateSettings(s => s with { Capture = s.Capture with { Annotate = AnnotateMode.Off } }, "selftest-output: editor off");
            var primary = MonitorLayout.Primary(host.CurrentMonitors);

            await ClipboardTimingAsync(host, r, primary);

            // ---------------------------------------------------------------- 1. local target
            var local = Path.Combine(targets, "local");
            SetFolder(host, local, FileNamePattern.Default);
            var (report, ui) = await CaptureAsync(host, hb, primary, 0, "local");
            gaps.Add(("local", ui));
            var clip = report.For(OutputIds.Clipboard);
            Require(clip is { Success: true }, "clipboard failed: " + clip?.Error);
            var final = await WithTimeout(report.For(OutputIds.Folder)!.FinalAsync(), 15000, "move to the local folder");
            Require(final is { Success: true, Location: not null }, "local save failed: " + final.Error);
            Require(Path.GetDirectoryName(final.Location) == local, $"saved to {final.Location}, not into {local}");
            var clipPng = ClipboardReader.GetPng(host.MessageHwnd) ?? throw new HarnessException("no PNG on the clipboard");
            Require((await File.ReadAllBytesAsync(final.Location!)).AsSpan().SequenceEqual(clipPng), "saved bytes != clipboard bytes");
            Require(SpoolFiles(host).Count == 0 && host.Spool.PendingCount == 0, "spool not empty after a local save");
            var toast = await WaitForToast(toasts, t => t.Title == "Saved", "the Saved toast");
            Require(toast.Body == final.Location && toast.RevealPath == final.Location && toast.Thumbnail != null && toast.Detail == "Also copied to the clipboard",
                $"toast: '{toast.Title}' '{toast.Body}' '{toast.Detail}' thumbnail {toast.Thumbnail != null}");
            await CheckToastPlacementAsync(host, r);
            ToastShot(host, "toast_saved.png");
            r["local"] = $"ok: {Path.GetFileName(final.Location)}; UI max gap {ui:F1} ms";

            // ---------------------------------------------------------------- 2. toast auto-hide and hover pause
            await ToastTimingAsync(host, r);

            // ---------------------------------------------------------------- 3. pattern + sanitizing end to end
            const string hostile = "../{yyyy}/CON:<x>|\"*? {monitor} {counter}..";
            SetFolder(host, local, hostile);
            int counter = host.Settings.Output.NextCounter;
            (report, ui) = await CaptureAsync(host, hb, primary, 1, "sanitize");
            gaps.Add(("sanitize", ui));
            final = await WithTimeout(report.For(OutputIds.Folder)!.FinalAsync(), 15000, "sanitized save");
            var expectName = FileNameSanitizer.Sanitize($"../{DateTimeOffset.Now.Year}/CON:<x>|\"*? 1 {counter}..").Name + ".png";
            Require(final is { Success: true } && Path.GetFileName(final.Location) == expectName && Path.GetDirectoryName(final.Location) == local,
                $"sanitized: got {final.Location}, expected {expectName} in {local}");
            Require(host.Settings.Output.NextCounter == counter + 1, $"counter {host.Settings.Output.NextCounter}, expected {counter + 1}");
            SetFolder(host, local, "NUL");
            (report, ui) = await CaptureAsync(host, hb, primary, 2, "reserved");
            gaps.Add(("reserved", ui));
            final = await WithTimeout(report.For(OutputIds.Folder)!.FinalAsync(), 15000, "reserved-name save");
            Require(final is { Success: true } && Path.GetFileName(final.Location) == "_NUL.png", $"reserved name: got {final.Location}");
            r["sanitize"] = $"ok: '{hostile}' -> {expectName}; 'NUL' -> _NUL.png; counter {counter} -> {counter + 1}";

            // ---------------------------------------------------------------- 4. collisions
            var sentinel = Path.Combine(local, "collide.png");
            await File.WriteAllTextAsync(sentinel, "existing file, must survive");
            SetFolder(host, local, "collide");
            var names = new List<string>();
            for (int i = 0; i < 3; i++)
            {
                (report, ui) = await CaptureAsync(host, hb, primary, 3 + i, "collide");
                gaps.Add(("collide", ui));
                final = await WithTimeout(report.For(OutputIds.Folder)!.FinalAsync(), 15000, "collision save");
                Require(final.Success, "collision save failed: " + final.Error);
                names.Add(Path.GetFileName(final.Location!));
            }
            Require(names.SequenceEqual(["collide-1.png", "collide-2.png", "collide-3.png"]), "collisions: " + string.Join(", ", names));
            Require(await File.ReadAllTextAsync(sentinel) == "existing file, must survive", "the existing collide.png was overwritten");
            r["collisions"] = "ok: " + string.Join(", ", names) + "; existing file untouched";

            // ---------------------------------------------------------------- 5. unreachable target: timeout, spool, tray
            var share = Path.Combine(targets, "share");
            SetFolder(host, share, FileNamePattern.Default);
            host.Spool.Options = host.Spool.Options with { Backoff = [TimeSpan.FromSeconds(2)] }; // in-process only: retry soon once reachable
            fake.Mode = FakeTargetMode.Unreachable;
            lock (toasts) toasts.Clear();
            var t0 = Timing.Now;
            (report, ui) = await CaptureAsync(host, hb, primary, 6, "unreachable: accept", waitForToast: false);
            double acceptMs = Timing.Ms(t0, Timing.Now);
            var folderResult = report.For(OutputIds.Folder)!;
            Require(folderResult.Success && folderResult.Completion != null, "the folder did not accept the image into the spool");
            final = await WithTimeout(folderResult.FinalAsync(), 20000, "the move timeout");
            double timeoutMs = Timing.Ms(t0, Timing.Now);
            double unreachableGap = hb.MaxGapMs;
            gaps.Add(("unreachable: accept .. timeout", unreachableGap));
            Require(final is { Success: false, IsDeferred: true, Location: not null }, $"unreachable: expected 'kept in the spool', got success={final.Success} deferred={final.IsDeferred}");
            Require(timeoutMs - acceptMs is >= 9500 and <= 11500, $"timeout after {timeoutMs - acceptMs:F0} ms past acceptance (budget 10 s)");
            Require(File.Exists(final.Location), "the spooled image is gone");
            var sidecarPath = Path.ChangeExtension(final.Location!, SpoolSidecarExtension);
            var sidecar = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(sidecarPath), SpoolJsonContext.File.SpoolSidecar)!;
            Require(sidecar.TargetFolder == share && sidecar.Attempts == 1 && sidecar.Failures == 1, $"sidecar: {sidecar}");
            Require(host.Spool.PendingCount == 1, $"pending {host.Spool.PendingCount}");
            var pendingToast = await WaitForToast(toasts, t => t.Kind == ToastKind.Pending, "the 'saved locally' toast");
            Require(pendingToast.Title == "Saved locally, will retry" && pendingToast.Actions.Any(a => a.Label == "Open spool folder") && pendingToast.Body!.Contains(share, StringComparison.Ordinal),
                $"pending toast: '{pendingToast.Title}' '{pendingToast.Body}'");
            await Task.Delay(300);
            ToastShot(host, "toast_pending.png");
            bool sawSaving;
            lock (toasts) sawSaving = toasts.Any(t => t.Kind == ToastKind.Progress);
            Require(sawSaving, "no 'Saving...' toast while the move was slow");
            await Task.Delay(100); // the tray update is posted
            Require(host.TrayToolTip.Contains("1 image waiting to be saved", StringComparison.Ordinal) && host.TrayOpenSpoolVisible,
                $"tray: '{host.TrayToolTip}', spool item visible {host.TrayOpenSpoolVisible}");
            Require(unreachableGap < MaxUiGapMs, $"UI thread blocked {unreachableGap:F1} ms while the target hung ({hb.MaxGapPhase})");
            r["unreachable"] = $"ok: accepted in {acceptMs:F0} ms, timed out {timeoutMs - acceptMs:F0} ms later, kept in the spool ({Path.GetFileName(final.Location)} + sidecar), UI max gap {unreachableGap:F1} ms, tray '{host.TrayToolTip.Replace('\n', ' ')}'";

            // ---------------------------------------------------------------- 6. target reachable again: the scheduled retry delivers
            var spooledBytes = await File.ReadAllBytesAsync(final.Location!);
            var delivered = new TaskCompletionSource<SpoolEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnSpool(SpoolEvent e)
            {
                if (e.Kind == SpoolEventKind.Delivered) delivered.TrySetResult(e);
            }
            host.SpoolChanged += OnSpool;
            lock (toasts) toasts.Clear();
            hb.Reset();
            fake.Mode = FakeTargetMode.Ok; // the hung call fails now; the retry 2 s later reaches the share
            var ev = await WithTimeout(delivered.Task, 15000, "the retry after the target came back");
            host.SpoolChanged -= OnSpool;
            Require(ev.IsRetry && ev.FinalPath != null && Path.GetDirectoryName(ev.FinalPath) == share, $"retry delivered to {ev.FinalPath}");
            Require((await File.ReadAllBytesAsync(ev.FinalPath!)).AsSpan().SequenceEqual(spooledBytes), "retried file differs from the spooled one");
            await Task.Delay(100);
            Require(SpoolFiles(host).Count == 0 && host.Spool.PendingCount == 0, "spool not empty after the retry");
            var retryToast = await WaitForToast(toasts, t => t.Title == "Saved a waiting image", "the retry toast");
            Require(retryToast.Body == ev.FinalPath, $"retry toast body {retryToast.Body}");
            Require(!host.TrayToolTip.Contains("waiting", StringComparison.Ordinal) && !host.TrayOpenSpoolVisible, $"tray still shows pending: '{host.TrayToolTip}'");
            gaps.Add(("retry", hb.MaxGapMs));
            r["retry"] = $"ok: delivered {Path.GetFileName(ev.FinalPath)} after the swap; spool empty; toast '{retryToast.Title}'";

            // ---------------------------------------------------------------- 7. a real failure, then Retry now
            host.Spool.Options = host.Spool.Options with { Backoff = [TimeSpan.FromMinutes(10)] };
            var obstacle = Path.Combine(targets, "blocked");
            await File.WriteAllTextAsync(obstacle, "a file where the folder should be");
            var blockedFolder = Path.Combine(obstacle, "sub");
            SetFolder(host, blockedFolder, FileNamePattern.Default);
            t0 = Timing.Now;
            (report, ui) = await CaptureAsync(host, hb, primary, 7, "real failure", waitForToast: false);
            final = await WithTimeout(report.For(OutputIds.Folder)!.FinalAsync(), 15000, "the failing move");
            gaps.Add(("real failure", hb.MaxGapMs));
            Require(final is { IsDeferred: true } && Timing.Ms(t0, Timing.Now) < 5000, $"real failure: deferred {final.IsDeferred} after {Timing.Ms(t0, Timing.Now):F0} ms ({final.Error})");
            File.Delete(obstacle);
            hb.Reset();
            var results = await WithTimeout(host.RetryNowAsync(), 15000, "retry now");
            gaps.Add(("retry now", hb.MaxGapMs));
            Require(results.Count == 1 && results[0].Outcome == SpoolOutcome.Delivered && Path.GetDirectoryName(results[0].FinalPath) == blockedFolder,
                "retry now: " + string.Join("; ", results.Select(x => $"{x.Outcome} {x.FinalPath} {x.Error}")));
            r["retry_now"] = $"ok: '{final.Error}' -> fixed -> Retry now delivered {Path.GetFileName(results[0].FinalPath)}";

            // ---------------------------------------------------------------- 8. optional: one real unresolvable UNC path
            if (host.Options.RealUnc) await RealUncAsync(host, hb, primary, r, gaps);
            else r["real_unc"] = "skipped (pass --real-unc to try \\\\shotgun-test.invalid\\share once)";

            // ---------------------------------------------------------------- 9. startup retry + crash recovery (child process)
            await StartupRecoveryAsync(host, r);

            // ---------------------------------------------------------------- summary
            double worst = gaps.Max(g => g.Ms);
            var worstPhase = gaps.First(g => g.Ms == worst).Phase;
            r["ui_thread_max_gap_ms"] = worst;
            r["ui_thread_max_gap_phase"] = worstPhase;
            r["ui_thread_gaps"] = gaps.Select(g => $"{g.Phase}: {g.Ms:F1} ms").ToList();
            r["ui_heartbeat_period_ms"] = hb.MeanPeriodMs;
            r["toast_foreground_samples"] = foregroundHits;
            Require(worst < MaxUiGapMs, $"UI thread blocked {worst:F1} ms during output ({worstPhase}); budget {MaxUiGapMs} ms");
            Require(foregroundHits == 0, $"the toast was the foreground window in {foregroundHits} heartbeat samples");
            Require(Dwm.HasNoActivate(host.Toasts.Window.Hwnd), "the toast window can be activated (no WS_EX_NOACTIVATE)");
            Require(Dwm.IsToolWindow(host.Toasts.Window.Hwnd), "the toast window would be listed in Alt+Tab (no WS_EX_TOOLWINDOW)");
            r["ok"] = true;
            exit = Program.ExitOk;
            Log.Info($"OUTPUT SELFTEST PASSED: UI max gap {worst:F1} ms ({worstPhase}), toast never foreground");
        }
        catch (Exception ex)
        {
            r["ok"] = false;
            r["error"] = ex.ToString();
            Log.Error("OUTPUT SELFTEST FAILED", ex);
        }
        finally
        {
            host.Toasts.Presented -= OnToast;
        }
        r.WriteTo(host.Options.ChildResult ?? Path.Combine(host.Profile.IsolatedRoot ?? ".", "output-result.json"));
        host.Quit(exit);
    }

    private const string SpoolSidecarExtension = Spooler.SidecarExtension;

    /// <summary>Evidence: the toast and a margin around it (the margin shows the real desktop: keep local).</summary>
    private static void ToastShot(AppHost host, string name)
    {
        if (host.Options.ShotsDir is not { } dir || !host.Toasts.IsCreated) return;
        Directory.CreateDirectory(dir);
        Grab(Dwm.GetFrameBounds(host.Toasts.Window.Hwnd).Inflate(16), Path.Combine(dir, name), zoom: 2);
    }

    private static void SetFolder(AppHost host, string folder, string pattern) =>
        host.UpdateSettings(s => s with { Output = s.Output with { SaveFolder = folder, FileNamePattern = pattern, SaveToFolder = true, CopyToClipboard = true } }, $"selftest-output: folder {folder}, pattern {pattern}");

    private static List<string> SpoolFiles(AppHost host) =>
        Directory.Exists(host.Profile.SpoolDirectory) ? Directory.GetFiles(host.Profile.SpoolDirectory).ToList() : [];

    /// <summary>
    /// One capture with the editor off: the overlay comes up, a rectangle is confirmed, the pipeline delivers.
    /// Returns the report and the longest UI-thread block from confirm until the pipeline (and, unless told otherwise,
    /// the folder's final result and its toast) are done.
    /// </summary>
    private static async Task<(OutputReport Report, double UiMaxGapMs)> CaptureAsync(AppHost host, UiHeartbeat hb, MonitorInfo primary, int n, string what, bool waitForToast = true)
    {
        var cap = await BeginCaptureAsync(host, $"selftest-output {what}");
        var rect = new PxRect(primary.Bounds.X + 200 + n * 37, primary.Bounds.Y + 150 + n * 11, 640, 400);
        hb.Reset();
        hb.Phase = $"{what}: confirm -> outputs";
        cap.Session.Confirm(rect);
        var result = await WithTimeout(cap.Run, 15000, $"{what}: pipeline");
        Require(result.Status == PipelineStatus.Delivered && result.Report != null, $"{what}: pipeline ended {result.Status}");
        if (waitForToast)
        {
            hb.Phase = $"{what}: move + toast";
            await WithTimeout(result.Report!.For(OutputIds.Folder)!.FinalAsync(), 15000, $"{what}: move");
            await Task.Delay(350); // toast shown and slid in
        }
        return (result.Report!, hb.MaxGapMs);
    }

    private static async Task<ToastContent> WaitForToast(List<ToastContent> toasts, Func<ToastContent, bool> match, string what, int ms = 5000)
    {
        var deadline = Timing.Now + (long)(ms * (Stopwatch.Frequency / 1000.0));
        while (true)
        {
            lock (toasts)
            {
                var t = toasts.LastOrDefault(match);
                if (t != null) return t;
            }
            if (Timing.Now > deadline) throw new TimeoutException($"timed out after {ms} ms waiting for {what}; toasts: {string.Join(" | ", toasts.Select(x => x.Title))}");
            await Task.Delay(20);
        }
    }

    private static async Task CheckToastPlacementAsync(AppHost host, HarnessResult r)
    {
        await Task.Delay(100);
        var w = host.Toasts.Window;
        Require(w.Current != null, "the toast is not on screen");
        var frame = Dwm.GetFrameBounds(w.Hwnd);
        var work = MonitorLayout.Primary(Monitors.Enumerate()).WorkArea;
        int margin = (int)Math.Round(12 * MonitorLayout.Primary(Monitors.Enumerate()).Scale);
        Require(work.Contains(frame) && Math.Abs(work.Right - margin - frame.Right) <= 2 && Math.Abs(work.Bottom - margin - frame.Bottom) <= 2,
            $"toast frame {frame}, expected 12 DIP inside the bottom right of {work}");
        Require(Dwm.GetCloaked(w.Hwnd) == 0, "the toast is still cloaked");
        Require(Dwm.Foreground() != w.Hwnd && Dwm.HasNoActivate(w.Hwnd), "the toast is the foreground window or can be activated");
        r["toast_frame"] = $"{frame} in work area {work}";
    }

    /// <summary>Auto-hide after 4 s; hovering pauses it, leaving restarts it.</summary>
    private static async Task ToastTimingAsync(AppHost host, HarnessResult r)
    {
        var w = host.Toasts.Window;
        Require(w.Current != null, "no toast to time");
        var hidden = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnHidden(ToastContent c, string reason) => hidden.TrySetResult(reason);
        // The Saved toast from the local save: it was presented ~0.5 s ago; it must be gone ~3.5 s from now.
        long t0 = Timing.Now;
        w.Dismissed += OnHidden;
        var reason = await WithTimeout(hidden.Task, 6000, "toast auto-hide");
        w.Dismissed -= OnHidden;
        double ms = Timing.Ms(t0, Timing.Now);
        Require(reason == "timeout" && ms is > 2500 and < 4600, $"auto-hide: '{reason}' after {ms:F0} ms more");

        // Hover pause.
        host.Toasts.Show(new ToastContent(ToastKind.Info, "Hover test", "This toast must stay while the pointer is over it", null, null, [], ToastContent.DefaultDuration, IsOutput: true));
        await Task.Delay(200);
        w.HandlePointerEntered();
        await Task.Delay(5000);
        Require(w.Current?.Title == "Hover test", "the toast hid while hovered");
        hidden = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Dismissed += OnHidden;
        long t1 = Timing.Now;
        w.HandlePointerExited();
        reason = await WithTimeout(hidden.Task, 6000, "toast hide after hover");
        w.Dismissed -= OnHidden;
        double after = Timing.Ms(t1, Timing.Now);
        Require(reason == "timeout" && after is > 3800 and < 4700, $"after hover: '{reason}' after {after:F0} ms");
        r["toast_timing"] = $"ok: auto-hide at ~4 s; hovered 5 s and stayed; hid {after:F0} ms after the pointer left";
    }

    /// <summary>
    /// V1.md 2.5: the clipboard must cost the UI thread under 20 ms for a 4K image. Measured for the worst case
    /// (noise: the PNG does not compress, ~25 MB + 33 MB of DIB) and a desktop-like image (the test pattern).
    /// </summary>
    private static async Task ClipboardTimingAsync(AppHost host, HarnessResult r, MonitorInfo primary)
    {
        static string F(double v) => v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        var ctx = new CaptureContext(DateTimeOffset.Now, new PxRect(0, 0, 3840, 2160), primary, 1, "selftest-output");
        foreach (var (name, make) in new (string, Func<PixelBuffer>)[] { ("noise", () => Noise(3840, 2160)), ("desktop-like", () => TestPattern.Create(new PxRect(0, 0, 3840, 2160))) })
        {
            using var px = make();
            var encoded = await Task.Run(() => host.Encoder.Encode(px));
            var ui = new List<double>();
            var total = new List<double>();
            var onThread = new List<double>();
            for (int i = 0; i < 5; i++)
            {
                long t0 = Timing.Now;
                var res = await host.Clipboard.DeliverAsync(encoded, ctx, CancellationToken.None);
                total.Add(Timing.Ms(t0, Timing.Now));
                var (prepare, set, uiMs) = host.Clipboard.LastTiming;
                ui.Add(uiMs);
                onThread.Add(prepare + set);
                Require(res.Success, "4K clipboard write failed");
                await Task.Delay(50);
            }
            var formats = ClipboardReader.ListFormats(host.MessageHwnd);
            Require(formats.Contains("PNG") && formats.Contains("CF_DIBV5") && !formats.Contains("HTML Format"), "4K clipboard formats: " + string.Join(", ", formats));
            var png = ClipboardReader.GetPng(host.MessageHwnd);
            Require(png != null && png.AsSpan().SequenceEqual(encoded.Bytes.Span), "the clipboard PNG differs from the encoded bytes");
            r[$"clipboard_4k_{name}_png_bytes"] = encoded.Bytes.Length;
            r[$"clipboard_4k_{name}_ui_thread_ms"] = ui.Select(F).ToList();
            r[$"clipboard_4k_{name}_clipboard_thread_ms"] = onThread.Select(F).ToList();
            r[$"clipboard_4k_{name}_total_ms_median"] = Median(total);
            Log.Info($"clipboard 4K {name} (PNG {encoded.Bytes.Length} bytes + 33 MB CF_DIBV5): UI thread {string.Join(", ", ui.Select(F))} ms; clipboard thread {string.Join(", ", onThread.Select(F))} ms");
            Require(ui.Max() < ClipboardBudgetMs, $"the clipboard held the UI thread {ui.Max():F1} ms for a 4K image ({name}; budget {ClipboardBudgetMs} ms)");
        }
    }

    private static unsafe PixelBuffer Noise(int w, int h)
    {
        var px = PixelBuffer.Allocate(new PxSize(w, h), clear: false);
        var p = (uint*)px.Address;
        uint x = 2463534242;
        for (long i = 0; i < (long)w * h; i++)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            p[i] = 0xFF000000u | (x & 0xFFFFFF);
        }
        px.IsOpaque = true;
        return px;
    }

    /// <summary>
    /// One real UNC path whose host can never resolve (RFC 2606 reserves .invalid): the move fails or times out on the
    /// worker, the UI thread stays free. Tried once, then removed from the spool so it is not retried.
    /// </summary>
    private static async Task RealUncAsync(AppHost host, UiHeartbeat hb, MonitorInfo primary, HarnessResult r, List<(string, double)> gaps)
    {
        const string unc = @"\\shotgun-test.invalid\share\Shotgun";
        var fake = host.FakeTarget!;
        fake.Mode = FakeTargetMode.Ok; // pass-through: the real file system and the real SMB client
        SetFolder(host, unc, FileNamePattern.Default);
        long t0 = Timing.Now;
        var (report, _) = await CaptureAsync(host, hb, primary, 8, "real unc", waitForToast: false);
        var final = await WithTimeout(report.For(OutputIds.Folder)!.FinalAsync(), 20000, "the real UNC attempt");
        double ms = Timing.Ms(t0, Timing.Now);
        gaps.Add(("real unc", hb.MaxGapMs));
        Require(final is { IsDeferred: true }, $"the .invalid share 'worked'? {final.Location}");
        Require(ms < 12000, $"the real UNC attempt took {ms:F0} ms to report (timeout 10 s)");
        var id = host.Spool.Snapshot().FirstOrDefault(i => i.TargetFolder == unc)?.Id;
        if (id != null) host.Spool.Remove(id);
        r["real_unc"] = $"ok: {unc} -> kept in the spool after {ms:F0} ms ({final.Error}); UI max gap {hb.MaxGapMs:F1} ms; removed so it is not retried";
    }

    /// <summary>
    /// A child process with its own profile starts with a prepared spool: an image + sidecar (a crash between spool
    /// and move), an image whose sidecar is corrupt, an image without a sidecar, a sidecar without an image and a
    /// leftover temp file. The child must deliver all three images at startup, quarantine the corrupt sidecar and
    /// leave the spool clean.
    /// </summary>
    private static async Task StartupRecoveryAsync(AppHost host, HarnessResult r)
    {
        var childRoot = Path.Combine(host.Profile.IsolatedRoot!, "child");
        var child = ProfilePaths.Isolated(childRoot);
        Directory.CreateDirectory(child.SpoolDirectory);
        var targetA = Path.Combine(childRoot, "targets", "a");
        byte[] Png(int x)
        {
            using var px = TestPattern.Create(new PxRect(x, 0, 120, 80));
            return PngEncoder.EncodeBytes(px, PngEncoder.DefaultOptions);
        }
        void Put(string name, byte[] bytes) => File.WriteAllBytes(Path.Combine(child.SpoolDirectory, name), bytes);
        string Sidecar(string target, string baseName) => JsonSerializer.Serialize(new SpoolSidecar { TargetFolder = target, BaseName = baseName, CreatedUtc = DateTimeOffset.UtcNow }, SpoolJsonContext.File.SpoolSidecar);
        Put("crashed~00000001.png", Png(0));
        File.WriteAllText(Path.Combine(child.SpoolDirectory, "crashed~00000001.json"), Sidecar(targetA, "crashed"));
        Put("corrupt~00000002.png", Png(500));
        File.WriteAllText(Path.Combine(child.SpoolDirectory, "corrupt~00000002.json"), "{ \"targetFolder\": \"C:\\\\x\", truncated");
        Put("orphan~00000003.png", Png(1000));
        File.WriteAllText(Path.Combine(child.SpoolDirectory, "gone~00000004.json"), Sidecar(targetA, "gone"));
        Put(".half~00000005.png.0123456789abcdef.tmp", [1, 2, 3]);

        var resultFile = Path.Combine(childRoot, "result.json");
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        foreach (var a in new[] { "--selftest-spool-recovery", "--profile-dir", childRoot, "--exit-after", "40", "--child-result", resultFile }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new HarnessException("could not start the recovery child");
        Log.Info($"selftest-output: recovery child PID {p.Id}");
        if (!await Task.Run(() => p.WaitForExit(50000)))
        {
            p.Kill(entireProcessTree: true); // our own child, by PID
            throw new HarnessException("the recovery child did not exit within 50 s");
        }
        Require(p.ExitCode == Program.ExitOk, $"recovery child exited with {p.ExitCode}");
        var childResult = File.Exists(resultFile) ? JsonNode.Parse(await File.ReadAllTextAsync(resultFile)) : null;

        Require(File.Exists(Path.Combine(targetA, "crashed.png")), "the crashed item was not delivered to its sidecar's folder");
        Require(File.Exists(Path.Combine(child.DefaultSaveFolder, "corrupt.png")) && File.Exists(Path.Combine(child.DefaultSaveFolder, "orphan.png")),
            "corrupt-sidecar / orphan images were not delivered to the save folder");
        Require(!File.Exists(Path.Combine(targetA, "gone.png")), "a sidecar without an image produced a file");
        var left = Directory.GetFiles(child.SpoolDirectory).Select(Path.GetFileName).ToList();
        Require(left.Count == 1 && left[0]!.StartsWith("corrupt~00000002.json.bad-", StringComparison.Ordinal), "spool after recovery: " + string.Join(", ", left));
        r["startup_recovery"] = $"ok: child PID {p.Id} delivered 3 images at startup (sidecar, corrupt sidecar, orphan), dropped a stale sidecar and a temp file, quarantined {left[0]}; child toast '{childResult?["retry_toast"]}'";
    }
}

/// <summary>--selftest-spool-recovery (child of --selftest-output): waits until startup recovery has emptied the spool.</summary>
internal static class SpoolRecoveryCheck
{
    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        int exit = Program.ExitFailure;
        const string expected = "Saved 3 waiting images";
        try
        {
            // Recovery started with the app (before the warm-up), so the toast may already have been shown.
            await WithTimeout(host.Spool.Recovered, 10000, "spool recovery");
            long t0 = Timing.Now;
            while (host.Spool.PendingCount > 0 && Timing.Ms(t0, Timing.Now) < 20000) await Task.Delay(100);
            r["pending_left"] = host.Spool.PendingCount;
            long t1 = Timing.Now;
            while (!host.Toasts.History.Contains(expected) && Timing.Ms(t1, Timing.Now) < 3000) await Task.Delay(50);
            var shown = host.Toasts.History.Contains(expected) ? expected : string.Join(" | ", host.Toasts.History);
            r["retry_toast"] = shown;
            r["ok"] = host.Spool.PendingCount == 0 && shown == expected;
            if (host.Spool.PendingCount == 0 && shown == expected) exit = Program.ExitOk;
            Log.Info($"spool recovery check: {host.Spool.PendingCount} left, toast '{shown}'");
        }
        catch (Exception ex)
        {
            r["ok"] = false;
            r["error"] = ex.ToString();
            Log.Error("SPOOL RECOVERY CHECK FAILED", ex);
        }
        r.WriteTo(host.Options.ChildResult);
        host.Quit(exit);
    }
}
