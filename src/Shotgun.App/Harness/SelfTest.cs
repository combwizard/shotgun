using Avalonia.Input;
using Shotgun.App.Editor;
using Shotgun.App.Output;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Pipeline;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;
using Shotgun.Rendering;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --selftest (phase 1): every step goes through the code paths the UI uses, driven in-process (no OS input).
/// <list type="number">
/// <item>Checked RegisterHotKey on a probe chord (success, then the duplicate is reported as a conflict).</item>
/// <item>Cycle 1 (measured): capture, 300 ms of simulated hovering (snap animation + magnifier every frame), arrow-key
/// nudges, select 800x500 at the primary's centre, editor opens 1:1, Copy (clipboard = PNG + CF_DIBV5, no HTML),
/// Save (file in the isolated profile), saved PNG == clipboard PNG == one encode, decoded PNG == frozen-frame crop
/// byte for byte, Esc closes.</item>
/// <item>Esc in the overlay cancels; right-click in the overlay cancels.</item>
/// <item>Enter confirms the hovered snap rect; Enter in the editor runs the pipeline (clipboard + folder) and closes.</item>
/// </list>
/// </summary>
internal static class SelfTest
{
    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        int exit = Program.ExitFailure;
        try
        {
            r["cold_start_to_tray_ms"] = Timing.SinceProcessStartMs(host.TrayRegisteredTimestamp);
            r["main_to_tray_ms"] = Timing.Ms(Timing.MainTimestamp, host.TrayRegisteredTimestamp);
            r["process_start_to_main_ms"] = Timing.PreMainMs;

            CheckHotkeyRegistration(host, r);
            await MainCycleAsync(host, r);

            double wait = host.Options.PostWaitSeconds;
            if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait));
            var (pb, pws) = ProcessMemory.Query();
            r["post_capture_wait_s"] = wait;
            r["post_capture_private_bytes_mb"] = pb / 1048576.0;
            r["post_capture_private_working_set_mb"] = pws / 1048576.0;
            Log.Info($"post-capture memory after {wait} s: private bytes {pb / 1048576.0:F1} MB, private working set {pws / 1048576.0:F1} MB");

            await OverlayEscCancelsAsync(host, r);
            await OverlayRightClickCancelsAsync(host, r);
            await EnterSnapThenDoneAsync(host, r);
            await SecondInstanceOpensSettingsAsync(host, r);

            r["ok"] = true;
            exit = Program.ExitOk;
            Log.Info("SELFTEST PASSED");
        }
        catch (Exception ex)
        {
            r["ok"] = false;
            r["error"] = ex.ToString();
            Log.Error("SELFTEST FAILED", ex);
        }
        r.WriteTo(host.Options.ChildResult);
        host.Quit(exit);
    }

    /// <summary>RegisterHotKey's result is always checked (V1.md 1.2): a probe chord succeeds, its duplicate fails with 1409.</summary>
    private static void CheckHotkeyRegistration(AppHost host, HarnessResult r)
    {
        var probe = new HotkeyChord(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x87); // Ctrl+Alt+Shift+F24
        var first = host.Hotkeys.Register(AppHost.ProbeHotkeyId, probe);
        var second = host.Hotkeys.Register(AppHost.ProbeHotkeyId2, probe);
        host.Hotkeys.Unregister(AppHost.ProbeHotkeyId);
        host.Hotkeys.Unregister(AppHost.ProbeHotkeyId2);
        r["hotkey_probe"] = $"{first.Describe()} / duplicate: {second.Describe()}";
        Require(first.Success, $"probe hotkey registration failed: {first.Describe()}");
        Require(!second.Success && second.IsConflict, $"duplicate registration was not reported as a conflict: {second.Describe()} (error {second.Win32Error})");

        // Informational: is the default chord free on this machine right now? (held for microseconds)
        var def = host.Hotkeys.Register(AppHost.ProbeHotkeyId, HotkeyChord.Default);
        host.Hotkeys.Unregister(AppHost.ProbeHotkeyId);
        r["default_hotkey"] = def.Describe();
        Log.Info($"selftest hotkey checks: {first.Describe()}; duplicate -> {second.Win32Error}; default: {def.Describe()}");
    }

    private static async Task MainCycleAsync(AppHost host, HarnessResult r)
    {
        var cap = await BeginCaptureAsync(host, "selftest");
        var session = cap.Session;
        r["hotkey_to_overlay_ms"] = cap.OverlayVisibleMs;
        r["hotkey_to_overlay_rendered_ms"] = cap.OverlayRenderedMs;
        r["monitors"] = session.Monitors.Count;
        r["snap_windows"] = session.Windows.Count;
        r["capture_backend"] = session.Frame.Backend;
        var primary = MonitorLayout.Primary(session.Monitors);

        // ---- the frozen frame holds the desktop, not our (cloaked, black) overlay windows: real content has many colours
        var colours = new HashSet<uint>();
        for (int y = primary.Bounds.Y + 8; y < primary.Bounds.Bottom; y += primary.Bounds.Height / 48)
        {
            for (int x = primary.Bounds.X + 8; x < primary.Bounds.Right; x += primary.Bounds.Width / 64) colours.Add(session.Frame.PixelAt(x, y));
        }
        r["frozen_frame_distinct_colours"] = colours.Count;
        Require(colours.Count >= 8, $"the frozen frame looks blank ({colours.Count} distinct colours on the primary): overlay windows leaked into the capture?");

        // ---- 300 ms of simulated hovering across the primary: snap animation + magnifier every frame
        var ov = host.Overlays;
        ov.FrameTimestampsMs.Clear();
        ov.RenderCpuMs.Clear();
        ov.CollectFrameStats = true;
        long hoverStart = Timing.Now;
        PxPoint HoverPoint(double tMs)
        {
            double u = Math.Clamp(tMs / 300.0, 0, 1);
            return new PxPoint(primary.Bounds.X + (int)(primary.Bounds.Width * (0.15 + 0.7 * u)),
                               primary.Bounds.Y + (int)(primary.Bounds.Height * (0.35 + 0.3 * Math.Sin(u * Math.PI))));
        }
        ov.FrameCallback = _ =>
        {
            session.PointerMoved(HoverPoint(Timing.Ms(hoverStart, Timing.Now)));
            ov.RequestFrame();
        };
        session.PointerMoved(HoverPoint(0));
        ov.RequestFrame();
        await Task.Delay(300);
        ov.FrameCallback = null;
        ov.CollectFrameStats = false;
        var intervals = ov.FrameTimestampsMs.Zip(ov.FrameTimestampsMs.Skip(1), (a, b) => b - a).Where(d => d > 0).ToList();
        r["overlay_frames"] = ov.FrameTimestampsMs.Count;
        r["overlay_frame_interval_ms_median"] = Median(intervals);
        r["overlay_frame_interval_ms_max"] = intervals.Count > 0 ? intervals.Max() : null;
        r["overlay_render_cpu_ms_median"] = Median(ov.RenderCpuMs);
        Log.Info($"overlay frame stats: {ov.FrameTimestampsMs.Count} frames in 300 ms, interval median {Median(intervals):F2} ms, max {(intervals.Count > 0 ? intervals.Max() : 0):F2} ms; intervals: {string.Join(" ", intervals.Select(d => d.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)))}");

        // ---- arrow-key nudging (virtual cursor: automated sessions never move the real cursor)
        var window = OverlayOn(host, primary);
        var p0 = primary.Bounds.Center.Offset(-primary.Bounds.Width / 4, -primary.Bounds.Height / 4);
        session.PointerMoved(p0);
        window.HandleKey(Key.Right, KeyModifiers.None);
        window.HandleKey(Key.Down, KeyModifiers.Shift);
        Require(session.Cursor == p0.Offset(1, 10), $"nudge: cursor {session.Cursor}, expected {p0.Offset(1, 10)}");
        window.HandleKey(Key.Left, KeyModifiers.Shift);
        window.HandleKey(Key.Up, KeyModifiers.None);
        Require(session.Cursor == p0.Offset(-9, 9), $"nudge: cursor {session.Cursor}, expected {p0.Offset(-9, 9)}");
        r["nudge"] = "ok (Right, Shift+Down, Shift+Left, Up)";

        // ---- select 800x500 at the primary's centre
        var rect = new PxRect(primary.Bounds.X + (primary.Bounds.Width - 800) / 2, primary.Bounds.Y + (primary.Bounds.Height - 500) / 2, 800, 500);
        using var expected = session.Frame.CopyRegion(rect); // the frozen frame's crop, before it is released
        var (edRendered, edVisible) = await ConfirmAndWaitForEditorAsync(host, () => session.Confirm(rect), "editor presented");
        r["confirm_to_editor_ms"] = edVisible;
        r["confirm_to_editor_rendered_ms"] = edRendered;

        var editor = host.Editor.Open ?? throw new HarnessException("editor not open");
        var editorSession = editor.Session ?? throw new HarnessException("no editor session");
        var client = Dwm.GetClientScreenRect(editor.Hwnd);
        Require(editor.View.IsOneToOne && client.Size == rect.Size, $"editor not 1:1: client {client}, view {editor.View.ViewRect}, k {editor.View.DevicePixelsPerImagePixel}");
        r["editor_client"] = client.ToString();

        // ---- Copy
        var copy = await WithTimeout(editor.ExecuteAsync(EditorCommand.Copy), 5000, "copy") ?? throw new HarnessException("copy returned no report");
        Require(copy.For(OutputIds.Clipboard) is { Success: true }, "copy failed: " + copy.For(OutputIds.Clipboard)?.Error);
        var formats = ClipboardReader.ListFormats(host.MessageHwnd);
        r["clipboard_formats"] = formats;
        Log.Info("clipboard formats now: " + string.Join(", ", formats));
        Require(formats.Contains("PNG") && formats.Contains("CF_DIBV5"), "clipboard is missing PNG or CF_DIBV5");
        Require(!formats.Contains("HTML Format"), "clipboard unexpectedly has HTML");
        var clipPng = ClipboardReader.GetPng(host.MessageHwnd) ?? throw new HarnessException("no PNG on the clipboard");
        var dib = ClipboardReader.GetDibV5(host.MessageHwnd) ?? throw new HarnessException("no CF_DIBV5 on the clipboard");
        int dibW = BitConverter.ToInt32(dib, 4), dibH = BitConverter.ToInt32(dib, 8);
        Require(dibW == rect.Width && dibH == rect.Height, $"CF_DIBV5 is {dibW}x{dibH}, expected {rect.Size}");

        // ---- Save
        var save = await WithTimeout(editor.ExecuteAsync(EditorCommand.Save), 15000, "save") ?? throw new HarnessException("save returned no report");
        var saved = save.For(OutputIds.Folder);
        Require(saved is { Success: true, Location: not null }, "save failed: " + saved?.Error);
        var path = saved!.Location!;
        RequireInsideProfile(host, path);
        var fileBytes = await File.ReadAllBytesAsync(path);
        r["saved_path"] = path;
        r["saved_bytes"] = fileBytes.Length;
        Require(fileBytes.AsSpan().SequenceEqual(clipPng), "saved PNG bytes differ from the clipboard PNG bytes");
        Require(editorSession.EncodeCount == 1, $"image was encoded {editorSession.EncodeCount} times (expected once)");
        using (var decoded = PngDecoder.Decode(fileBytes))
        {
            Require(decoded.Size == rect.Size, $"saved PNG is {decoded.Size}, expected {rect.Size}");
            long diff = decoded.CountDifferentPixels(expected);
            r["saved_png_differing_pixels"] = diff;
            Require(diff == 0 && decoded.ContentEquals(expected), $"saved PNG differs from the frozen-frame crop in {diff} pixels");
        }
        Log.Info($"selftest: saved PNG == clipboard PNG == frozen-frame crop ({rect.Size}, {fileBytes.Length} bytes)");

        // ---- Esc closes the editor without output
        Require(editor.HandleKey(Key.Escape, KeyModifiers.None), "Esc not handled by the editor");
        var result = await WithTimeout(cap.Run, 5000, "pipeline end after Esc");
        Require(result.Status == PipelineStatus.EditorClosed, $"pipeline ended {result.Status}, expected EditorClosed");
        r["cycle1"] = "ok";
    }

    private static async Task OverlayEscCancelsAsync(AppHost host, HarnessResult r)
    {
        var cap = await BeginCaptureAsync(host, "selftest esc");
        var primary = MonitorLayout.Primary(cap.Session.Monitors);
        Require(OverlayOn(host, primary).HandleKey(Key.Escape, KeyModifiers.None), "Esc not handled by the overlay");
        var result = await WithTimeout(cap.Run, 5000, "pipeline end after overlay Esc");
        Require(result.Status == PipelineStatus.Cancelled, $"overlay Esc: pipeline ended {result.Status}");
        r["overlay_esc_cancels"] = "ok";
    }

    private static async Task OverlayRightClickCancelsAsync(AppHost host, HarnessResult r)
    {
        var cap = await BeginCaptureAsync(host, "selftest right-click");
        var primary = MonitorLayout.Primary(cap.Session.Monitors);
        OverlayOn(host, primary).Surface.HandleButtonPressed(MouseButton.Right, primary.Bounds.Center);
        var result = await WithTimeout(cap.Run, 5000, "pipeline end after right-click");
        Require(result.Status == PipelineStatus.Cancelled, $"right-click: pipeline ended {result.Status}");
        r["overlay_right_click_cancels"] = "ok";
    }

    private static async Task EnterSnapThenDoneAsync(AppHost host, HarnessResult r)
    {
        var cap = await BeginCaptureAsync(host, "selftest enter-snap");
        var session = cap.Session;
        var primary = MonitorLayout.Primary(session.Monitors);
        session.PointerMoved(primary.Bounds.Center);
        var target = session.SnapTarget ?? throw new HarnessException("no snap target at the primary's centre");
        var rect = target.Intersect(session.Frame.Bounds);
        using var expected = session.Frame.CopyRegion(rect);
        await ConfirmAndWaitForEditorAsync(host, () => OverlayOn(host, primary).HandleKey(Key.Enter, KeyModifiers.None), "editor after Enter");
        var editor = host.Editor.Open ?? throw new HarnessException("editor not open after Enter");
        Require(editor.Session?.ImageSize == rect.Size, $"Enter confirmed {editor.Session?.ImageSize}, snap target was {rect.Size}");
        r["enter_snap_rect"] = $"{rect} ({(session.SnapWindow == null ? "monitor" : "window")}, editor 1:1={editor.View.IsOneToOne})";

        // Enter in the editor = Done: the pipeline delivers to every enabled destination and the editor closes.
        Require(editor.HandleKey(Key.Enter, KeyModifiers.None), "Enter not handled by the editor");
        var result = await WithTimeout(cap.Run, 15000, "pipeline end after Done");
        Require(result.Status == PipelineStatus.Delivered && result.Report != null, $"Done: pipeline ended {result.Status}");
        var order = string.Join(",", result.Report!.Results.Select(x => x.DestinationId));
        Require(order == $"{OutputIds.Clipboard},{OutputIds.Folder}" && result.Report.AllSucceeded, $"Done delivered [{order}], all ok {result.Report.AllSucceeded}");
        var path = result.Report.For(OutputIds.Folder)!.Location!;
        RequireInsideProfile(host, path);
        using (var decoded = PngDecoder.Decode(await File.ReadAllBytesAsync(path)))
        {
            Require(decoded.ContentEquals(expected), $"Done: saved PNG ({decoded.Size}) differs from the snapped region ({rect.Size})");
        }
        Require(host.Editor.Open == null, "editor still open after Done");
        r["enter_snap_done"] = $"ok: {order}";
    }

    /// <summary>
    /// V1.md 1.1: a second launch (same profile scope) signals this instance to open Settings and exits. The second
    /// process is started by us, with the same isolated profile, and is only waited on (never killed unless it hangs).
    /// </summary>
    private static async Task SecondInstanceOpensSettingsAsync(AppHost host, HarnessResult r)
    {
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSettings() => opened.TrySetResult();
        host.SettingsShown += OnSettings;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            foreach (var a in new[] { "--profile-dir", host.Profile.IsolatedRoot!, "--exit-after", "10" }) psi.ArgumentList.Add(a);
            using var second = System.Diagnostics.Process.Start(psi) ?? throw new HarnessException("could not start the second instance");
            if (!await Task.Run(() => second.WaitForExit(10000)))
            {
                second.Kill(entireProcessTree: true);
                throw new HarnessException("second instance did not exit within 10 s");
            }
            Require(second.ExitCode == Program.ExitOk, $"second instance exited with {second.ExitCode}");
            await WithTimeout(opened.Task, 5000, "Settings opened by the second launch");
            r["second_instance"] = $"ok: PID {second.Id} exited 0, Settings opened here";
        }
        finally
        {
            host.SettingsShown -= OnSettings;
            host.CloseSettings();
        }
    }
}

/// <summary>--idle-measure N (a --measure child): sit in the tray for N seconds, report memory, exit.</summary>
internal static class IdleMeasure
{
    public static async Task RunAsync(AppHost host, double seconds)
    {
        Log.Info($"idle measurement: sitting in the tray for {seconds} s");
        for (int i = 0; i < (int)seconds / 10; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            AppHost.LogMemory($"idle +{(i + 1) * 10} s");
        }
        await Task.Delay(TimeSpan.FromSeconds(seconds % 10));
        var (pb, pws) = ProcessMemory.Query();
        Log.Info($"idle memory after {seconds} s: private bytes {pb / 1048576.0:F1} MB, private working set {pws / 1048576.0:F1} MB");
        var r = new HarnessResult
        {
            ["ok"] = true,
            ["idle_seconds"] = seconds,
            ["idle_private_bytes_mb"] = pb / 1048576.0,
            ["idle_private_working_set_mb"] = pws / 1048576.0,
            ["cold_start_to_tray_ms"] = Timing.SinceProcessStartMs(host.TrayRegisteredTimestamp),
        };
        r.WriteTo(host.Options.ChildResult);
        host.Quit(Program.ExitOk);
    }
}
