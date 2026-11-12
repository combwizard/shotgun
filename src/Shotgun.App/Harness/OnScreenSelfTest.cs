using Avalonia.Input;
using Shotgun.App.Editor;
using Shotgun.App.Output;
using Shotgun.App.Overlay;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Core.Pipeline;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;
using Shotgun.Platform.Windows.Capture;
using Shotgun.Rendering;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --selftest-onscreen (V1.md 1.4.1): annotating on the frozen screen, driven only through the app's own handlers
/// (pointer samples in physical pixels to <see cref="OnScreenEditor.Pointer"/>, the entry point the overlay windows'
/// real pointer events use; keys to <see cref="OnScreenEditor.HandleKey"/>; text to <see cref="OnScreenEditor.HandleTextInput"/>;
/// IME composition through the overlay's own IME client). Nothing global is touched: the cursor positions are fed in,
/// the real cursor never moves.
///
/// Per target monitor (the 100 % primary and the high-DPI one): the toolbar is on screen after the hotkey and follows
/// the cursor to every monitor (inside its work area, at its DPI); a drag towards it moves it out of the way exactly once
/// (no flicker); an annotation drawn before any region; a region picked by the overlay's drag; one of every annotation
/// inside it; select, move, resize, undo / redo, double-click text edit, an IME composition; the region resized and
/// moved with the Region tool; then the overlay's pixels inside the region read back from the composed desktop must
/// equal the exported PNG with 0 differing pixels; Enter delivers (one encode, saved bytes == exported bytes). Then a
/// region spanning two monitors (mixed DPI where there is such a pair) with an annotation across the edge, compared the
/// same way, finished with Ctrl+S (save only, closes). Then the discard question (Esc, another key, Esc, Esc), a capture
/// trigger while annotations exist (asks; a second trigger discards and captures), right-click without annotations
/// (closes) and Ctrl+C without a region (takes the window or monitor under the cursor, copies, closes).
/// Exit 0 = all passed on a mixed-DPI layout; 3 = passed but no monitor above 100 %; 1 = a check failed.
/// </summary>
internal static class OnScreenSelfTest
{
    private static readonly PxSize Planned = new(720, 420);

