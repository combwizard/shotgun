using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Profiles;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Harness;

/// <summary>
/// --measure FILE: runs --selftest N times, each in a fresh process with its own isolated profile (so cold start is
/// real and nothing leaks between runs), then one idle process, and writes the statistics tools/gate.ps1 checks
/// against docs/budgets.json. Does not start Avalonia itself. Only ever waits on / kills processes it started.
/// With <c>--compare-backends a,b</c> it is an interleaved A/B instead: each round runs one selftest child per backend
/// (order alternating a,b then b,a, so drift on a live desktop hits both alike), then one idle child per backend, and
/// writes statistics per backend.
/// </summary>
internal static class MeasureHarness
{
    private static readonly string[] StatKeys =
    [
        "hotkey_to_overlay_ms", "confirm_to_editor_ms", "cold_start_to_tray_ms",
        "post_capture_private_bytes_mb", "post_capture_private_working_set_mb",
        "hotkey_to_overlay_rendered_ms", "confirm_to_editor_rendered_ms", "main_to_tray_ms", "process_start_to_main_ms",
        "overlay_frame_interval_ms_median", "overlay_frame_interval_ms_max", "overlay_render_cpu_ms_median",
        "ui_thread_max_block_ms_during_output", "capture_ms", "hdr_tone_map_ms_max",
    ];

    /// <summary>The main window's keys (docs/SETTINGS.md 7), from the --measure-settings child; single values.</summary>
    private static readonly string[] SettingsKeys =
    [
        "settings_open_ms", "settings_reopen_ms", "settings_slowest_first_visit_ms",
        "settings_retained_private_ws_mb", "settings_retained_private_bytes_mb",
        "settings_growth_after_reopen_ws_mb", "settings_growth_after_reopen_bytes_mb",
        "settings_growth_after_last_reopen_ws_mb", "settings_growth_after_last_reopen_bytes_mb",
        "settings_windows_alive_after_gc", "settings_managed_heap_after_gc_mb",
    ];

