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
/// <c>settings_reopen_ms</c>, every screen visited, closed, and 5 s later what that second round added
/// (<c>settings_growth_after_reopen_*</c>, not a budget key: one-time cost or a leak per open). Never activated.
/// </summary>
internal static class SettingsMeasure
{
    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        int exit = Program.ExitFailure;
        try
        {
            Require(host.Screens.FactoryCalls == 0, $"{host.Screens.FactoryCalls} screen factories ran before the window opened");
            await Task.Delay(1000);
            var (pb0, pws0) = ProcessMemory.Query();

            var (w, openMs) = await OpenAsync(host);
            r["settings_open_ms"] = openMs;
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
            r["settings_screen_visits"] = visits;
            r["settings_screen_switch_ms_max"] = slowest;
            await CloseAsync(w);

            await Task.Delay(TimeSpan.FromSeconds(5));
            var (pb1, pws1) = ProcessMemory.Query();
            r["settings_retained_private_ws_mb"] = (pws1 - pws0) / 1048576.0;
            r["settings_retained_private_bytes_mb"] = (pb1 - pb0) / 1048576.0;
            r["settings_memory_before"] = $"private working set {pws0 / 1048576.0:F1} MB, private bytes {pb0 / 1048576.0:F1} MB";

            var (w2, reopenMs) = await OpenAsync(host);
            r["settings_reopen_ms"] = reopenMs;
            foreach (var screen in w2.ScreenList) w2.Navigate(screen.Id);
            await w2.NextFrameAsync();
            await CloseAsync(w2);

            // Not a budget key: what a second open and close adds. Near 0 means the first figure is one-time cost (fonts,
            // templates, code first touched), not something each open leaks.
            await Task.Delay(TimeSpan.FromSeconds(5));
            var (pb2, pws2) = ProcessMemory.Query();
            r["settings_growth_after_reopen_ws_mb"] = (pws2 - pws1) / 1048576.0;
            r["settings_growth_after_reopen_bytes_mb"] = (pb2 - pb1) / 1048576.0;

            r["ok"] = true;
            exit = Program.ExitOk;
            Log.Info($"SETTINGS MEASURE DONE: open {openMs:F1} ms, reopen {reopenMs:F1} ms, slowest first visit {slowest:F1} ms, retained {(pws1 - pws0) / 1048576.0:F1} MB WS / {(pb1 - pb0) / 1048576.0:F1} MB private, a second open and close adds {(pws2 - pws1) / 1048576.0:F1} / {(pb2 - pb1) / 1048576.0:F1} MB");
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
