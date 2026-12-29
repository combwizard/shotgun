using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Threading;
using Shotgun.App.Editor;
using Shotgun.App.Output;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Pipeline;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// <c>--selftest-faults</c>: failures and edge cases through the app's own code paths, in-process.
/// <list type="number">
/// <item>The overlay warm-up step failed on purpose at startup: the app runs, later steps ran, and the startup toast
/// queued before the warm-up was shown.</item>
/// <item>Exceptions nobody catches (on the UI dispatcher, in an async void, in an unobserved task) are logged and
/// counted; the app keeps running.</item>
/// <item>A capture that throws: an error toast, nothing left on screen, and the next capture works.</item>
/// <item>A Copy whose encode throws: a failed report, an error toast, and the next Copy works.</item>
/// <item>A capture triggered while the editor has edits asks first (V1.md 1.4), another key keeps editing, Esc
/// discards without a capture, a second trigger or Discard starts it; without edits the capture starts at once.</item>
/// <item>A capture cancelled before its capture task starts leaves no overlay shown.</item>
/// <item>Accessible names on every icon-only toolbar control, colour from the keyboard, the Done tooltip.</item>
/// <item>A setting change broadcast to our own watcher window re-reads the monitor layout and re-warms the overlays.</item>
/// <item>A changed move timeout reaches the spool at once; a setting changed just before Quit is on disk after it
/// (a child process, slow settings writes).</item>
/// <item>Windows shutting down: with the windows parked, a capture overlay up, or the editor open with edits, a child
/// lets the session end, exits, and keeps the setting changed just before (<see cref="SessionEndCheck"/>).</item>
/// <item>A child started on a corrupt, a newer-version and an unreadable settings.json gets the start-up toast that fits,
/// and only the corrupt one is ever written (<see cref="SettingsStartupCheck"/>).</item>
/// </list>
/// </summary>
internal static class FaultSelfTest
{
    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        int exit = Program.ExitFailure;
        try
        {
            await WarmupFailureAsync(host, r);
            await UncaughtExceptionsAsync(host, r);
            await CaptureFailureAsync(host, r);
            await EncodeFailureAsync(host, r);
            await CaptureWithEditsAsync(host, r);
            await CancelBeforeCaptureStartsAsync(host, r);
            await LayoutRefreshAsync(host, r);
            await SettingsAsync(host, r);
            await SessionEndAsync(host, r);
            await SettingsStartupAsync(host, r);
            r["ok"] = true;
            exit = Program.ExitOk;
            Log.Info("FAULTS SELFTEST PASSED");
        }
        catch (Exception ex)
        {
            r["ok"] = false;
            r["error"] = ex.ToString();
            Log.Error("FAULTS SELFTEST FAILED", ex);
        }
        r.WriteTo(host.Options.ChildResult);
        host.Quit(exit);
    }

    private static async Task<bool> EventuallyAsync(Func<bool> condition, int ms)
    {
        long t0 = Timing.Now;
        while (!condition())
        {
            if (Timing.Ms(t0, Timing.Now) > ms) return false;
            await Task.Delay(25);
        }
        return true;
    }

    private static async Task WarmupFailureAsync(AppHost host, HarnessResult r)
    {
        Require(host.WarmupFailures.SequenceEqual(["overlays"]), $"warm-up failures: [{string.Join(", ", host.WarmupFailures)}], expected the injected overlays step only");
        Require(await EventuallyAsync(() => host.Toasts.History.Contains("Fault test: startup toast"), 3000), "the startup toast queued before the failed warm-up was not shown");
        r["warmup_failure"] = "ok: overlays step failed, editor / toast steps ran, startup toast shown";
    }

    private static async Task UncaughtExceptionsAsync(AppHost host, HarnessResult r)
    {
        var before = host.UnhandledCounts;
        Dispatcher.UIThread.Post(() => throw new InjectedFaultException("injected: exception in a dispatcher callback"));
        Dispatcher.UIThread.Post(async () =>
        {
            await Task.Yield();
            throw new InjectedFaultException("injected: exception in an async void");
        });
        Require(await EventuallyAsync(() => host.UnhandledCounts.UiThread == before.UiThread + 2, 3000), $"UI-thread handler saw {host.UnhandledCounts.UiThread - before.UiThread} of 2 exceptions");
        Require(await EventuallyAsync(() =>
        {
            DropFaultedTask();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return host.UnhandledCounts.UnobservedTasks > before.UnobservedTasks;
        }, 5000), "unobserved task exception not reported");
        r["uncaught_exceptions"] = $"ok: UI thread +{host.UnhandledCounts.UiThread - before.UiThread}, unobserved tasks +{host.UnhandledCounts.UnobservedTasks - before.UnobservedTasks}, app running";
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void DropFaultedTask() => _ = Task.FromException(new InjectedFaultException("injected: unobserved task exception"));

    private static async Task CaptureFailureAsync(AppHost host, HarnessResult r)
    {
        var faulty = host.FaultyCapture ?? throw new HarnessException("no fault-injecting capture backend");
        faulty.FailNext = true;
        var result = await WithTimeout(host.StartCaptureAsync("faults: failing capture", automated: true), 10000, "the failing capture");
        Require(result.Status == PipelineStatus.Failed, $"failing capture ended {result.Status}, expected Failed");
        Require(!host.Overlays.IsActive && !host.Overlays.IsShownCloaked, "overlays left shown after a failed capture");
        Require(await EventuallyAsync(() => host.Toasts.ShownOrQueued("Capture failed"), 3000), "no error toast for the failed capture");
        // The next capture works.
        var cap = await BeginCaptureAsync(host, "faults: capture after a failure");
        var primary = MonitorLayout.Primary(cap.Session.Monitors);
        Require(OverlayOn(host, primary).HandleKey(Key.Escape, KeyModifiers.None), "Esc not handled");
        Require((await WithTimeout(cap.Run, 5000, "cancel")).Status == PipelineStatus.Cancelled, "capture after a failure did not run normally");
        r["capture_failure"] = "ok: Failed, error toast, overlays gone, next capture fine";
    }

    internal static async Task<(StartedCapture Cap, EditorWindow Editor)> OpenEditorAsync(AppHost host, string trigger)
    {
        var cap = await BeginCaptureAsync(host, trigger);
        var primary = MonitorLayout.Primary(cap.Session.Monitors);
        var rect = new PxRect(primary.Bounds.X + (primary.Bounds.Width - 480) / 2, primary.Bounds.Y + (primary.Bounds.Height - 300) / 2, 480, 300);
        await ConfirmAndWaitForEditorAsync(host, () => cap.Session.Confirm(rect), $"{trigger}: editor");
        return (cap, host.Editor.Open ?? throw new HarnessException("editor not open"));
    }

    private static async Task EncodeFailureAsync(AppHost host, HarnessResult r)
    {
        var (cap, editor) = await OpenEditorAsync(host, "faults: encode");
        var d = new EditorDriver(editor);
        d.Tool('R');
        d.Drag(40, 40, 200, 140);
        host.FaultyEncoder!.FailNext = true;
        var report = await WithTimeout(editor.ExecuteAsync(EditorCommand.Copy), 5000, "copy with a failing encode") ?? throw new HarnessException("no report");
        Require(report.For(OutputIds.Clipboard) is { Success: false }, "a failing encode did not fail the copy");
        Require(await EventuallyAsync(() => host.Toasts.ShownOrQueued("Could not copy"), 3000), "no error toast for the failed copy");
        var again = await WithTimeout(editor.ExecuteAsync(EditorCommand.Copy), 5000, "copy after the failure") ?? throw new HarnessException("no report");
        Require(again.For(OutputIds.Clipboard) is { Success: true }, "copy after a failed encode did not work");
        ToolbarChecks(host, editor, d, r);
        Require(editor.HandleKey(Key.Escape, KeyModifiers.None) && editor.IsConfirmShown, "Esc with edits should ask");
        editor.HandleKey(Key.Escape, KeyModifiers.None);
        Require((await WithTimeout(cap.Run, 5000, "editor close")).Status == PipelineStatus.EditorClosed, "editor did not close");
        r["encode_failure"] = "ok: failed report, error toast, next copy fine";
    }

    /// <summary>Accessibility and keyboard colour (V1.md 1.4), and the Done, Copy and Save tooltips following the output settings.</summary>
    private static void ToolbarChecks(AppHost host, EditorWindow editor, EditorDriver d, HarnessResult r)
    {
        var unnamed = editor.Toolbar.IconOnlyControls().Where(c => string.IsNullOrWhiteSpace(AutomationProperties.GetName(c))).ToList();
        Require(unnamed.Count == 0, $"{unnamed.Count} icon-only toolbar controls have no accessible name");
        Require(editor.HandleKey(Key.D3, KeyModifiers.Shift) && d.C.ColorKey == EditorPalette.Keys[2], $"Shift+3 picked {d.C.ColorKey}");
        Require(editor.HandleKey(Key.OemCloseBrackets, KeyModifiers.None) && d.C.ColorKey == EditorPalette.Keys[3], $"] picked {d.C.ColorKey}");
        Require(editor.HandleKey(Key.OemOpenBrackets, KeyModifiers.None) && d.C.ColorKey == EditorPalette.Keys[2], $"[ picked {d.C.ColorKey}");
        Require(editor.Toolbar.DoneTip == "copy and save, then close", $"Done tooltip: '{editor.Toolbar.DoneTip}'");
        host.UpdateSettings(s => s with { Output = s.Output with { SaveToFolder = false } }, "harness: save off");
        d.Tool('V');
        Require(editor.Toolbar.DoneTip == "copy to the clipboard, then close", $"Done tooltip with saving off: '{editor.Toolbar.DoneTip}'");
        host.UpdateSettings(s => s with { Output = s.Output with { SaveToFolder = true, CopyAlsoSaves = true, SaveAlsoCopies = true } }, "harness: save on, copy and save do both");
        d.Tool('R');
        Require(editor.Toolbar.CopyTip == "Copy to clipboard and save to folder" && editor.Toolbar.SaveTip == "Save to folder and copy to clipboard",
            $"tooltips with copy and save doing both: '{editor.Toolbar.CopyTip}', '{editor.Toolbar.SaveTip}'");
        host.UpdateSettings(s => s with { Output = s.Output with { CopyAlsoSaves = false, SaveAlsoCopies = false } }, "harness: copy and save on their own");
        d.Tool('V');
        d.Tool('R');
        Require(editor.Toolbar.CopyTip == "Copy to clipboard" && editor.Toolbar.SaveTip == "Save to folder", $"tooltips: '{editor.Toolbar.CopyTip}', '{editor.Toolbar.SaveTip}'");
        r["toolbar_accessibility"] = $"ok: {editor.Toolbar.IconOnlyControls().Count()} icon-only controls named; Shift+3, ], [ pick colours; Done, Copy and Save tooltips follow settings";
    }

    private static async Task CaptureWithEditsAsync(AppHost host, HarnessResult r)
    {
        // 1. With edits: the trigger asks; another key keeps editing; asked again, Esc discards without a capture.
        var (cap1, editor) = await OpenEditorAsync(host, "faults: edits 1");
        var d = new EditorDriver(editor);
        d.Tool('R');
        d.Drag(40, 40, 200, 140);
        var doc = d.Doc;
        var t1 = await WithTimeout(host.StartCaptureAsync("faults: trigger with edits", automated: true), 3000, "trigger with edits");
        Require(t1.Status == PipelineStatus.Busy && editor.IsConfirmForCapture && host.Editor.Open == editor && !host.Overlays.IsActive,
            $"trigger with edits: {t1.Status}, asking {editor.IsConfirmForCapture}, editor open {host.Editor.Open != null}, overlay {host.Overlays.IsActive}");
        Require(ReferenceEquals(d.Doc, doc), "the edits changed while asking");
        editor.HandleKey(Key.F2, KeyModifiers.None);
        Require(!editor.IsConfirmShown && host.Editor.Open == editor, "another key did not keep editing");
        await host.StartCaptureAsync("faults: trigger again after keep editing", automated: true);
        Require(editor.IsConfirmForCapture, "the trigger after keep editing did not ask again");
        Require(editor.HandleKey(Key.Escape, KeyModifiers.None), "Esc not handled while asking");
        Require((await WithTimeout(cap1.Run, 5000, "editor closed by Esc")).Status == PipelineStatus.EditorClosed, "Esc did not discard");
        await Task.Delay(100);
        Require(!host.Overlays.IsActive, "Esc while asking started a capture");

        // 2. With edits, a second trigger discards and the new capture starts.
        var (cap2, editor2) = await OpenEditorAsync(host, "faults: edits 2");
        d = new EditorDriver(editor2);
        d.Tool('E');
        d.Drag(40, 40, 200, 140);
        await host.StartCaptureAsync("faults: first trigger", automated: true);
        Require(editor2.IsConfirmForCapture, "first trigger did not ask");
        var next = await BeginCaptureAsync(host, "faults: second trigger");
        Require((await WithTimeout(cap2.Run, 5000, "old run")).Status == PipelineStatus.EditorClosed, "the second trigger did not discard the editor");
        Require(OverlayOn(host, MonitorLayout.Primary(next.Session.Monitors)).HandleKey(Key.Escape, KeyModifiers.None), "Esc");
        await WithTimeout(next.Run, 5000, "cancel");

        // 3. With edits, Discard (the banner's button) discards and starts the capture that asked.
        var (cap3, editor3) = await OpenEditorAsync(host, "faults: edits 3");
        d = new EditorDriver(editor3);
        d.Tool('R');
        d.Drag(40, 40, 200, 140);
        await host.StartCaptureAsync("faults: trigger before Discard", automated: true);
        Require(editor3.IsConfirmForCapture, "trigger did not ask");
        var sessionTcs = new TaskCompletionSource<OverlaySessionStarted>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSession(Overlay.OverlaySession s) => sessionTcs.TrySetResult(new OverlaySessionStarted(s));
        host.CaptureSource.SessionStarted += OnSession;
        try
        {
            editor3.Discard();
            var started = await WithTimeout(sessionTcs.Task, 5000, "capture after Discard");
            Require((await WithTimeout(cap3.Run, 5000, "old run")).Status == PipelineStatus.EditorClosed, "Discard did not close the editor");
            await EventuallyAsync(() => host.Overlays.IsActive, 3000);
            started.Session.Cancel();
        }
        finally
        {
            host.CaptureSource.SessionStarted -= OnSession;
        }
        await EventuallyAsync(() => !host.Pipeline.IsRunning, 5000);

        // 4. Without edits the trigger starts the capture at once (the editor closes).
        var (cap4, _) = await OpenEditorAsync(host, "faults: no edits");
        var plain = await BeginCaptureAsync(host, "faults: trigger without edits");
        Require((await WithTimeout(cap4.Run, 5000, "old run")).Status == PipelineStatus.EditorClosed, "the editor without edits was not closed");
        Require(OverlayOn(host, MonitorLayout.Primary(plain.Session.Monitors)).HandleKey(Key.Escape, KeyModifiers.None), "Esc");
        await WithTimeout(plain.Run, 5000, "cancel");
        r["capture_with_edits"] = "ok: asks inline, other key keeps editing, Esc discards without capture, second trigger and Discard capture, no edits captures at once";
    }

    private sealed record OverlaySessionStarted(Overlay.OverlaySession Session);

    private static async Task CancelBeforeCaptureStartsAsync(AppHost host, HarnessResult r)
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await WithTimeout(host.CaptureSource.CaptureAsync(new CaptureRequest("faults: cancelled at once", Timing.Now, Automated: true), cts.Token), 10000, "cancelled capture");
        Require(result == null, "a capture cancelled before it started returned a result");
        Require(!host.Overlays.IsActive && !host.Overlays.IsShownCloaked, "overlays left shown (cloaked) after a capture cancelled before it started");
        r["cancel_before_capture_starts"] = "ok: null, no overlay left shown";
    }

    private static async Task LayoutRefreshAsync(AppHost host, HarnessResult r)
    {
        int refreshes = host.LayoutRefreshes, rewarms = host.OverlayRewarms;
        host.ForgetMonitorLayoutForTest();
        // A WM_SETTINGCHANGE (work area) to our own hidden watcher window, as Windows broadcasts it (rule 3: ours
        // only). It cannot be posted (ERROR_MESSAGE_SYNC_ONLY); sent, on this (its own) thread, it is a direct call.
        OwnWindowMessages.Send(host.DisplayWatcherHwnd, OwnWindowMessages.WmSettingChange, OwnWindowMessages.SpiSetWorkArea, 0);
        Require(await EventuallyAsync(() => host.LayoutRefreshes == refreshes + 1, 3000), "the setting change did not re-read the monitor layout");
        Require(host.CurrentMonitors.SequenceEqual(Monitors.Enumerate()), "the re-read layout differs from the monitors");
        Require(await EventuallyAsync(() => host.OverlayRewarms == rewarms + 1, 5000), "the overlays were not re-warmed after the layout change");
        r["layout_refresh"] = $"ok: {host.CurrentMonitors.Count} monitors re-read after WM_SETTINGCHANGE, overlays re-warmed";
    }

    private static async Task SettingsAsync(AppHost host, HarnessResult r)
    {
        int before = host.Settings.Output.FolderTimeoutSeconds;
        host.UpdateSettings(s => s with { Output = s.Output with { FolderTimeoutSeconds = before + 7 } }, "harness: timeout");
        Require(host.Spool.Options.MoveTimeout == TimeSpan.FromSeconds(before + 7), $"spool timeout {host.Spool.Options.MoveTimeout}, settings {before + 7} s");
        host.UpdateSettings(s => s with { Output = s.Output with { FolderTimeoutSeconds = before } }, "harness: timeout back");

        int pid = await RunFlushingChildAsync(host, "quit-flush", "--selftest-quit-flush");
        r["settings"] = $"ok: move timeout reaches the spool at once; a change made just before Quit is on disk (child PID {pid})";
    }

    private static async Task SessionEndAsync(AppHost host, HarnessResult r)
    {
        foreach (var state in new[] { "parked", "overlay", "editor" })
            await RunFlushingChildAsync(host, $"session-end-{state}", "--selftest-session-end", state);
        r["session_end"] = "ok: parked windows, a capture overlay and an editor with edits all let Windows shut down; the app exits and its last setting is on disk";
    }

    /// <summary>A child with its own profile (inside ours) changes a setting with slow writes and ends at once: it must
    /// exit 0 with the setting on disk.</summary>
    private static async Task<int> RunFlushingChildAsync(AppHost host, string name, params string[] mode)
    {
        var childProfile = Path.Combine(host.Profile.IsolatedRoot!, name + "-child");
        Directory.CreateDirectory(childProfile);
        var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        foreach (var a in (string[])[.. mode, "--profile-dir", childProfile, "--exit-after", "30"]) psi.ArgumentList.Add(a);
        using var child = System.Diagnostics.Process.Start(psi) ?? throw new HarnessException($"could not start the {name} child");
        if (!await Task.Run(() => child.WaitForExit(40000)))
        {
            child.Kill(entireProcessTree: true);
            throw new HarnessException($"{name} child did not exit");
        }
        Require(child.ExitCode == Program.ExitOk, $"{name} child exited {child.ExitCode}");
        var path = Core.Profiles.ProfilePaths.Isolated(childProfile).SettingsFile;
        var loaded = new SettingsStore(path, Core.IO.PhysicalFileSystem.Instance, Core.Time.SystemClock.Instance).Load();
        Require(loaded.Settings.Output.NextCounter == QuitFlushCheck.Marker, $"{name}: the setting changed just before the end was lost: counter {loaded.Settings.Output.NextCounter}, expected {QuitFlushCheck.Marker} ({loaded.Status})");
        return child.Id;
    }

    /// <summary>
    /// docs/SETTINGS.md 9: a child started on a seeded settings.json gets its start-up toast. Corrupt: renamed, "Settings
    /// were reset", the next change is written. Newer (a version 3 file with a member whose type changed) and unreadable
    /// (held open here with no sharing while the child starts): "Settings will not be saved", the Status screen's
    /// attention, and the file is left exactly as it was.
    /// </summary>
    private static async Task SettingsStartupAsync(AppHost host, HarnessResult r)
    {
        var cases = new (string Name, string Seed, string Status)[]
        {
            ("corrupt", """{ "version": 2, "general": """, nameof(SettingsLoadStatus.Corrupt)),
            ("newer", """{ "version": 3, "output": { "folderTimeoutSeconds": 2.5, "copyToClipboard": false }, "general": { "theme": "Light" } }""", "Newer"),
            ("unreadable", """{ "version": 2, "general": { "theme": "Light" } }""", nameof(SettingsLoadStatus.Unreadable)),
        };
        var lines = new List<string>();
        foreach (var c in cases)
        {
            var childProfile = Path.Combine(host.Profile.IsolatedRoot!, "settings-startup-" + c.Name);
            var settingsFile = Core.Profiles.ProfilePaths.Isolated(childProfile).SettingsFile;
            Directory.CreateDirectory(Path.GetDirectoryName(settingsFile)!);
            File.WriteAllText(settingsFile, c.Seed);
            var resultFile = Path.Combine(childProfile, "result.json");
            // Unreadable: no sharing at all while the child starts (it retries for about a second, then gives up).
            var hold = c.Name == "unreadable" ? new FileStream(settingsFile, FileMode.Open, FileAccess.Read, FileShare.None) : null;
            int code;
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
                foreach (var a in new[] { "--selftest-settings-startup", "--profile-dir", childProfile, "--child-result", resultFile, "--exit-after", "30" }) psi.ArgumentList.Add(a);
                using var child = System.Diagnostics.Process.Start(psi) ?? throw new HarnessException($"could not start the settings-startup child ({c.Name})");
                if (!await Task.Run(() => child.WaitForExit(40000)))
                {
                    child.Kill(entireProcessTree: true);
                    throw new HarnessException($"settings-startup child ({c.Name}) did not exit");
                }
                code = child.ExitCode;
            }
            finally
            {
                hold?.Dispose();
            }
            var result = File.Exists(resultFile) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(resultFile)) : null;
            Require(code == Program.ExitOk, $"settings-startup child ({c.Name}) exited {code}: {result?["error"]}");
            Require(result?["status"]?.GetValue<string>() == c.Status, $"settings-startup child ({c.Name}): status {result?["status"]}, expected {c.Status}");
            var dir = Path.GetDirectoryName(settingsFile)!;
            if (c.Name == "corrupt")
            {
                var bad = Directory.GetFiles(dir, "settings.json.bad-*");
                Require(bad.Length == 1 && File.ReadAllText(bad[0]) == c.Seed, $"corrupt: {bad.Length} quarantined files");
                var saved = new SettingsStore(settingsFile, Core.IO.PhysicalFileSystem.Instance, Core.Time.SystemClock.Instance).Load();
                Require(saved.Settings.Output.NextCounter == SettingsStartupCheck.Marker, $"corrupt: the change after the reset was not written ({saved.Status}, counter {saved.Settings.Output.NextCounter})");
            }
            else
            {
                Require(File.ReadAllText(settingsFile) == c.Seed, $"{c.Name}: settings.json was changed");
                Require(Directory.GetFiles(dir).Length == 1, $"{c.Name}: other files next to settings.json: {string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName))}");
            }
            lines.Add($"{c.Name}: '{result?["toast"]}'");
        }
        r["settings_startup"] = "ok: " + string.Join("; ", lines) + "; corrupt renamed and the next change written, newer and unreadable left untouched";
    }
}