    public static int Run(AppOptions o, ProfilePaths profile)
    {
        ArgumentNullException.ThrowIfNull(o);
        var self = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        var root = profile.IsolatedRoot ?? throw new InvalidOperationException("--measure needs --profile-dir");
        var outPath = Path.GetFullPath(o.MeasureOut!);
        Log.Info($"measure: exe {self}; runs {o.Runs}; out {outPath}");
        if (o.CompareBackends != null) return RunComparison(o, self, root, outPath);
        string[] backendArgs = o.CaptureBackendGiven ? ["--capture-backend", CaptureBackendSelection.ToFlag(o.CaptureBackend)] : [];

        var json = new JsonObject
        {
            ["app"] = "Shotgun (C# / .NET 10 + Avalonia 12.1.6)",
            ["version"] = typeof(MeasureHarness).Assembly.GetName().Version?.ToString(3),
            ["generated_local"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["machine"] = $"Windows {Environment.OSVersion.Version}, .NET {Environment.Version}, {Environment.ProcessorCount} logical CPUs",
            ["timer"] = $"Stopwatch (QueryPerformanceCounter), {Stopwatch.Frequency} Hz",
            ["runs"] = o.Runs,
            ["measured_exe"] = self,
            ["capture_backend"] = CaptureBackendSelection.ToFlag(o.CaptureBackend),
            ["exe_bytes"] = new FileInfo(self).Length,
            ["monitors"] = new JsonArray(Monitors.Enumerate().Select(m => (JsonNode?)JsonValue.Create(m.ToString())).ToArray()),
        };
        if (o.MeasureNote != null) json["run_note"] = o.MeasureNote;

        var runs = new List<JsonObject>();
        var exitCodes = new JsonArray();
        for (int i = 1; i <= o.Runs; i++)
        {
            Log.Info($"measure: selftest run {i}/{o.Runs}");
            var (r, code) = RunChild(self, Path.Combine(root, "runs", $"selftest-{i}"), ["--selftest", "--post-wait", "5", "--exit-after", "60", .. backendArgs], TimeSpan.FromSeconds(75));
            exitCodes.Add((JsonNode?)JsonValue.Create(code));
            if (r != null) runs.Add(r);
            Thread.Sleep(750);
        }
        json["selftest_exit_codes"] = exitCodes;
        int ok = runs.Count(r => r["ok"]?.GetValue<bool>() == true);
        json["successful_runs"] = ok;
        foreach (var key in StatKeys)
        {
            var values = runs.Select(r => r[key]).OfType<JsonNode>().Select(v => v.GetValue<double>()).ToList();
            if (values.Count == 0) continue;
            var sorted = values.Order().ToList();
            json[key] = new JsonObject
            {
                ["min"] = Math.Round(sorted[0], 2),
                ["median"] = Math.Round(Harness.Median(sorted) ?? double.NaN, 2),
                ["max"] = Math.Round(sorted[^1], 2),
                ["values"] = new JsonArray(values.Select(v => (JsonNode?)JsonValue.Create(Math.Round(v, 2))).ToArray()),
            };
        }
        var perCapture = PerCaptureToneMap(runs);
        if (perCapture.Count > 0) json["hdr_tone_map_ms_per_capture"] = Stats(perCapture);
        var errors = runs.Where(r => r["ok"]?.GetValue<bool>() != true).Select(r => r["error"]?.GetValue<string>()).OfType<string>().ToList();
        if (errors.Count > 0) json["selftest_errors"] = new JsonArray(errors.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray());

        // The main window (docs/SETTINGS.md 7): open, first visits, close, retained memory, reopen, in one child.
        Log.Info("measure: settings window run");
        var (settings, settingsCode) = RunChild(self, Path.Combine(root, "runs", "settings"), ["--measure-settings", "--exit-after", "90", .. backendArgs], TimeSpan.FromSeconds(105));
        json["settings_exit_code"] = settingsCode;
        bool settingsOk = settings?["ok"]?.GetValue<bool>() == true;
        foreach (var key in SettingsKeys) json[key] = Round(settings?[key]?.GetValue<double>());
        if (settings?["settings_screen_visits"] is JsonArray visits) json["settings_screen_visits"] = visits.DeepClone();
        if (settings?["settings_reopen_rounds"] is JsonArray reopenRounds) json["settings_reopen_rounds"] = reopenRounds.DeepClone();
        if (!settingsOk && settings?["error"] is JsonNode settingsError) json["settings_error"] = settingsError.DeepClone();

        Log.Info($"measure: idle run ({o.IdleSeconds} s)");
        var (idle, idleCode) = RunChild(self, Path.Combine(root, "runs", "idle"),
            ["--idle-measure", o.IdleSeconds.ToString(CultureInfo.InvariantCulture), "--exit-after", (o.IdleSeconds + 40).ToString(CultureInfo.InvariantCulture), .. backendArgs],
            TimeSpan.FromSeconds(o.IdleSeconds + 60));
        json["idle_exit_code"] = idleCode;
        json["idle_seconds"] = o.IdleSeconds;
        json["idle_private_bytes_mb"] = Round(idle?["idle_private_bytes_mb"]?.GetValue<double>());
        json["idle_private_working_set_mb"] = Round(idle?["idle_private_working_set_mb"]?.GetValue<double>());

        // Report only: the gate pins GDI for every budgeted run (with an HDR output, `auto` captures it through DXGI,
        // which waits for a frame on a still desktop and falls back: docs/ARCHITECTURE.md, Known gaps). So that path stays in view,
        // an HDR output gets a few `auto` runs of its own, outside every budget.
        if (o.CaptureBackendGiven && o.CaptureBackend == CaptureBackendRequest.Gdi && HdrOutputCount() is > 0 and var hdr)
            json["auto_pass"] = AutoPass(self, root, Math.Min(o.Runs, 3), hdr);

        json["notes"] = new JsonArray(
            "hotkey_to_overlay_ms: capture trigger -> every per-monitor overlay has a rendered frame, all are uncloaked and DwmFlush() returned (on screen). *_rendered_ms stops at the last CompositionBatch.Rendered, before uncloak.",
            "confirm_to_editor_ms: selection confirmed -> editor's first frame rendered, editor + toolbar uncloaked, DwmFlush() returned. The editor window is pre-created hidden and re-used.",
            "Startup warm-up: one cloaked overlay cycle and one cloaked editor open run after the tray icon is registered; nothing is visible. Automated runs never take focus and do not register the global hotkey.",
            "ui_thread_max_block_ms_during_output: longest wait of a highest-priority dispatcher heartbeat (polled every ~1 ms) from Enter in the editor (Done) until the output toast is on screen: editor close, encode, clipboard, spool write, move to the folder, toast. The budget applies to the max over all runs.",
            "post_capture_*: after the first selftest cycle (editor closed) plus --post-wait 5 s. idle_*: one process sat in the tray for idle_seconds. private_bytes = commit (PrivateUsage), private_working_set = resident private memory.",
            "exe_bytes: size of the measured executable (the self-contained single file when run from publish/self-contained).",
            "capture_ms: the capture backend's own time for the first capture of the process (all outputs, frame ready).",
            "hdr_tone_map_ms_*: only with an HDR output. _max is the slowest tone map of each run; _per_capture is every HDR output of every capture of every run.",
            "settings_*: one --measure-settings child (the main window, never activated). open / reopen: the open call to the first frame on screen (uncloaked after DwmFlush); slowest_first_visit_ms: the slowest first visit to a screen (navigation to the next rendered frame); retained_*: memory 5 s after closing minus memory before opening, same process; growth_after_reopen_* / growth_after_last_reopen_*: what the first / last of five more open, visit-every-screen and close rounds added since the first close (settings_reopen_rounds lists each).",
            "auto_pass (report only, never a budget): with --capture-backend gdi and an HDR output, a few --selftest children with --capture-backend auto; captures_fell_back counts the measured captures in which an output planned for DXGI was read through GDI instead.");

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Log.Info($"measure: wrote {outPath}; {ok}/{o.Runs} selftests ok, settings window {(settingsOk ? "ok" : "FAILED")}, idle exit {idleCode}");
        return ok == o.Runs && idle?["ok"]?.GetValue<bool>() == true && settingsOk ? Program.ExitOk : Program.ExitFailure;
    }

    private static double? Round(double? v) => v is { } d ? Math.Round(d, 2) : null;

    /// <summary>How many outputs run in HDR now (0 when they cannot be queried).</summary>
    private static int HdrOutputCount()
    {
        try
        {
            return Platform.Windows.Capture.DisplayOutputs.Query().Count(d => d.IsHdr);
        }
        catch (Exception ex)
        {
            Log.Warn("measure: could not query the display outputs; no auto pass", ex);
            return 0;
        }
    }

    /// <summary>
    /// The report-only <c>auto</c> runs: <paramref name="runs"/> --selftest children with <c>--capture-backend auto</c>.
    /// What the hotkey path costs when an HDR output goes through DXGI, and how many of the measured captures fell back
    /// to GDI (a duplication that got no frame in time, on a desktop where nothing moved). Never a budget.
    /// </summary>
    private static JsonObject AutoPass(string self, string root, int runs, int hdrOutputs)
    {
        Log.Info($"measure: report-only auto pass ({runs} runs, {hdrOutputs} HDR output{(hdrOutputs == 1 ? "" : "s")})");
        var results = new List<JsonObject>();
        var codes = new JsonArray();
        for (int i = 1; i <= runs; i++)
        {
            var (r, code) = RunChild(self, Path.Combine(root, "runs", $"auto-{i}"), ["--selftest", "--post-wait", "5", "--exit-after", "60", "--capture-backend", "auto"], TimeSpan.FromSeconds(75));
            codes.Add((JsonNode?)JsonValue.Create(code));
            if (r != null) results.Add(r);
            Thread.Sleep(750);
        }
        var pass = new JsonObject
        {
            ["runs"] = runs,
            ["hdr_outputs"] = hdrOutputs,
            ["exit_codes"] = codes,
            ["successful_runs"] = results.Count(r => r["ok"]?.GetValue<bool>() == true),
            ["captures"] = results.Count(r => r["capture_fell_back"] != null),
            ["captures_fell_back"] = results.Count(r => r["capture_fell_back"]?.GetValue<bool>() == true),
            ["fallback_reasons"] = new JsonArray(results.SelectMany(r => r["capture_fallback_reasons"] as JsonArray ?? [])
                .OfType<JsonNode>().Select(n => n.GetValue<string>()).Distinct(StringComparer.Ordinal).Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
        };
        foreach (var key in new[] { "hotkey_to_overlay_ms", "capture_ms", "post_capture_private_bytes_mb", "post_capture_private_working_set_mb" })
        {
            var values = results.Select(r => r[key]).OfType<JsonNode>().Select(v => v.GetValue<double>()).ToList();
            if (values.Count > 0) pass[key] = Stats(values);
        }
        return pass;
    }

    private static List<double> PerCaptureToneMap(IEnumerable<JsonObject> runs) =>
        runs.SelectMany(r => r["hdr_tone_map_ms_values"] as JsonArray ?? []).OfType<JsonNode>().Select(v => v.GetValue<double>()).ToList();

    private static JsonObject Stats(IEnumerable<double> values)
    {
        var list = values.ToList();
        var sorted = list.Order().ToList();
        return new JsonObject
        {
            ["min"] = Math.Round(sorted[0], 2),
            ["median"] = Math.Round(Harness.Median(sorted) ?? double.NaN, 2),
            ["max"] = Math.Round(sorted[^1], 2),
            ["values"] = new JsonArray(list.Select(v => (JsonNode?)JsonValue.Create(Math.Round(v, 2))).ToArray()),
        };
    }

    /// <summary>--compare-backends: interleaved A/B of capture backends (selftest children, then idle children).</summary>
    private static int RunComparison(AppOptions o, string self, string root, string outPath)
    {
        var backends = o.CompareBackends!;
        var json = new JsonObject
        {
            ["app"] = "Shotgun (C# / .NET 10 + Avalonia 12.1.6)",
            ["mode"] = "interleaved backend comparison",
            ["generated_local"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["machine"] = $"Windows {Environment.OSVersion.Version}, .NET {Environment.Version}, {Environment.ProcessorCount} logical CPUs",
            ["runs_per_backend"] = o.Runs,
            ["backends"] = new JsonArray(backends.Select(b => (JsonNode?)JsonValue.Create(CaptureBackendSelection.ToFlag(b))).ToArray()),
        };
        if (o.MeasureNote != null) json["run_note"] = o.MeasureNote;
        var results = backends.ToDictionary(b => b, _ => new List<JsonObject>());
        var order = new JsonArray();
        for (int i = 1; i <= o.Runs; i++)
        {
            var round = i % 2 == 1 ? backends : backends.Reverse().ToList();
            foreach (var b in round)
            {
                string flag = CaptureBackendSelection.ToFlag(b);
                Log.Info($"measure: round {i}, backend {flag}");
                var (r, code) = RunChild(self, Path.Combine(root, "runs", $"selftest-{i}-{flag}"),
                    ["--selftest", "--post-wait", "5", "--exit-after", "60", "--capture-backend", flag], TimeSpan.FromSeconds(75));
                order.Add((JsonNode?)JsonValue.Create($"{i}:{flag}:{code}"));
                if (r != null) results[b].Add(r);
                Thread.Sleep(750);
            }
        }
        json["order"] = order;
        var per = new JsonObject();
        foreach (var b in backends)
        {
            var runs = results[b];
            var o2 = new JsonObject { ["successful_runs"] = runs.Count(r => r["ok"]?.GetValue<bool>() == true) };
            foreach (var key in StatKeys)
            {
                var values = runs.Select(r => r[key]).OfType<JsonNode>().Select(v => v.GetValue<double>()).ToList();
                if (values.Count > 0) o2[key] = Stats(values);
            }
            var perCapture = PerCaptureToneMap(runs);
            if (perCapture.Count > 0) o2["hdr_tone_map_ms_per_capture"] = Stats(perCapture);
            o2["frame_backends"] = new JsonArray(runs.Select(r => (JsonNode?)JsonValue.Create(r["capture_backend"]?.GetValue<string>())).ToArray());
            var errors = runs.Where(r => r["ok"]?.GetValue<bool>() != true).Select(r => r["error"]?.GetValue<string>()).OfType<string>().ToList();
            if (errors.Count > 0) o2["selftest_errors"] = new JsonArray(errors.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray());
            per[CaptureBackendSelection.ToFlag(b)] = o2;
        }
        foreach (var b in backends)
        {
            string flag = CaptureBackendSelection.ToFlag(b);
            var (idle, idleCode) = RunChild(self, Path.Combine(root, "runs", $"idle-{flag}"),
                ["--idle-measure", o.IdleSeconds.ToString(CultureInfo.InvariantCulture), "--exit-after", (o.IdleSeconds + 40).ToString(CultureInfo.InvariantCulture), "--capture-backend", flag],
                TimeSpan.FromSeconds(o.IdleSeconds + 60));
            var target = (JsonObject)per[flag]!;
            target["idle_exit_code"] = idleCode;
            target["idle_private_bytes_mb"] = Round(idle?["idle_private_bytes_mb"]?.GetValue<double>());
            target["idle_private_working_set_mb"] = Round(idle?["idle_private_working_set_mb"]?.GetValue<double>());
        }
        json["results"] = per;
        json["idle_seconds"] = o.IdleSeconds;
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        int okAll = backends.Sum(b => results[b].Count(r => r["ok"]?.GetValue<bool>() == true));
        Log.Info($"measure: comparison written to {outPath}; {okAll}/{o.Runs * backends.Count} selftests ok");
        return okAll == o.Runs * backends.Count ? Program.ExitOk : Program.ExitFailure;
    }

    /// <summary>Starts one child with its own isolated profile; kills only that child (and its tree) on timeout.</summary>
    private static (JsonObject? Result, int ExitCode) RunChild(string exe, string profileDir, string[] args, TimeSpan timeout)
    {
        Directory.CreateDirectory(profileDir);
        var resultFile = Path.Combine(profileDir, "result.json");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--profile-dir");
        psi.ArgumentList.Add(profileDir);
        psi.ArgumentList.Add("--child-result");
        psi.ArgumentList.Add(resultFile);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start child");
        Log.Info($"measure: started child PID {p.Id}: {string.Join(' ', args)}");
        if (!p.WaitForExit(timeout))
        {
            Log.Warn($"measure: child {p.Id} timed out after {timeout.TotalSeconds:F0} s; killing it (our own PID)");
            try
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(5000);
            }
            catch (InvalidOperationException)
            {
                // already gone
            }
            return (null, -1);
        }
        Log.Info($"measure: child {p.Id} exited with {p.ExitCode}");
        try
        {
            if (!File.Exists(resultFile)) return (null, p.ExitCode);
            return (JsonNode.Parse(File.ReadAllText(resultFile)) as JsonObject, p.ExitCode);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            Log.Warn("measure: bad child result", ex);
            return (null, p.ExitCode);
        }
    }
}
