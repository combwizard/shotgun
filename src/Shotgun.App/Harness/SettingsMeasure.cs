using Shotgun.App.Shell;
using Shotgun.Core.Diagnostics;
using Shotgun.Platform.Windows;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --measure-settings (docs/SETTINGS.md 7), a child of --measure, in one process with an isolated profile: memory
/// before the main window opens; <c>settings_open_ms</c> from the open call to the first frame on screen; the slowest
/// first visit to a screen (<c>settings_screen_switch_ms_max</c>, navigation to the next rendered frame); close; 5 s
/// later the memory again (<c>settings_retained_*</c>: after minus before, same process); then
/// <see cref="ReopenRounds"/> rounds of open (the first is <c>settings_reopen_ms</c>), every screen visited, close and
/// 5 s, each with what memory gained since the first close (<c>settings_growth_after_reopen_*</c> after the first of
/// them, <c>settings_growth_after_last_reopen_*</c> after the last, every round in <c>settings_reopen_rounds</c>; not
/// budget keys: levelling off is one-time cost, a steady climb a leak per open). Never activated.
/// </summary>
internal static class SettingsMeasure
{
    /// <summary>Open, visit and close rounds after the first, to see whether retained memory levels off.</summary>
    public const int ReopenRounds = 5;

    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        int exit = Program.ExitFailure;
        try
        {
            Require(host.Screens.FactoryCalls == 0, $"{host.Screens.FactoryCalls} screen factories ran before the window opened");
            await Task.Delay(1000);
            var (pb0, pws0) = ProcessMemory.Query();

            // Each round runs in its own method: a window referenced from this method's state machine would stay alive
            // with its whole visual tree and be counted as retained (it was, up to phase 3).
            var windows = new List<WeakReference>();
            var (openMs, slowest, visits) = await FirstRoundAsync(host, windows);
            r["settings_open_ms"] = openMs;
            r["settings_screen_visits"] = visits;
            r["settings_screen_switch_ms_max"] = slowest;

            await Task.Delay(TimeSpan.FromSeconds(5));
            var (pb1, pws1) = ProcessMemory.Query();
            r["settings_retained_private_ws_mb"] = Mb(pws1, pws0);
            r["settings_retained_private_bytes_mb"] = Mb(pb1, pb0);
            r["settings_memory_before"] = $"private working set {pws0 / 1048576.0:F1} MB, private bytes {pb0 / 1048576.0:F1} MB";

            // Reopen rounds: open, visit every screen, close, 5 s, memory. Not budget keys: what each further round adds
            // over the memory after the first close. Levelling off means the first figure is one-time cost (fonts,
            // templates, code first touched); a steady climb is something each open keeps alive.
            double reopenMs = 0;
            var rounds = new List<string>();
            var growthWs = new List<double>();
            var growthBytes = new List<double>();
            for (int round = 1; round <= ReopenRounds; round++)
            {
                double ms = await RoundAsync(host, windows);
                if (round == 1) reopenMs = ms;
                await Task.Delay(TimeSpan.FromSeconds(5));
                var (pb, pws) = ProcessMemory.Query();
                growthWs.Add(Mb(pws, pws1));
                growthBytes.Add(Mb(pb, pb1));
                rounds.Add($"round {round + 1}: open {ms:F1} ms; since the first close {growthWs[^1]:+0.00;-0.00} MB WS, {growthBytes[^1]:+0.00;-0.00} MB private; managed heap after the last GC {GC.GetGCMemoryInfo().HeapSizeBytes / 1048576.0:F1} MB");
            }
            r["settings_reopen_ms"] = reopenMs;
            // As in phase 3: what the second open, visit and close added.
            r["settings_growth_after_reopen_ws_mb"] = growthWs[0];
            r["settings_growth_after_reopen_bytes_mb"] = growthBytes[0];
            r["settings_growth_after_last_reopen_ws_mb"] = growthWs[^1];
            r["settings_growth_after_last_reopen_bytes_mb"] = growthBytes[^1];
            r["settings_reopen_rounds"] = rounds;

            // What is still alive of the closed windows after a full collection (after every memory reading above).
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            int alive = windows.Count(x => x.IsAlive);
            r["settings_windows_alive_after_gc"] = alive;
            r["settings_managed_heap_after_gc_mb"] = GC.GetGCMemoryInfo().HeapSizeBytes / 1048576.0;
            Require(alive == 0, $"{alive} of {windows.Count} closed main windows are still alive after a full collection");

            r["ok"] = true;
            exit = Program.ExitOk;
            Log.Info($"SETTINGS MEASURE DONE: open {openMs:F1} ms, reopen {reopenMs:F1} ms, slowest first visit {slowest:F1} ms, retained {Mb(pws1, pws0):F1} MB WS / {Mb(pb1, pb0):F1} MB private; {ReopenRounds} more rounds add {string.Join(", ", growthWs.Select(g => g.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)))} MB WS / {string.Join(", ", growthBytes.Select(g => g.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)))} MB private");
        }
        catch (Exception ex)
        {
            r["ok"] = false;
            r["error"] = ex.ToString();
            Log.Error("SETTINGS MEASURE FAILED", ex);
        }
        r.WriteTo(host.Options.ChildResult ?? Path.Combine(host.Profile.IsolatedRoot ?? ".", "settings-measure.json"));
        host.Quit(exit);
    }

    /// <summary>A difference in MB; negative when memory went down (the counters are unsigned).</summary>
    private static double Mb(ulong after, ulong before) => ((double)after - before) / 1048576.0;

    /// <summary>The first round: open, the first visit to every other screen (timed), close.</summary>
    private static async Task<(double OpenMs, double Slowest, List<string> Visits)> FirstRoundAsync(AppHost host, List<WeakReference> windows)
    {
        var (w, openMs) = await OpenAsync(host);
        double slowest = 0;
        var visits = new List<string>();
        foreach (var screen in w.ScreenList.Skip(1).Concat(w.ScreenList.Take(1)))
        {
            if (w.ViewOf(screen.Id) != null) continue;
            long t0 = Timing.Now;
            w.Navigate(screen.Id);
            await WithTimeout(w.NextFrameAsync(), 5000, $"the first frame of {screen.Id}");
            double ms = Timing.Ms(t0, Timing.Now);
            slowest = Math.Max(slowest, ms);
            visits.Add($"{screen.Id} {ms:F1} ms");
        }
        windows.Add(new WeakReference(w));
        await CloseAsync(w);
        return (openMs, slowest, visits);
    }

    /// <summary>A further round: open, visit every screen, close. Returns the open time.</summary>
    private static async Task<double> RoundAsync(AppHost host, List<WeakReference> windows)
    {
        var (w, ms) = await OpenAsync(host);
        foreach (var screen in w.ScreenList)
        {
            w.Navigate(screen.Id);
            await w.NextFrameAsync();
        }
        windows.Add(new WeakReference(w));
        await CloseAsync(w);
        return ms;
    }

    private static async Task<(MainWindow Window, double Ms)> OpenAsync(AppHost host)
    {
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long t0 = Timing.Now;
        var w = host.ShowSettingsNext(link: GeneralSettingsPage.Id, activate: false, onMonitor: host.ResolveMonitorOption());
        if (w.FirstFramePresentedAt != 0) shown.TrySetResult();
        w.FirstFramePresented += () => shown.TrySetResult();
        await WithTimeout(shown.Task, 10000, "the main window's first frame");
        return (w, Timing.Ms(t0, w.FirstFramePresentedAt));
    }

    private static async Task CloseAsync(MainWindow w)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Closed += (_, _) => closed.TrySetResult();
        w.Close();
        await WithTimeout(closed.Task, 5000, "the main window to close");
    }
}