/// <summary>
/// --selftest-settings-startup (child of --selftest-faults), on a settings.json the parent seeded: the start-up toast
/// that fits the load (docs/SETTINGS.md 3.1, 9), saving off and the Status screen's attention exactly when the file must
/// not be written, then the toast cleared (through its own dismiss) before anything else, then a change and no further
/// toast. Writes what it found to --child-result.
/// </summary>
internal static class SettingsStartupCheck
{
    public const int Marker = 4343;

    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        int exit = Program.ExitFailure;
        try
        {
            var load = host.SettingsLoad ?? throw new HarnessException("no settings load result");
            string status = load.IsFromNewerVersion ? "Newer" : load.Status.ToString();
            r["status"] = status;
            string toast = load.Status == SettingsLoadStatus.Corrupt ? AppHost.SettingsResetToast
                : load.IsFromNewerVersion || load.Status == SettingsLoadStatus.Unreadable ? AppHost.SettingsNotSavedToast
                : throw new HarnessException($"the seeded file loaded as {status}: nothing to check");
            r["toast"] = toast;
            Require(await EventuallyAsync(() => host.Toasts.History.Contains(toast), 5000), $"no '{toast}' toast; shown: [{string.Join(", ", host.Toasts.History)}]");

            bool mustNotSave = load.Status != SettingsLoadStatus.Corrupt;
            var reason = host.SettingsService.SavingDisabledReason;
            Require((reason != null) == mustNotSave, $"saving off: {reason ?? "no"}, expected {(mustNotSave ? "off" : "on")}");
            var attention = host.Attention.Get(Shell.StatusScreen.SettingsAttentionKey);
            Require(attention.Level == (mustNotSave ? Shell.AttentionLevel.Warning : Shell.AttentionLevel.None), $"status attention {attention}");

            // The start-up toast is cleared before any other toast is expected.
            host.Toasts.Window.Dismiss("harness: start-up toast seen");
            Require(await EventuallyAsync(() => host.Toasts.Window.Current == null, 3000), "the start-up toast did not clear");
            int shown = host.Toasts.History.Count;
            host.UpdateSettings(s => s with { Output = s.Output with { NextCounter = Marker } }, "settings-startup: counter", ChangeOrigin.Harness);
            Require(await host.SettingsService.FlushAsync(TimeSpan.FromSeconds(5)), $"flush failed: {host.SettingsService.LastSaveError}");
            await Task.Delay(300);
            Require(host.Toasts.History.Count == shown, $"another toast after the change: [{string.Join(", ", host.Toasts.History.Skip(shown))}]");
            r["ok"] = true;
            exit = Program.ExitOk;
            Log.Info("SETTINGS STARTUP CHECK PASSED");
        }
        catch (Exception ex)
        {
            r["ok"] = false;
            r["error"] = ex.ToString();
            Log.Error("SETTINGS STARTUP CHECK FAILED", ex);
        }
        r.WriteTo(host.Options.ChildResult);
        host.Quit(exit);
    }

    private static async Task<bool> EventuallyAsync(Func<bool> condition, int ms)
    {
        long t0 = Timing.Now;
        while (!condition())
        {
            if (Timing.Ms(t0, Timing.Now) > ms) return false;
            await Task.Delay(25);
        }
        return true;
    }
}