    private sealed record Comparison(string Where, long Compared, long Differing, int MaxDelta);

    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        var comparisons = new List<Comparison>();
        var toolbarMs = new List<double>();
        var overlayMs = new List<double>();
        var regionMs = new List<double>();
        var checks = new List<string>();
        var memory = new List<string>();
        int exit = Program.ExitFailure;
        bool mixed = false;
        string? error = null;
        void OnToolbar(double ms) => toolbarMs.Add(ms);
        void OnRegion(double ms) => regionMs.Add(ms);
        host.OnScreen.ToolbarShown += OnToolbar;
        host.OnScreen.RegionShown += OnRegion;
        try
        {
            host.UpdateSettings(s => s with { Capture = s.Capture with { Annotate = AnnotateMode.OnScreen } }, "selftest-onscreen: annotate on the screen");
            var mons = Monitors.Enumerate();
            var primary = MonitorLayout.Primary(mons);
            var hi = mons.FirstOrDefault(m => m.Dpi != 96);
            mixed = hi != null;
            if (!mixed) Log.Warn("onscreen: PRECONDITION NOT MET: no monitor above 100 %; only the primary is checked");
            foreach (var mon in hi != null ? new[] { primary, hi } : [primary])
            {
                await TourAsync(host, mon, mons, comparisons, overlayMs, checks, memory);
            }
            await SpanningAsync(host, mons, comparisons, overlayMs, checks);
            await PromptsAndTriggersAsync(host, mons, overlayMs, checks);

            bool clean = comparisons.Count > 0 && comparisons.All(c => c.Differing == 0);
            exit = !clean ? Program.ExitFailure : mixed ? Program.ExitOk : DpiSelfTest.ExitPreconditionNotMet;
            Log.Info($"ONSCREEN SELFTEST {(clean ? "PASSED" : "FAILED")}: " + string.Join("; ", comparisons.Select(c => $"{c.Where}: {c.Differing} of {c.Compared} differ")));
        }
        catch (Exception ex)
        {
            error = ex.ToString();
            Log.Error("ONSCREEN SELFTEST FAILED (exception)", ex);
        }
        finally
        {
            host.OnScreen.ToolbarShown -= OnToolbar;
            host.OnScreen.RegionShown -= OnRegion;
        }
        r["ok"] = exit == Program.ExitOk;
        r["mixed_dpi_present"] = mixed;
        r["capture_backend"] = host.CaptureBackend.Name;
        r["error"] = error;
        r["checks"] = checks;
        r["memory"] = memory;
        r["comparisons"] = comparisons.Select(c => $"{c.Where}: {c.Differing} differing of {c.Compared} compared pixels, max channel delta {c.MaxDelta}").ToList();
        r["hotkey_to_overlay_ms"] = string.Join(", ", overlayMs.Select(F));
        r["hotkey_to_toolbar_visible_ms"] = string.Join(", ", toolbarMs.Select(F));
        r["region_confirm_to_shown_ms"] = string.Join(", ", regionMs.Select(F));
        r["hotkey_to_toolbar_visible_ms_median"] = Median(toolbarMs) ?? -1;
        r["region_confirm_to_shown_ms_median"] = Median(regionMs) ?? -1;
        Log.Info($"onscreen timings: hotkey -> overlay {string.Join(", ", overlayMs.Select(F))} ms; hotkey -> toolbar visible {string.Join(", ", toolbarMs.Select(F))} ms (median {Median(toolbarMs):F1}); region confirm -> shown {string.Join(", ", regionMs.Select(F))} ms (median {Median(regionMs):F1})");
        r.WriteTo(host.Options.ChildResult);
        host.Quit(exit);
    }

    private static string F(double v) => v.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ one monitor: the whole tour

    private static string Memory(string when)
    {
        var (pb, pws) = ProcessMemory.Query();
        var s = $"{when}: private working set {pws / 1048576.0:F1} MB, private bytes {pb / 1048576.0:F1} MB";
        Log.Info("onscreen memory " + s);
        return s;
    }

    private static async Task TourAsync(AppHost host, MonitorInfo mon, IReadOnlyList<MonitorInfo> mons, List<Comparison> comparisons, List<double> overlayMs, List<string> checks, List<string> memory)
    {
        string tag = $"{mon.ShortName} {mon.Scale * 100:F0}%";
        var (cap, ed) = await BeginAsync(host, $"onscreen {mon.ShortName}", overlayMs);
        var d = new Driver(ed);

        // 1. The toolbar follows the cursor to every monitor: inside the work area, at the monitor's DPI, never cloaked.
        foreach (var m in mons.Append(mon))
        {
            d.Move(m.Bounds.Center);
            await CheckToolbarOnAsync(ed, m, ToolbarSpot.Top, $"cursor on {m.ShortName}");
        }
        checks.Add($"{tag}: toolbar followed the cursor to {mons.Count} monitors (top centre of each work area, at each DPI)");

        // 2. A drag towards the toolbar moves it out of the way once (hysteresis: no flicker back), then the drag ends.
        var top = ed.Placement!.Value.Rect;
        var start = new PxPoint(mon.Bounds.X + mon.Bounds.Width / 2 + 40, mon.Bounds.Y + mon.Bounds.Height * 2 / 3);
        d.Move(start);
        var last = ed.Placement!.Value.Spot;
        Require(last == ToolbarSpot.Top, $"{tag}: the toolbar left the top before the drag ({last})");
        d.Down(start);
        int flips = 0;
        var path = new List<PxPoint>();
        for (int i = 1; i <= 24; i++) path.Add(new PxPoint(start.X + (top.Center.X - start.X) * i / 24, start.Y + (top.Center.Y - start.Y) * i / 24));
        for (int i = 0; i < 16; i++) path.Add(new PxPoint(top.X + top.Width * i / 15, top.Center.Y + (i % 2 == 0 ? -4 : 6))); // wobble along it
        foreach (var p in path)
        {
            d.Move(p);
            if (ed.Placement!.Value.Spot != last)
            {
                flips++;
                last = ed.Placement!.Value.Spot;
            }
        }
        Require(last == ToolbarSpot.Bottom && flips == 1, $"{tag}: the toolbar should get out of the dragging cursor's way exactly once (flips {flips}, now {last})");
        d.Up(path[^1]);
        Require(ed.HasRegion && ed.Placement!.Value.Spot == ToolbarSpot.Bottom, $"{tag}: after the drag: region {ed.HasRegion}, toolbar {ed.Placement!.Value.Spot}");
        await CheckToolbarOnAsync(ed, mon, ToolbarSpot.Bottom, "out of the way");
        Require(!Dwm.GetFrameBounds(ed.ToolbarHwnd).Intersects(ed.Region!.Value), $"{tag}: the toolbar covers the region");
        Require(d.Key(Key.Z, KeyModifiers.Control) && !ed.HasRegion && ed.IsPicking, $"{tag}: Ctrl+Z should take the region back");
        d.Move(mon.Bounds.Center);
        Require(ed.Placement!.Value.Spot == ToolbarSpot.Bottom, $"{tag}: the toolbar went back on its own (it must stay until the cursor or region needs its spot)");
        checks.Add($"{tag}: a drag into the toolbar moved it to the bottom once and it stayed there (no flicker); Ctrl+Z took the region back");

        // 3. An annotation before any region (half of it will be outside the region: dimmed, and not exported).
        var plan = new PxRect(mon.Bounds.X + (mon.Bounds.Width - Planned.Width) / 2, mon.Bounds.Y + (mon.Bounds.Height - Planned.Height) / 2, Planned.Width, Planned.Height);
        d.Tool('R');
        d.Drag(new PxPoint(plan.X - 60, plan.Y + 30), new PxPoint(plan.X + 90, plan.Y + 110));
        Require(ed.Controller!.Document.Annotations.Count == 1 && ed.Session!.Tiles.Count > 0, $"{tag}: drawing before a region: {ed.Controller.Document.Annotations.Count} annotations, {ed.Session!.Tiles.Count} tiles");
        Require(OverlayOn(host, mon).Surface.TileCount > 0, $"{tag}: the overlay shows no rendered tiles");
        checks.Add($"{tag}: a rectangle drawn on the frozen screen before any region ({ed.Session.Tiles.Count} tiles rendered, the rest is the frozen frame)");

        // 4. The region, picked by the overlay's own drag (the Region tool picks while there is none).
        d.Tool('C');
        Require(ed.IsPicking, $"{tag}: C should pick a region");
        // Pick-time zoom is allowed while picking; confirming a region must snap the view back to 1:1.
        var overlaySession = OverlayOn(host, mon).Surface.Session ?? throw new HarnessException($"{tag}: no overlay session");
        Require(overlaySession.SetZoom(4) && overlaySession.Zoom.Factor == 4, $"{tag}: SetZoom(4) while picking failed");
        d.Drag(plan.TopLeft, new PxPoint(plan.Right - 1, plan.Bottom - 1));
        Require(ed.Region == plan, $"{tag}: region {ed.Region} != planned {plan}");
        Require(overlaySession.Zoom.IsIdentity, $"{tag}: pick-time zoom should be 1× after a region exists");
        await FramesAsync(host, plan);

        // 5. One of every annotation inside the region, through the tools.
        d.DrawEverything(plan);

        // 6. Select, move, resize, undo / redo, double-click text edit, IME composition.
        var c = ed.Controller!;
        var rect = c.Document.Annotations.OfType<RectangleAnnotation>().Last();
        var edge = d.Screen(new PointD(rect.Rect.X + rect.Rect.Width / 4, rect.Rect.Y)); // on the outline, away from the handles
        d.Tool('V');
        d.Click(edge);
        Require(c.Selection == rect.Id, $"{tag}: a click on the rectangle's edge did not select it");
        d.Drag(edge, edge.Offset(12, 8));
        var moved = (RectangleAnnotation)c.Document.Find(rect.Id)!;
        Require(Math.Abs(moved.Rect.X - rect.Rect.X - 12) < 1e-9 && Math.Abs(moved.Rect.Y - rect.Rect.Y - 8) < 1e-9, $"{tag}: move: {rect.Rect} -> {moved.Rect}");
        var se = d.Screen(moved.Rect.BottomRight);
        d.Drag(se, se.Offset(20, 10));
        var resized = (RectangleAnnotation)c.Document.Find(rect.Id)!;
        Require(Math.Abs(resized.Rect.Width - moved.Rect.Width - 20) < 1.01 && Math.Abs(resized.Rect.Height - moved.Rect.Height - 10) < 1.01, $"{tag}: resize: {moved.Rect} -> {resized.Rect}");
        int depth = c.Session.History.UndoDepth;
        Require(d.Key(Key.Z, KeyModifiers.Control) && d.Key(Key.Z, KeyModifiers.Control) && ((RectangleAnnotation)c.Document.Find(rect.Id)!).Rect == rect.Rect, $"{tag}: two undos should restore the rectangle");
        Require(d.Key(Key.Y, KeyModifiers.Control) && d.Key(Key.Z, KeyModifiers.Control | KeyModifiers.Shift) && c.Session.History.UndoDepth == depth
                && ((RectangleAnnotation)c.Document.Find(rect.Id)!).Rect == resized.Rect, $"{tag}: Ctrl+Y and Ctrl+Shift+Z should redo both");
        var text = c.Document.Annotations.OfType<TextAnnotation>().First();
        d.Click(d.Screen(text.Origin + new PointD(6, 8)), clicks: 2);
        Require(c.TextEdit != null, $"{tag}: double-click on the text did not start editing it");
        d.Key(Key.Down);
        d.Key(Key.End);
        var surface = OverlayOn(host, MonitorLayout.FromPoint(host.CurrentMonitors, d.Screen(text.Origin)) ?? mon).Surface;
        surface.Ime.SetPreeditText("にほん", 3);
        Require(c.TextEdit!.Preedit == "にほん" && surface.CaretRectDip.Width > 0, $"{tag}: IME composition not shown (preedit '{c.TextEdit.Preedit}', caret {surface.CaretRectDip})");
        surface.Ime.SetPreeditText(null);
        d.Type("日本!");
        Require(d.Key(Key.Enter), $"{tag}: Enter did not commit the text");
        Require(((TextAnnotation)c.Document.Find(text.Id)!).Text.EndsWith("日本!", StringComparison.Ordinal), $"{tag}: text edit lost: '{((TextAnnotation)c.Document.Find(text.Id)!).Text}'");
        checks.Add($"{tag}: select, move, resize, 2x undo, 2x redo, double-click text edit, IME composition through the overlay's IME client");

        // 7. The region adjusted with the Region tool's handles after annotating: annotations keep their screen place.
        var before = c.Document.Annotations;
        d.Tool('C');
        Require(ed.ShowsRegionHandles, $"{tag}: no region handles in the Region tool");
        var corner = new PxPoint(plan.Right, plan.Bottom);
        d.Drag(corner, corner.Offset(40, 30));
        Require(ed.Region == new PxRect(plan.X, plan.Y, plan.Width + 40, plan.Height + 30), $"{tag}: handle resize: region {ed.Region}");
        d.Drag(ed.Region!.Value.Center, ed.Region!.Value.Center.Offset(-20, -10));
        var region = ed.Region!.Value;
        Require(region == new PxRect(plan.X - 20, plan.Y - 10, plan.Width + 40, plan.Height + 30), $"{tag}: move: region {region}");
        Require(ReferenceEquals(before, c.Document.Annotations), $"{tag}: adjusting the region changed annotations");
        checks.Add($"{tag}: region resized by its handle and moved after annotating ({plan} -> {region}); annotations untouched");

        memory.Add(Memory($"{tag}, editing ({c.Document.Annotations.Count} annotations, {ed.Session!.Tiles.Count} tiles)"));

        // 8. WYSIWYG: what the overlay shows inside the region == the exported image, every pixel.
        comparisons.Add(await CompareAsync(host, ed, d, region, $"{tag} region {region.Size}"));

        // 9. Enter delivers (clipboard, then the folder through the spool) and closes; one encode, same bytes.
        var encoded = await ed.Session!.EncodeAsync();
        var bytes = encoded.Bytes.ToArray();
        var session = ed.Session!;
        Require(d.Key(Key.Enter), $"{tag}: Enter not handled");
        var result = await WithTimeout(cap.Run, 15000, "pipeline after Enter");
        Require(result.Status == PipelineStatus.Delivered && result.Report != null, $"{tag}: Enter: pipeline {result.Status}");
        Require(!host.Overlays.IsActive && !ed.IsOpen, $"{tag}: the overlay is still up after Enter");
        var folder = await result.Report!.For(OutputIds.Folder)!.FinalAsync();
        Require(result.Report.For(OutputIds.Clipboard) is { Success: true } && folder.Success && folder.Location != null, $"{tag}: deliveries {string.Join(", ", result.Report.Results.Select(x => $"{x.DestinationId}:{x.Success}"))}");
        RequireInsideProfile(host, folder.Location!);
        Require(File.ReadAllBytes(folder.Location!).AsSpan().SequenceEqual(bytes) && session.EncodeCount == 1, $"{tag}: saved bytes differ from the exported image or encoded {session.EncodeCount} times");
        checks.Add($"{tag}: Enter delivered to the clipboard and the folder, one encode, saved bytes == exported bytes, overlay closed");
        await Task.Delay(5000); // as the gate's --post-wait 5: the trim after a capture has run
        memory.Add(Memory($"{tag}, 5 s after the capture"));
    }

    // ------------------------------------------------------------------ a region across two monitors

    private static async Task SpanningAsync(AppHost host, IReadOnlyList<MonitorInfo> mons, List<Comparison> comparisons, List<double> overlayMs, List<string> checks)
    {
        // Two monitors sharing an edge, a pair with different DPI first.
        (MonitorInfo A, MonitorInfo B, PxRect Region)? pick = null;
        foreach (var a in mons)
        {
            foreach (var b in mons)
            {
                if (a == b) continue;
                PxRect? reg = null;
                if (a.Bounds.Right == b.Bounds.X)
                {
                    int y0 = Math.Max(a.Bounds.Y, b.Bounds.Y), y1 = Math.Min(a.Bounds.Bottom, b.Bounds.Bottom);
                    if (y1 - y0 >= 400) reg = new PxRect(a.Bounds.Right - 300, (y0 + y1) / 2 - 150, 600, 300);
                }
                else if (a.Bounds.Bottom == b.Bounds.Y)
                {
                    int x0 = Math.Max(a.Bounds.X, b.Bounds.X), x1 = Math.Min(a.Bounds.Right, b.Bounds.Right);
                    if (x1 - x0 >= 700) reg = new PxRect((x0 + x1) / 2 - 300, a.Bounds.Bottom - 160, 600, 320);
                }
                if (reg is not { } rr) continue;
                if (pick == null || (a.Dpi != b.Dpi && pick.Value.A.Dpi == pick.Value.B.Dpi)) pick = (a, b, rr);
            }
        }
        if (pick is not { } sp)
        {
            checks.Add("spanning: no two monitors share an edge; not checked");
            return;
        }
        string tag = $"spanning {sp.A.ShortName} {sp.A.Scale * 100:F0}% + {sp.B.ShortName} {sp.B.Scale * 100:F0}%";
        var (cap, ed) = await BeginAsync(host, "onscreen spanning", overlayMs);
        var d = new Driver(ed);
        d.Move(sp.Region.Center);
        d.Drag(sp.Region.TopLeft, new PxPoint(sp.Region.Right - 1, sp.Region.Bottom - 1));
        Require(ed.Region == sp.Region, $"{tag}: region {ed.Region} != {sp.Region}");
        // Annotations across the monitor edge: an arrow, a rectangle and a pen stroke.
        var a0 = new PxPoint(sp.Region.X + 40, sp.Region.Y + 40);
        var a1 = new PxPoint(sp.Region.Right - 50, sp.Region.Bottom - 40);
        d.Tool('A');
        d.Drag(a0, a1);
        d.Tool('R');
        d.Drag(new PxPoint(sp.Region.X + 120, sp.Region.Y + 70), new PxPoint(sp.Region.Right - 140, sp.Region.Bottom - 60));
        d.Tool('N');
        d.Click(sp.Region.Center);
        Require(ed.Controller!.Document.Annotations.Count == 3, $"{tag}: {ed.Controller.Document.Annotations.Count} annotations");
        Require(OverlayOn(host, sp.A).Surface.TileCount > 0 && OverlayOn(host, sp.B).Surface.TileCount > 0, $"{tag}: both overlays should show rendered tiles");
        comparisons.Add(await CompareAsync(host, ed, d, sp.Region, $"{tag} region {sp.Region.Size}"));

        // Ctrl+S saves only, and closes (the overlay cannot stay over the desktop).
        var bytes = (await ed.Session!.EncodeAsync()).Bytes.ToArray();
        Require(d.Key(Key.S, KeyModifiers.Control), "Ctrl+S not handled");
        var result = await WithTimeout(cap.Run, 15000, "pipeline after Ctrl+S");
        Require(result.Status == PipelineStatus.Delivered && result.Report is { Results.Count: 1 } rep && rep.For(OutputIds.Folder) != null, $"{tag}: Ctrl+S: {result.Status}, {result.Report?.Results.Count} results");
        var saved = await result.Report!.For(OutputIds.Folder)!.FinalAsync();
        Require(saved.Success && File.ReadAllBytes(saved.Location!).AsSpan().SequenceEqual(bytes), $"{tag}: Ctrl+S saved other bytes");
        Require(!host.Overlays.IsActive, $"{tag}: overlay still up after Ctrl+S");
        checks.Add($"{tag}: a region across the monitor edge with an arrow, a rectangle and a step across it; Ctrl+S saved only and closed");
        await Task.Delay(200);
    }

    // ------------------------------------------------------------------ the discard question, triggers, right-click, Ctrl+C

    private static async Task PromptsAndTriggersAsync(AppHost host, IReadOnlyList<MonitorInfo> mons, List<double> overlayMs, List<string> checks)
    {
        var primary = MonitorLayout.Primary(mons);
        var (cap, ed) = await BeginAsync(host, "onscreen prompts", overlayMs);
        var d = new Driver(ed);
        var c = primary.Bounds.Center;
        d.Move(c);
        d.Tool('E');
        d.Drag(c.Offset(-80, -50), c.Offset(80, 50));
        Require(d.Key(Key.Escape) && ed.IsPromptShown && !ed.IsPromptForCapture && host.OnScreen.Toolbar.PromptHint.Contains("Esc", StringComparison.Ordinal), "Esc with annotations should ask inline");
        Require(!d.Key(Key.LeftShift) && ed.IsPromptShown, "Shift alone should not answer the question");
        d.Key(Key.R);
        Require(!ed.IsPromptShown && ed.IsOpen, "another key should keep editing");
        Require(d.Key(Key.Escape) && ed.IsPromptShown, "Esc should ask again");

        // A capture trigger while asked by Esc: the same rule as the editor window (no silent discard).
        d.Key(Key.R);
        var busy = await host.StartCaptureAsync("selftest trigger 1", automated: true);
        Require(busy.Status == PipelineStatus.Busy && ed.IsOpen && ed.IsPromptForCapture, $"a trigger with annotations should ask (status {busy.Status}, open {ed.IsOpen}, for capture {ed.IsPromptForCapture})");
        var sessionTcs = new TaskCompletionSource<OverlaySession>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSession(OverlaySession s) => sessionTcs.TrySetResult(s);
        host.CaptureSource.SessionStarted += OnSession;
        Task<PipelineResult> second;
        try
        {
            second = host.StartCaptureAsync("selftest trigger 2", automated: true);
            var first = await WithTimeout(cap.Run, 10000, "the first capture to end");
            Require(first.Status == PipelineStatus.EditorClosed, $"the discarded capture ended {first.Status}");
            await WithTimeout(sessionTcs.Task, 10000, "the new capture's overlay");
        }
        finally
        {
            host.CaptureSource.SessionStarted -= OnSession;
        }
        await WithTimeout(WaitAsync(() => ed.IsOpen && ed.Controller != null), 10000, "the on-screen editor of the new capture");
        checks.Add("discard question: Esc asks, Shift does not answer, another key keeps editing; a trigger asks, a second trigger discards and captures");

        // Right-click without annotations closes at once (like the overlay's cancel).
        ed.RightClick();
        var rc = await WithTimeout(second, 10000, "right-click close");
        Require(rc.Status == PipelineStatus.EditorClosed && !host.Overlays.IsActive, $"right-click without annotations: {rc.Status}");

        // Esc without annotations closes at once; Esc while asked discards without capturing.
        var (cap3, ed3) = await BeginAsync(host, "onscreen esc", overlayMs);
        new Driver(ed3).Key(Key.Escape);
        var esc = await WithTimeout(cap3.Run, 10000, "Esc close");
        Require(esc.Status == PipelineStatus.EditorClosed, $"Esc without annotations: {esc.Status}");
        checks.Add("right-click and Esc without annotations close at once");

        // Ctrl+C without a region: the window or monitor under the cursor (what a click would take), copied, closed.
        var (cap4, ed4) = await BeginAsync(host, "onscreen ctrl+c", overlayMs);
        var d4 = new Driver(ed4);
        d4.Move(primary.Bounds.Center);
        d4.Tool('R');
        Require(d4.Key(Key.C, KeyModifiers.Control), "Ctrl+C not handled");
        var copy = await WithTimeout(cap4.Run, 15000, "pipeline after Ctrl+C");
        Require(copy.Status == PipelineStatus.Delivered && copy.Report is { Results.Count: 1 } cr && cr.For(OutputIds.Clipboard) is { Success: true }, $"Ctrl+C: {copy.Status}");
        checks.Add("Ctrl+C without a region copied what a click would take and closed");
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<(StartedCapture Capture, OnScreenEditor Editor)> BeginAsync(AppHost host, string trigger, List<double> overlayMs)
    {
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnShown(double ms) => shown.TrySetResult();
        host.OnScreen.ToolbarShown += OnShown;
        try
        {
            var cap = await BeginCaptureAsync(host, trigger);
            overlayMs.Add(cap.OverlayVisibleMs);
            await WithTimeout(shown.Task, 5000, $"{trigger}: toolbar on screen");
            var ed = host.OnScreen;
            Require(ed.IsOpen && ed.IsPicking && ed.Session is { IsSparse: true }, $"{trigger}: on-screen editor not open in the Region tool on a whole-frame session");
            Require(Dwm.GetCloaked(ed.ToolbarHwnd) == 0 && host.OnScreen.Toolbar.IsOnScreen, $"{trigger}: toolbar not on screen");
            // Parked between captures but still shown: without WS_EX_TOOLWINDOW they appear in Alt+Tab.
            Require(Dwm.IsToolWindow(ed.ToolbarHwnd) && host.Overlays.Windows.All(w => Dwm.IsToolWindow(w.Hwnd)),
                $"{trigger}: the toolbar or an overlay would be listed in Alt+Tab (no WS_EX_TOOLWINDOW)");
            return (cap, ed);
        }
        finally
        {
            host.OnScreen.ToolbarShown -= OnShown;
        }
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        while (!condition()) await Task.Delay(20);
    }

    private static async Task FramesAsync(AppHost host, PxRect around)
    {
        var surfaces = host.Overlays.Windows.Where(w => w.Monitor.Bounds.Intersects(around.Inflate(400))).Select(w => w.Surface.NextFrameRenderedAsync()).ToArray();
        await WithTimeout(Task.WhenAll(surfaces), 3000, "overlay frames");
    }

    /// <summary>The toolbar is shown on <paramref name="m"/> at <paramref name="spot"/>: inside the work area, at that monitor's DPI.</summary>
    private static async Task CheckToolbarOnAsync(OnScreenEditor ed, MonitorInfo m, ToolbarSpot spot, string what)
    {
        Require(ed.Placement is { } pl && pl.Monitor == m.DeviceName && pl.Spot == spot, $"{what}: toolbar placement {ed.Placement} (expected {m.ShortName} {spot})");
        // A move onto a monitor with another DPI is followed by WM_DPICHANGED and a re-layout: wait for it to settle.
        PxRect frame = default;
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(25);
            frame = Dwm.GetFrameBounds(ed.ToolbarHwnd);
            if (Math.Abs(ed.Toolbar.RenderScaling - m.Scale) < 1e-6 && Near(frame, ed.Placement!.Value.Rect)) break;
        }
        var work = m.WorkArea.IsEmpty ? m.Bounds : m.WorkArea;
        Require(Math.Abs(ed.Toolbar.RenderScaling - m.Scale) < 1e-6, $"{what}: toolbar RenderScaling {ed.Toolbar.RenderScaling} on {m.ShortName} at {m.Scale}");
        Require(Near(frame, ed.Placement!.Value.Rect), $"{what}: toolbar frame {frame} != placement {ed.Placement.Value.Rect}");
        Require(work.Contains(frame), $"{what}: toolbar frame {frame} outside the work area {work} of {m.ShortName}");
        Require(Dwm.GetCloaked(ed.ToolbarHwnd) == 0, $"{what}: toolbar cloaked");
    }

    private static bool Near(PxRect a, PxRect b) => Math.Abs(a.X - b.X) <= 2 && Math.Abs(a.Y - b.Y) <= 2 && Math.Abs(a.Width - b.Width) <= 2 && Math.Abs(a.Height - b.Height) <= 2;

    /// <summary>Reads the composed desktop inside the region (toolbar cloaked, no chrome) and compares it with the export.</summary>
    private static async Task<Comparison> CompareAsync(AppHost host, OnScreenEditor ed, Driver d, PxRect region, string where)
    {
        var c = ed.Controller!;
        d.Tool('R'); // a drawing tool: no crosshair, magnifier or region handles over the image
        c.ClearSelection();
        Require(c.TextEdit == null && !c.IsDragging && c.Selection == null && !ed.IsPromptShown && !ed.ShowsCrosshair, $"{where}: chrome would be on the image");
        Require(ed.Region == region, $"{where}: region {ed.Region} != {region}");
        var encoded = await ed.Session!.EncodeAsync();
        using var png = PngDecoder.Decode(encoded.Bytes.Span);
        Require(png.Size == region.Size, $"{where}: export {png.Size} != region {region.Size}");
        Dwm.Cloak(ed.ToolbarHwnd, true);
        try
        {
            await FramesAsync(host, region);
            Dwm.Flush();
            await Task.Delay(150);
            Dwm.Flush();
            using var grab = ScreenReader.Grab(region);
            long diff = 0;
            int maxDelta = 0;
            var at = new List<string>();
            for (int y = 0; y < region.Height; y++)
            {
                for (int x = 0; x < region.Width; x++)
                {
                    uint a = grab.GetPixel(x, y) & 0xFFFFFF, b = png.GetPixel(x, y) & 0xFFFFFF;
                    if (a == b) continue;
                    diff++;
                    if (at.Count < 12) at.Add($"({region.X + x},{region.Y + y}) screen {a:X6} export {b:X6}");
                    for (int sh = 0; sh < 24; sh += 8) maxDelta = Math.Max(maxDelta, Math.Abs((int)((a >> sh) & 255) - (int)((b >> sh) & 255)));
                }
            }
            long compared = (long)region.Width * region.Height;
            Log.Info($"ONSCREEN WYSIWYG {where}: screen {region} vs export {png.Size}: {diff} of {compared} pixels differ (max delta {maxDelta}); " +
                     $"{c.Document.Annotations.Count} annotations, {ed.Session.Tiles.Count} tiles held ({ed.Session.Tiles.Bytes / 1024} KB)" + (at.Count > 0 ? "; at " + string.Join(", ", at) : ""));
            if (host.Options.ShotsDir is { } shots)
            {
                Directory.CreateDirectory(shots);
                string slug = "onscreen_" + new string(where.Where(char.IsLetterOrDigit).ToArray());
                File.WriteAllBytes(Path.Combine(shots, slug + "_screen.png"), PngEncoder.EncodeBytes(grab, PngEncoder.DefaultOptions));
                File.WriteAllBytes(Path.Combine(shots, slug + "_export.png"), encoded.Bytes.ToArray());
            }
            return new Comparison(where, compared, diff, maxDelta);
        }
        finally
        {
            Dwm.Cloak(ed.ToolbarHwnd, false);
        }
    }

    /// <summary>Drives the on-screen editor through its own entry points, in physical (virtual-screen) pixels.</summary>
    private sealed class Driver(OnScreenEditor ed)
    {
        public void Move(PxPoint p)
        {
            ed.Pointer(PointerAction.Move, p);
        }

        public void Down(PxPoint p, ToolModifiers m = ToolModifiers.None, int clicks = 1)
        {
            ed.Pointer(PointerAction.Down, p, m, clicks);
        }

        public void Up(PxPoint p, ToolModifiers m = ToolModifiers.None, int clicks = 1)
        {
            ed.Pointer(PointerAction.Up, p, m, clicks);
        }

        public void Drag(PxPoint a, PxPoint b, ToolModifiers m = ToolModifiers.None, int steps = 8)
        {
            Move(a);
            Down(a, m);
            for (int i = 1; i <= steps; i++) Move(new PxPoint(a.X + (b.X - a.X) * i / steps, a.Y + (b.Y - a.Y) * i / steps), m);
            Up(b, m);
        }

        private void Move(PxPoint p, ToolModifiers m)
        {
            ed.Pointer(PointerAction.Move, p, m);
        }

        public void Click(PxPoint p, int clicks = 1, ToolModifiers m = ToolModifiers.None)
        {
            Move(p);
            Down(p, m, clicks);
            Up(p, m, clicks);
        }

        public void Stroke(List<PxPoint> points)
        {
            Move(points[0]);
            Down(points[0]);
            for (int i = 1; i < points.Count; i++) Move(points[i]);
            Up(points[^1]);
        }

        public bool Key(Key key, KeyModifiers modifiers = KeyModifiers.None) => ed.HandleKey(key, modifiers);

        public void Tool(char shortcut)
        {
            var key = Avalonia.Input.Key.A + (char.ToUpperInvariant(shortcut) - 'A');
            Require(ed.HandleKey(key, KeyModifiers.None), $"tool key {shortcut} not handled");
            Require(char.ToUpperInvariant(ed.Controller!.ActiveTool.Shortcut) == char.ToUpperInvariant(shortcut), $"tool key {shortcut} selected {ed.Controller.ActiveTool.Id}");
        }

        public void Type(string text) => Require(ed.HandleTextInput(text), $"typed text '{text}' was not accepted");

        /// <summary>Screen pixel of a frozen-frame (image) point.</summary>
        public PxPoint Screen(PointD image) => new((int)Math.Round(image.X) + ed.Origin.X, (int)Math.Round(image.Y) + ed.Origin.Y);

        /// <summary>One of every annotation type inside <paramref name="r"/> (screen px), laid out by fractions like the editor's tour.</summary>
        public void DrawEverything(PxRect r)
        {
            PxPoint P(double fx, double fy) => new(r.X + (int)Math.Round(fx * r.Width), r.Y + (int)Math.Round(fy * r.Height));
            Tool('R');
            Drag(P(0.05, 0.08), P(0.30, 0.32));
            Tool('E');
            Drag(P(0.36, 0.10), P(0.52, 0.40), ToolModifiers.Shift);
            Tool('L');
            Drag(P(0.05, 0.62), P(0.30, 0.50), ToolModifiers.Shift);
            Tool('A');
            Drag(P(0.62, 0.64), P(0.42, 0.44));
            Tool('P');
            Stroke(Enumerable.Range(0, 48).Select(i => P(0.05 + 0.30 * i / 47.0, 0.76 + 0.05 * Math.Sin(i / 47.0 * Math.PI * 4))).ToList());
            Tool('H');
            Drag(P(0.06, 0.86), P(0.34, 0.93));
            Tool('T');
            Click(P(0.45, 0.74));
            Type("Shotgun ✓ ÆØÅ 漢字 \U0001F600");
            Require(Key(Avalonia.Input.Key.Enter, KeyModifiers.Shift), "Shift+Enter not handled while typing");
            Type("second line");
            Require(Key(Avalonia.Input.Key.Enter), "Enter did not commit the text");
            Tool('N');
            Click(P(0.76, 0.10));
            Click(P(0.84, 0.10));
            Click(P(0.92, 0.10));
            Tool('X');
            Drag(P(0.70, 0.24), P(0.95, 0.50));
            var kinds = ed.Controller!.Document.Annotations.GroupBy(a => a.Kind).ToDictionary(g => g.Key, g => g.Count());
            Log.Info("harness drew on the screen: " + string.Join(", ", kinds.Select(k => $"{k.Key} x{k.Value}")));
            foreach (var k in new[] { "rectangle", "ellipse", "line", "arrow", "pen", "highlighter", "text", "step", "pixelate" })
            {
                Require(kinds.ContainsKey(k), $"no {k} after drawing one of everything ({string.Join(", ", kinds.Keys)})");
            }
        }
    }
}
