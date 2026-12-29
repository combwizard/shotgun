using Avalonia.Input;
using Shotgun.App.Editor;
using Shotgun.App.Output;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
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
/// nudges, typed size 80x50 then Esc, pick-time zoom 4× unproject and drag, select 800x500 at the primary's centre,
/// editor opens 1:1, Copy (clipboard = PNG + CF_DIBV5, no HTML), Save (file in the isolated profile), saved PNG ==
/// clipboard PNG == one encode, decoded PNG == frozen-frame crop byte for byte, Esc closes.</item>
/// <item>Esc in the overlay cancels; right-click in the overlay cancels.</item>
/// <item>Enter confirms the hovered snap rect; Enter in the editor runs the pipeline (clipboard + folder) and closes.</item>
/// <item>Phase 2, inside cycle 1: one of every annotation tool through the editor's own handlers (Shift constraints,
/// steps, text with Shift+Enter, IME composition, pixelate), select + Delete with step renumbering, Ctrl+Z / Ctrl+Y /
/// Ctrl+Shift+Z, move, resize, restyle, double-click text edit, crop, zoom keys; the canvas equals a full render;
/// Copy + Save of the annotated image (one encode, same bytes, decoded == the canvas crop); the picked style is
/// persisted; Esc asks inline once and the second Esc closes.</item>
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

            lock (HdrToneMapMs)
            {
                // Every real capture of this run, not only the first: the tiering slowdown of issue #32 hit the later ones.
                if (HdrToneMapMs.Count > 0)
                {
                    r["hdr_tone_map_ms_max"] = HdrToneMapMs.Max();
                    r["hdr_tone_map_ms_values"] = new System.Text.Json.Nodes.JsonArray(HdrToneMapMs.Select(v => (System.Text.Json.Nodes.JsonNode?)Math.Round(v, 2)).ToArray());
                }
            }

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
        r["capture_ms"] = session.Frame.DurationMs;
        r["capture_outputs"] = session.Frame.Outputs.Select(o => $"{o.Method}{(o.Method != o.Planned ? $" (planned {o.Planned}: {o.FallbackReason})" : "")} {o.Ms:F1} ms{(o.Hdr ? " HDR" : "")}").ToList();
        // The measured capture fell back when any output was not read the way it was planned (DXGI on a still desktop:
        // docs/ARCHITECTURE.md, Known gaps); --measure's report-only auto pass counts these.
        var fellBack = session.Frame.Outputs.Where(o => o.Method != o.Planned).ToList();
        r["capture_fell_back"] = fellBack.Count > 0;
        // The reason without its per-capture timings ("...within its 100 ms budget: 110.9 ms elapsed, ..."), so a report
        // can count the distinct ones.
        r["capture_fallback_reasons"] = fellBack.Select(o => $"{o.Planned} -> {o.Method}: {o.FallbackReason?.Split(": ")[0]}").ToList();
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

        // ---- typed size: 80x50 follows the cursor; Esc clears back to snap
        var sizeAt = session.Cursor;
        Require(window.HandleTextInput("80x50"), "typed size 80x50 was not accepted");
        Require(session.HasFixedSize, "typed 80x50 did not enter fixed-size mode");
        Require(session.Highlight is { Width: 80, Height: 50 } hl80
            && hl80.X == sizeAt.X && hl80.Y == sizeAt.Y,
            $"typed size highlight {session.Highlight}, expected 80x50 at {sizeAt}");
        window.HandleKey(Key.Escape, KeyModifiers.None);
        Require(!session.HasFixedSize && session.SizeInput.IsEmpty && !session.IsFinished,
            "Esc should clear typed size without cancelling the capture");
        r["typed_size"] = "ok (80x50 then Esc)";

        // ---- pick-time zoom: 4× maps 4 screen px to 1 image px; a drag still yields image-pixel rects
        session.PointerMoved(p0);
        Require(session.SetZoom(4), "SetZoom(4) did nothing");
        Require(session.Zoom.Factor == 4 && !session.Zoom.IsIdentity, $"zoom after SetZoom(4): {session.Zoom.Factor}");
        var beforeZoom = session.Cursor; // anchor under the pointer
        // Drive through Unproject the way the surface does for a 4-device-pixel screen move:
        var screen = session.Zoom.Project(beforeZoom).Offset(4, 0);
        session.PointerMoved(session.Zoom.Unproject(screen));
        Require(session.Cursor == beforeZoom.Offset(1, 0),
            $"zoom 4×: 4 screen px should move 1 image px; cursor {session.Cursor}, expected {beforeZoom.Offset(1, 0)}");
        var zoomDrag0 = session.Cursor;
        session.PointerPressed(zoomDrag0);
        session.PointerMoved(zoomDrag0.Offset(10, 8));
        Require(session.IsDragging && session.DragRect.Width == 11 && session.DragRect.Height == 9,
            $"zoom drag rect {session.DragRect}, expected 11x9 from {zoomDrag0}");
        session.HandleEscapeClear(); // cancel the drag without finishing
        session.ResetZoom();
        Require(session.Zoom.IsIdentity, "ResetZoom left zoom active");
        r["pick_zoom"] = "ok (4× unproject + drag in image px)";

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

        // ---- Copy also saves, Save also copies: each command delivers to both, and to its own only when they are off
        Require(copy.Results.Count == 1 && save.Results.Count == 1, $"copy delivered {copy.Results.Count}, save {save.Results.Count}; expected 1 each");
        host.UpdateSettings(s => s with { Output = s.Output with { CopyAlsoSaves = true, SaveAlsoCopies = true } }, "selftest: copy and save do both");
        foreach (var command in new[] { EditorCommand.Copy, EditorCommand.Save })
        {
            var both = await WithTimeout(editor.ExecuteAsync(command), 15000, $"{command} doing both") ?? throw new HarnessException($"{command} returned no report");
            var file = both.For(OutputIds.Folder);
            Require(both.Results.Count == 2 && both.For(OutputIds.Clipboard) is { Success: true } && file is { Success: true, Location: not null }, $"{command} doing both: {EditorOutputs.Note(both)}");
            RequireInsideProfile(host, file!.Location!);
            Require(file.Location != path && (await File.ReadAllBytesAsync(file.Location!)).AsSpan().SequenceEqual(fileBytes), $"{command} doing both saved other bytes, or over the first file");
        }
        host.UpdateSettings(s => s with { Output = s.Output with { CopyAlsoSaves = false, SaveAlsoCopies = false } }, "selftest: copy and save on their own");
        r["copy_and_save_do_both"] = "ok";

        // ---- phase 2: one of every tool, undo / redo, restyle, move, resize, text edit, crop, zoom, copy + save
        await AnnotationTourAsync(host, r, editor, rect);

        // ---- Esc with edits asks once, inline; the second Esc closes without output
        Require(editor.HandleKey(Key.Escape, KeyModifiers.None), "Esc not handled by the editor");
        Require(editor.IsConfirmShown && host.Editor.Open != null, "Esc with annotations should ask inline first, not close");
        Require(editor.HandleKey(Key.Escape, KeyModifiers.None), "second Esc not handled");
        var result = await WithTimeout(cap.Run, 5000, "pipeline end after Esc");
        Require(result.Status == PipelineStatus.EditorClosed, $"pipeline ended {result.Status}, expected EditorClosed");
        r["esc_asks_then_closes"] = "ok";
        r["cycle1"] = "ok";
    }

    /// <summary>
    /// Every annotation tool through the editor's own handlers, then the editing operations, then Copy and Save of the
    /// annotated image: saved PNG bytes == clipboard PNG bytes, decoded == the canvas crop (what the editor shows).
    /// </summary>
    private static async Task AnnotationTourAsync(AppHost host, HarnessResult r, EditorWindow editor, PxRect rect)
    {
        var d = new EditorDriver(editor);
        var s = d.C.Session;
        int encodesBefore = s.EncodeCount;
        long t0 = Timing.Now;
        var kinds = d.DrawEverything();
        r["tools_drawn"] = string.Join(", ", kinds.Select(k => $"{k.Key} x{k.Value}"));
        Require(kinds["step"] == 3, $"expected 3 steps, got {kinds["step"]}");
        Require(d.CanvasDifferenceFromFullRender() == 0, "canvas != full render after drawing (incremental rendering not exact)");
        Log.Info($"selftest: drew one of every annotation type in {Timing.Ms(t0, Timing.Now):F0} ms");

        // Shift constraints held.
        var circle = d.Doc.Annotations.OfType<EllipseAnnotation>().Single();
        Require(circle.Rect.Width == circle.Rect.Height, $"Shift+ellipse is not a circle: {circle.Rect}");
        var line = d.Doc.Annotations.OfType<LineAnnotation>().Single();
        var dl = line.Tip - line.Tail;
        Require(Math.Abs(Math.Abs(dl.X) - Math.Abs(dl.Y)) < 1e-6 || Math.Abs(dl.X) < 1e-6 || Math.Abs(dl.Y) < 1e-6, $"Shift+line not on 45 degrees: {line.Tail} -> {line.Tip}");

        // Select a step and delete it: the remaining steps renumber 1, 2.
        var firstStep = d.Doc.Annotations.OfType<StepAnnotation>().First();
        d.Tool('V');
        d.Click(firstStep.Center.X, firstStep.Center.Y);
        Require(d.C.Selection == firstStep.Id, "click on a step did not select it");
        Require(d.Key(Key.Delete), "Delete not handled");
        var numbers = StepNumbering.Compute(d.Doc.Annotations);
        Require(numbers.Count == 2 && numbers.Values.Order().SequenceEqual([1, 2]), "steps did not renumber after delete");

        // Undo / redo (Ctrl+Z, Ctrl+Y, Ctrl+Shift+Z).
        var afterDelete = d.Doc;
        Require(d.Key(Key.Z, KeyModifiers.Control) && d.Doc.Find(firstStep.Id) != null, "Ctrl+Z did not restore the step");
        Require(d.Key(Key.Y, KeyModifiers.Control) && ReferenceEquals(d.Doc, afterDelete), "Ctrl+Y did not redo the delete");
        d.Key(Key.Z, KeyModifiers.Control);
        Require(d.Key(Key.Z, KeyModifiers.Control | KeyModifiers.Shift) && ReferenceEquals(d.Doc, afterDelete), "Ctrl+Shift+Z did not redo");

        // Move the circle (selected on its outline: its inside is not a hit until it is selected), resize the
        // rectangle by its south-east handle, restyle it.
        d.Click(circle.Rect.Center.X, circle.Rect.Center.Y);
        Require(d.C.Selection != circle.Id, "a click inside an unselected circle selected it (outline shapes are hit on their outline)");
        d.Click(circle.Rect.X + 1, circle.Rect.Center.Y);
        Require(d.C.Selection == circle.Id, "click on the circle's outline did not select it");
        d.Drag(circle.Rect.Center.X, circle.Rect.Center.Y, circle.Rect.Center.X + 20, circle.Rect.Center.Y + 10);
        var moved = (EllipseAnnotation)d.Doc.Find(circle.Id)!;
        Require(moved.Rect == circle.Rect.Offset(20, 10), $"move: {moved.Rect}, expected {circle.Rect.Offset(20, 10)}");
        var rectA = d.Doc.Annotations.OfType<RectangleAnnotation>().Single();
        d.Click(rectA.Rect.X, rectA.Rect.Center.Y);
        Require(d.C.Selection == rectA.Id, "click on the rectangle's edge did not select it");
        d.Drag(rectA.Rect.Right, rectA.Rect.Bottom, rectA.Rect.Right + 30, rectA.Rect.Bottom + 15);
        var resized = (RectangleAnnotation)d.Doc.Find(rectA.Id)!;
        Require(resized.Rect == new RectD(rectA.Rect.X, rectA.Rect.Y, rectA.Rect.Width + 30, rectA.Rect.Height + 15), $"resize: {resized.Rect}");
        editor.PickColor("#16C60C");
        editor.PickStroke(Core.Settings.StrokeSize.Large);
        var restyled = d.Doc.Find(rectA.Id)!;
        Require(restyled.Style.Color == new Argb(0xFF16C60C) && restyled.Style.Size == Core.Settings.StrokeSize.Large, $"restyle: {restyled.Style}");

        // A gesture whose pointer capture is lost (another window took the mouse) is dropped, not left following the hover.
        var beforeLost = d.Doc;
        d.Tool('R');
        d.View.HandlePointer(PointerAction.Down, d.View.ViewFromImage(new PointD(rect.Width * 0.6, rect.Height * 0.6)), ToolModifiers.None);
        d.View.HandlePointer(PointerAction.Move, d.View.ViewFromImage(new PointD(rect.Width * 0.8, rect.Height * 0.8)), ToolModifiers.None);
        Require(d.C.IsDragging, "the rectangle drag did not start");
        Require(d.View.HandleCaptureLost(), "lost capture did not cancel the gesture");
        Require(!d.C.IsDragging && ReferenceEquals(d.Doc, beforeLost) && ReferenceEquals(d.C.Displayed, d.Doc), "lost capture left a gesture or a preview");
        d.Tool('V');

        // Double-click the text with Select to edit it.
        var text = d.Doc.Annotations.OfType<TextAnnotation>().Single();
        d.Click(text.Origin.X + 4, text.Origin.Y + 6);
        d.Click(text.Origin.X + 4, text.Origin.Y + 6, clicks: 2);
        Require(d.C.TextEdit != null, "double-click on text did not start editing");
        d.Key(Key.Down);
        d.Key(Key.End);
        d.Type("!");
        // IME: a composition is shown through the renderer, then committed as text.
        d.C.SetPreedit("にほん", 3);
        d.C.SetPreedit(null, null);
        d.Type("日本");
        d.Key(Key.Enter);
        var edited = (TextAnnotation)d.Doc.Find(text.Id)!;
        Require(edited.Text == text.Text + "!日本", $"text edit: '{edited.Text}'");

        // Crop (applied on export).
        d.Tool('C');
        var crop = new PxRect(10, 8, rect.Width - 30, rect.Height - 24);
        d.Drag(crop.X, crop.Y, crop.Right, crop.Bottom);
        Require(d.Doc.Crop == PxRect.FromEdges(crop.X, crop.Y, crop.Right + 1, crop.Bottom + 1) || d.Doc.Crop == crop, $"crop: {d.Doc.Crop}, dragged {crop}");
        d.Tool('V');
        d.C.ClearSelection();

        // Zoom: Ctrl+wheel step in, Ctrl+0 fit (1:1 here, the image fits), Ctrl+1 100 %.
        d.View.ZoomStep(1, d.View.ViewFromImage(new PointD(100, 100)));
        Require(d.View.DevicePixelsPerImagePixel > 1, "Ctrl+wheel zoom did not zoom in");
        Require(d.Key(Key.D0, KeyModifiers.Control) && d.View.IsOneToOne, "Ctrl+0 did not fit (1:1 for an image that fits)");
        d.View.ZoomStep(-1);
        Require(d.Key(Key.D1, KeyModifiers.Control) && d.View.IsOneToOne, "Ctrl+1 did not return to 100 %");
        Require(d.CanvasDifferenceFromFullRender() == 0, "canvas != full render after editing (incremental rendering not exact)");
        r["editing"] = $"ok: {d.Doc.Annotations.Count} annotations, undo depth {s.History.UndoDepth}, crop {d.Doc.Crop}";

        // Copy and Save the annotated image: one encode, same bytes, and exactly the canvas crop the editor shows.
        var copy = await WithTimeout(editor.ExecuteAsync(EditorCommand.Copy), 5000, "copy (annotated)") ?? throw new HarnessException("copy returned no report");
        Require(copy.For(OutputIds.Clipboard) is { Success: true }, "annotated copy failed");
        var clipPng = ClipboardReader.GetPng(host.MessageHwnd) ?? throw new HarnessException("no PNG on the clipboard");
        var save = await WithTimeout(editor.ExecuteAsync(EditorCommand.Save), 15000, "save (annotated)") ?? throw new HarnessException("save returned no report");
        var path = save.For(OutputIds.Folder)?.Location ?? throw new HarnessException("annotated save failed: " + save.For(OutputIds.Folder)?.Error);
        RequireInsideProfile(host, path);
        var fileBytes = await File.ReadAllBytesAsync(path);
        Require(fileBytes.AsSpan().SequenceEqual(clipPng), "annotated: saved PNG bytes differ from the clipboard PNG bytes");
        Require(s.EncodeCount == encodesBefore + 1, $"annotated image encoded {s.EncodeCount - encodesBefore} times (expected once)");
        using (var decoded = PngDecoder.Decode(fileBytes))
        using (var shown = s.Canvas.Copy(d.Doc.Crop))
        {
            Require(decoded.Size == d.Doc.Crop.Size, $"annotated PNG is {decoded.Size}, crop is {d.Doc.Crop.Size}");
            long diff = decoded.CountDifferentPixels(shown);
            r["annotated_png_vs_canvas_differing_pixels"] = diff;
            Require(diff == 0, $"annotated PNG differs from the editor canvas in {diff} pixels");
        }
        r["annotated_saved_bytes"] = fileBytes.Length;

        // The colour and stroke picked above are remembered (settings.json in the isolated profile).
        await WithTimeout(host.SettingsSaved, 5000, "settings write");
        var stored = host.SettingsStore.Load().Settings.Editor;
        Require(stored.DefaultColor == "#16C60C" && stored.DefaultStroke == Core.Settings.StrokeSize.Large, $"style not persisted: {stored.DefaultColor} {stored.DefaultStroke}");
        r["style_persisted"] = $"{stored.DefaultColor} {stored.DefaultStroke}";
        Log.Info($"selftest: annotated PNG ({d.Doc.Crop.Size}, {fileBytes.Length} bytes) == clipboard == canvas crop; style persisted");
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

        // Enter in the editor = Done: clipboard, then the folder through spool and move, then the toast (V1.md 1.5).
        // The UI thread is watched from Enter until the toast is on screen (gate: ui_thread_max_block_ms_during_output).
        var toastShown = new TaskCompletionSource<ToastContent>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnToast(Core.Output.OutputReport _, ToastContent t)
        {
            if (t.Kind != ToastKind.Progress) toastShown.TrySetResult(t);
        }
        int foregroundHits = 0;
        host.DeliveryToastShown += OnToast;
        try
        {
            using var hb = new UiHeartbeat(() =>
            {
                if (host.Toasts.IsCreated && host.Toasts.Window.Current != null && Dwm.Foreground() == host.Toasts.Window.Hwnd) foregroundHits++;
            });
            hb.Phase = "Done: editor closes, encode, clipboard, spool";
            Require(editor.HandleKey(Key.Enter, KeyModifiers.None), "Enter not handled by the editor");
            var result = await WithTimeout(cap.Run, 15000, "pipeline end after Done");
            Require(result.Status == PipelineStatus.Delivered && result.Report != null, $"Done: pipeline ended {result.Status}");
            var order = string.Join(",", result.Report!.Results.Select(x => x.DestinationId));
            Require(order == $"{OutputIds.Clipboard},{OutputIds.Folder}" && result.Report.AllSucceeded, $"Done delivered [{order}], all ok {result.Report.AllSucceeded}");
            hb.Phase = "move out of the spool";
            var final = await WithTimeout(result.Report.For(OutputIds.Folder)!.FinalAsync(), 15000, "move out of the spool");
            Require(final is { Success: true, Location: not null }, $"Done: the move to the folder failed: {final.Error}");
            var path = final.Location!;
            RequireInsideProfile(host, path);
            Require(Path.GetDirectoryName(path) == host.Folder.TargetFolder, $"saved to {path}, not into {host.Folder.TargetFolder}");
            using (var decoded = PngDecoder.Decode(await File.ReadAllBytesAsync(path)))
            {
                Require(decoded.ContentEquals(expected), $"Done: saved PNG ({decoded.Size}) differs from the snapped region ({rect.Size})");
            }
            var spoolLeft = Directory.Exists(host.Profile.SpoolDirectory) ? Directory.GetFiles(host.Profile.SpoolDirectory).Length : 0;
            Require(host.Spool.PendingCount == 0 && spoolLeft == 0, $"spool not empty after the move: {host.Spool.PendingCount} pending, {spoolLeft} files");
            Require(host.Editor.Open == null, "editor still open after Done");

            hb.Phase = "toast";
            var toast = await WithTimeout(toastShown.Task, 5000, "the output toast");
            Require(toast.Kind == ToastKind.Success && toast.Title == "Saved" && toast.Body == path && toast.RevealPath == path && toast.Thumbnail != null,
                $"toast: {toast.Kind} '{toast.Title}' '{toast.Body}' thumbnail {toast.Thumbnail != null}");
            await Task.Delay(300); // the slide-in
            var tw = host.Toasts.Window;
            var tf = Dwm.GetFrameBounds(tw.Hwnd);
            var work = MonitorLayout.Primary(Monitors.Enumerate()).WorkArea;
            Require(work.Contains(tf) && work.Right - tf.Right < 40 && work.Bottom - tf.Bottom < 40, $"toast at {tf}, not at the bottom right of the primary work area {work}");
            Require(foregroundHits == 0 && Dwm.Foreground() != tw.Hwnd && Dwm.HasNoActivate(tw.Hwnd), $"toast became the foreground window ({foregroundHits} samples) or can be activated");
            r["ui_thread_max_block_ms_during_output"] = hb.MaxGapMs;
            r["ui_thread_max_block_during_output_phase"] = hb.MaxGapPhase;
            r["ui_heartbeat_period_ms"] = hb.MeanPeriodMs;
            r["output_toast"] = $"{toast.Title}: {Path.GetFileName(path)} at {tf}, never foreground ({hb.Ticks} samples)";
            Log.Info($"selftest: Done -> clipboard + spool + move + toast; UI thread max block {hb.MaxGapMs:F1} ms ({hb.MaxGapPhase}), heartbeat period {hb.MeanPeriodMs:F2} ms");
            tw.Dismiss("selftest");
            r["enter_snap_done"] = $"ok: {order}, moved to {Path.GetFileName(path)}";
        }
        finally
        {
            host.DeliveryToastShown -= OnToast;
        }
    }

    /// <summary>
    /// V1.md 1.1: a second launch (same profile scope) signals this instance to open Settings and exits; Settings is
    /// the main window, on screen once its first frame is drawn. The second process is started by us, with the same
    /// isolated profile, and is only waited on (never killed unless it hangs).
    /// </summary>
    private static async Task SecondInstanceOpensSettingsAsync(AppHost host, HarnessResult r)
    {
        Require(host.OpenMainWindow == null, "Settings was open before the second launch");
        var opened = new TaskCompletionSource<Shell.MainWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSettings(Shell.MainWindow w) => opened.TrySetResult(w);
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
            var w = await WithTimeout(opened.Task, 5000, "Settings opened by the second launch");
            await FirstFrameAsync(w);
            Require(ReferenceEquals(host.OpenMainWindow, w) && w.CurrentScreen != null, $"the second launch's window: open {host.OpenMainWindow != null}, screen '{w.CurrentScreen?.Id}'");
            r["second_instance"] = $"ok: PID {second.Id} exited 0, Settings (the main window) opened here on '{w.CurrentScreen?.Id}'";
            await CloseSettingsAsync(w);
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
        // Nothing of the main window is built before it opens (docs/SETTINGS.md 7): no screen factory ran while idle.
        int factoryCalls = host.Screens.FactoryCalls;
        if (factoryCalls != 0) Log.Error($"idle measurement: {factoryCalls} screen factories ran although the main window never opened");
        var r = new HarnessResult
        {
            ["ok"] = factoryCalls == 0,
            ["screen_factory_calls"] = factoryCalls,
            ["idle_seconds"] = seconds,
            ["idle_private_bytes_mb"] = pb / 1048576.0,
            ["idle_private_working_set_mb"] = pws / 1048576.0,
            ["cold_start_to_tray_ms"] = Timing.SinceProcessStartMs(host.TrayRegisteredTimestamp),
        };
        r.WriteTo(host.Options.ChildResult);
        host.Quit(Program.ExitOk);
    }
}