/// <summary>--selftest-quit-flush (child of --selftest-faults): a settings change with a slow write, then Quit at once.</summary>
internal static class QuitFlushCheck
{
    public const int Marker = 4242;

    public static void Run(AppHost host)
    {
        ChangeSettingSlowly(host);
        host.Quit(Program.ExitOk);
    }

    public static void ChangeSettingSlowly(AppHost host)
    {
        host.InjectedSettingsWriteDelay = TimeSpan.FromMilliseconds(600);
        host.UpdateSettings(s => s with { Output = s.Output with { NextCounter = Marker } }, "quit-flush: counter");
    }
}

/// <summary>
/// --selftest-session-end (child of --selftest-faults): what Windows does at shutdown, to this process's own windows
/// only. Every top-level window is sent WM_QUERYENDSESSION and must agree, and the app must then exit by itself
/// (otherwise --exit-after ends the run as a failure).
/// </summary>
internal static class SessionEndCheck
{
    public static async Task RunAsync(AppHost host, string state)
    {
        try
        {
            if (state == "overlay")
            {
                await BeginCaptureAsync(host, "session end: overlay");
            }
            else if (state == "editor")
            {
                var (_, editor) = await FaultSelfTest.OpenEditorAsync(host, "session end: editor");
                var d = new EditorDriver(editor);
                d.Tool('R');
                d.Drag(40, 40, 200, 140);
            }
            QuitFlushCheck.ChangeSettingSlowly(host);
            var windows = OwnWindowMessages.TopLevelOfThisThread();
            int asked = 0, refused = 0;
            foreach (var hwnd in windows)
            {
                if (!OwnWindowMessages.IsOwn(hwnd)) continue; // closed by an earlier window's answer
                asked++;
                if (OwnWindowMessages.Send(hwnd, OwnWindowMessages.WmQueryEndSession, 0, 0) == 0) refused++;
            }
            Log.Info($"session end ({state}): {windows.Count} top-level windows, {asked} asked, {refused} refused");
            Require(asked > 0 && refused == 0, $"{refused} of {asked} windows refused to let Windows shut down");
        }
        catch (Exception ex)
        {
            Log.Error("SESSION END CHECK FAILED", ex);
            Program.ExitCode = Program.ExitFailure;
            host.Quit(Program.ExitFailure);
        }
    }
}
