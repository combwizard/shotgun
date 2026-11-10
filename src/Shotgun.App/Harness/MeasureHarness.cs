using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Profiles;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Harness;

/// <summary>
/// --measure FILE: runs --selftest N times, each in a fresh process with its own isolated profile (so cold start is
/// real and nothing leaks between runs), then one idle process, and writes the statistics tools/gate.ps1 checks
/// against docs/budgets.json. Does not start Avalonia itself. Only ever waits on / kills processes it started.
/// </summary>
internal static class MeasureHarness
{
    private static readonly string[] StatKeys =
    [
        "hotkey_to_overlay_ms", "confirm_to_editor_ms", "cold_start_to_tray_ms",
        "post_capture_private_bytes_mb", "post_capture_private_working_set_mb",
        "hotkey_to_overlay_rendered_ms", "confirm_to_editor_rendered_ms", "main_to_tray_ms", "process_start_to_main_ms",
        "overlay_frame_interval_ms_median", "overlay_frame_interval_ms_max", "overlay_render_cpu_ms_median",
        "ui_thread_max_block_ms_during_output",
    ];

    public static int Run(AppOptions o, ProfilePaths profile)
    {
        ArgumentNullException.ThrowIfNull(o);
        var self = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        var root = profile.IsolatedRoot ?? throw new InvalidOperationException("--measure needs --profile-dir");
        var outPath = Path.GetFullPath(o.MeasureOut!);
        Log.Info($"measure: exe {self}; runs {o.Runs}; out {outPath}");

        var json = new JsonObject
        {
            ["app"] = "Shotgun (C# / .NET 10 + Avalonia 12.1.6)",
            ["version"] = typeof(MeasureHarness).Assembly.GetName().Version?.ToString(3),
            ["generated_local"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["machine"] = $"Windows {Environment.OSVersion.Version}, .NET {Environment.Version}, {Environment.ProcessorCount} logical CPUs",
            ["timer"] = $"Stopwatch (QueryPerformanceCounter), {Stopwatch.Frequency} Hz",
            ["runs"] = o.Runs,
            ["measured_exe"] = self,
            ["exe_bytes"] = new FileInfo(self).Length,
            ["monitors"] = new JsonArray(Monitors.Enumerate().Select(m => (JsonNode?)JsonValue.Create(m.ToString())).ToArray()),
        };
        if (o.MeasureNote != null) json["run_note"] = o.MeasureNote;

        var runs = new List<JsonObject>();
        var exitCodes = new JsonArray();
        for (int i = 1; i <= o.Runs; i++)
        {
            Log.Info($"measure: selftest run {i}/{o.Runs}");
            var (r, code) = RunChild(self, Path.Combine(root, "runs", $"selftest-{i}"), ["--selftest", "--post-wait", "5", "--exit-after", "60"], TimeSpan.FromSeconds(75));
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
        var errors = runs.Where(r => r["ok"]?.GetValue<bool>() != true).Select(r => r["error"]?.GetValue<string>()).OfType<string>().ToList();
        if (errors.Count > 0) json["selftest_errors"] = new JsonArray(errors.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray());

        Log.Info($"measure: idle run ({o.IdleSeconds} s)");
        var (idle, idleCode) = RunChild(self, Path.Combine(root, "runs", "idle"),
            ["--idle-measure", o.IdleSeconds.ToString(CultureInfo.InvariantCulture), "--exit-after", (o.IdleSeconds + 40).ToString(CultureInfo.InvariantCulture)],
            TimeSpan.FromSeconds(o.IdleSeconds + 60));
        json["idle_exit_code"] = idleCode;
        json["idle_seconds"] = o.IdleSeconds;
        json["idle_private_bytes_mb"] = Round(idle?["idle_private_bytes_mb"]?.GetValue<double>());
        json["idle_private_working_set_mb"] = Round(idle?["idle_private_working_set_mb"]?.GetValue<double>());

        json["notes"] = new JsonArray(
            "hotkey_to_overlay_ms: capture trigger -> every per-monitor overlay has a rendered frame, all are uncloaked and DwmFlush() returned (on screen). *_rendered_ms stops at the last CompositionBatch.Rendered, before uncloak.",
            "confirm_to_editor_ms: selection confirmed -> editor's first frame rendered, editor + toolbar uncloaked, DwmFlush() returned. The editor window is pre-created hidden and re-used.",
            "Startup warm-up: one cloaked overlay cycle and one cloaked editor open run after the tray icon is registered; nothing is visible. Automated runs never take focus and do not register the global hotkey.",
            "ui_thread_max_block_ms_during_output: longest wait of a highest-priority dispatcher heartbeat (polled every ~1 ms) from Enter in the editor (Done) until the output toast is on screen: editor close, encode, clipboard, spool write, move to the folder, toast. The budget applies to the max over all runs.",
            "post_capture_*: after the first selftest cycle (editor closed) plus --post-wait 5 s. idle_*: one process sat in the tray for idle_seconds. private_bytes = commit (PrivateUsage), private_working_set = resident private memory.",
            "exe_bytes: size of the measured executable (the self-contained single file when run from publish/self-contained).");

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Log.Info($"measure: wrote {outPath}; {ok}/{o.Runs} selftests ok, idle exit {idleCode}");
        return ok == o.Runs && idle?["ok"]?.GetValue<bool>() == true ? Program.ExitOk : Program.ExitFailure;
    }

    private static double? Round(double? v) => v is { } d ? Math.Round(d, 2) : null;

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
