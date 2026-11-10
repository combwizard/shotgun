using Avalonia.Controls;
using Avalonia.Input;
using Shotgun.App.Editor;
using Shotgun.App.Output;
using Shotgun.App.Overlay;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Pipeline;
using Shotgun.Platform.Windows;
using Shotgun.Platform.Windows.Capture;
using Shotgun.Rendering;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --selftest-dpi: the seven mixed-DPI checks, ported from the spike. In-process only:
/// synthetic positions go to the overlay session's own handlers; results are verified by reading back the composed
/// desktop and by decoding the saved PNGs. Exit 0 only if every check passes. Needs a monitor above 100 % (here
/// DISPLAY1 at 150 %, directly above the primary, sharing its y = 0 edge).
/// </summary>
internal static class DpiSelfTest
{
    private sealed class Report
    {
        public List<(string Id, string Name, bool Pass, string Detail)> Items { get; } = [];

        public bool Check(string id, string name, bool pass, string detail)
        {
            Items.Add((id, name, pass, detail));
            Log.Info($"DPI CHECK {id} {(pass ? "PASS" : "FAIL")} {name}: {detail}");
            return pass;
        }
    }

    /// <summary>A read-back of the composed screen, addressed in virtual-screen pixels.</summary>
    private sealed class ScreenSample(PxRect region) : IDisposable
    {
        private readonly PixelBuffer _px = ScreenReader.Grab(region);

        public uint At(int x, int y) => region.Contains(new PxPoint(x, y)) ? _px.GetPixel(x - region.X, y - region.Y) & 0xFFFFFF : 0;

        public void Dispose() => _px.Dispose();
    }

    /// <summary>Every check passed, but no monitor is above 100 %, so mixed DPI was not actually verified.</summary>
    public const int ExitPreconditionNotMet = 3;

    public static async Task RunAsync(AppHost host)
    {
        var rep = new Report();
        int exit = Program.ExitFailure;
        bool mixedDpi = false;
        string? shots = host.Options.ShotsDir;
        if (shots != null) Directory.CreateDirectory(shots);
        try
        {
            var mons = Monitors.Enumerate();
            foreach (var m in mons) Log.Info("dpi-test monitor " + m);
            var primary = MonitorLayout.Primary(mons);
            // The target is the high-DPI monitor. Without one (it was switched back to 100 %; a test never changes
            // system DPI) every check still runs on the widest monitor directly above the
            // primary, so the code paths are exercised, but the run exits with PreconditionNotMet instead of 0.
            var hi = mons.FirstOrDefault(m => m.Dpi != 96);
            mixedDpi = hi != null;
            hi ??= mons.Where(m => !m.IsPrimary && m.Bounds.Bottom == primary.Bounds.Y).OrderByDescending(m => m.Bounds.Width).FirstOrDefault()
                   ?? throw new HarnessException("no monitor above 100 % and no monitor directly above the primary");
            if (!mixedDpi) Log.Warn($"dpi-test: PRECONDITION NOT MET: every monitor is at 96 DPI; running the checks on {hi.ShortName} at 100 %");
            uint accent = (uint)(host.Accent.R << 16 | host.Accent.G << 8 | host.Accent.B);

            // ---- case 2 (+1 placement, +5 editor, +6 chrome): selection fully on the high-DPI monitor
            var r2 = new PxRect(hi.Bounds.X + 463, hi.Bounds.Y + 280, 600, 400); // (2200,-800) on the reference layout
            rep.Check("2", "case-2 rect lies on the high-DPI monitor", hi.Bounds.Contains(r2), $"{r2} in {hi.ShortName} {hi.Bounds}");
            await SelectionCase(host, rep, "2", r2, accent,
                whileShown: s =>
                {
                    CheckPlacement(host, rep);
                    using (var g = new ScreenSample(hi.Bounds))
                    {
                        CheckBorder(rep, "2", g, r2, accent, s.Cursor);
                        CheckCrosshair(rep, s, g, hi, OverlayOn(host, hi).RenderScaling);
                    }
                    if (shots != null)
                    {
                        Grab(hi.Bounds, Path.Combine(shots, "dpi_overlay_selection_display1.png"));
                        Grab(new PxRect(r2.Right - 16, r2.Bottom - 16, 32, 32), Path.Combine(shots, "dpi_edge_zoom12x.png"), zoom: 12);
                    }
                },
                editorChecks: (ed, expected) => CheckEditor(rep, ed, hi, r2, expected, shots));

            // ---- case 3: straddling the DPI boundary (the high-DPI monitor's bottom edge)
            int edgeY = hi.Bounds.Bottom;
            var r3 = new PxRect(hi.Bounds.X + 263, edgeY - 200, 800, 500); // (2000,-200)-(2800,300) on the reference layout
            await SelectionCase(host, rep, "3", r3, accent,
                whileShown: s =>
                {
                    using (var g = new ScreenSample(r3.Inflate(8)))
                    {
                        CheckBorder(rep, "3", g, r3, accent, s.Cursor);
                        rep.Check("3", "right border 1 px at 100 px above the boundary (high DPI)", OnePx(g, r3.Right, edgeY - 100, accent), Probe(g, r3.Right, edgeY - 100));
                        rep.Check("3", "right border 1 px at 100 px below the boundary (100 %)", OnePx(g, r3.Right, edgeY + 100, accent), Probe(g, r3.Right, edgeY + 100));
                        bool across = Enumerable.Range(edgeY - 3, 6).All(y => g.At(r3.Right, y) == accent);
                        rep.Check("3", "right border continuous across the boundary (rows -3..2)", across,
                            string.Join(" ", Enumerable.Range(edgeY - 3, 6).Select(y => $"{y}:#{g.At(r3.Right, y):X6}")));
                    }
                    if (shots != null) Grab(new PxRect(r3.Right - 16, edgeY - 16, 32, 32), Path.Combine(shots, "dpi_boundary_zoom12x.png"), zoom: 12);
                },
                editorChecks: null);

            // ---- case 4: control on the 100 % primary
            var r4 = new PxRect(primary.Bounds.X + (primary.Bounds.Width - 800) / 2, primary.Bounds.Y + (primary.Bounds.Height - 500) / 2, 800, 500);
            await SelectionCase(host, rep, "4", r4, accent,
                whileShown: s =>
                {
                    using var g = new ScreenSample(r4.Inflate(8));
                    CheckBorder(rep, "4", g, r4, accent, s.Cursor);
                },
                editorChecks: null);

            // ---- case 7: snap to our own Settings window on the high-DPI monitor
            await CheckSettingsSnap(host, rep, hi, accent, shots);

            int fails = rep.Items.Count(i => !i.Pass);
            exit = fails > 0 ? Program.ExitFailure : mixedDpi ? Program.ExitOk : ExitPreconditionNotMet;
            Log.Info($"DPI SELFTEST {(fails > 0 ? "FAILED" : mixedDpi ? "PASSED" : "CHECKS PASSED, PRECONDITION NOT MET (no monitor above 100 %)")}: {rep.Items.Count - fails}/{rep.Items.Count} checks passed");
        }
        catch (Exception ex)
        {
            Log.Error("DPI SELFTEST FAILED (exception)", ex);
        }

        var result = new HarnessResult { ["ok"] = exit == Program.ExitOk, ["mixed_dpi_present"] = mixedDpi, ["checks"] = rep.Items.Count, ["failed"] = rep.Items.Count(i => !i.Pass) };
        result["results"] = rep.Items.Select(i => $"{i.Id} {(i.Pass ? "PASS" : "FAIL")} {i.Name}: {i.Detail}").ToList();
        result.WriteTo(host.Options.ChildResult);
        host.Quit(exit);
    }

    // ------------------------------------------------------------------ cases

    private static async Task SelectionCase(AppHost host, Report rep, string id, PxRect rect, uint accent,
        Action<OverlaySession> whileShown, Action<EditorWindow, PixelBuffer>? editorChecks)
    {
        var cap = await BeginCaptureAsync(host, $"selftest-dpi case {id}");
        var session = cap.Session;

        // Drag bottom-right -> top-left so the cursor chrome sits at the top-left corner, away from the right and
        // bottom borders that the pixel checks inspect.
        var br = new PxPoint(rect.Right - 1, rect.Bottom - 1);
        var surface = OverlayOn(host, MonitorLayout.Nearest(session.Monitors, br)).Surface;
        surface.HandleButtonPressed(MouseButton.Left, br);
        session.PointerMoved(rect.Center);
        session.PointerMoved(rect.TopLeft);
        await Task.Delay(300);
        rep.Check(id, "drag rect == requested (physical px)", session.Highlight == rect, $"highlight {session.Highlight} requested {rect}");
        using var expected = session.Frame.CopyRegion(rect);
        whileShown(session);

        await ConfirmAndWaitForEditorAsync(host, () => surface.HandleButtonReleased(MouseButton.Left, rect.TopLeft), $"case {id} editor");
        var ed = host.Editor.Open ?? throw new HarnessException("editor not open");
        await Task.Delay(150);
        editorChecks?.Invoke(ed, expected);

        var report = await WithTimeout(ed.ExecuteAsync(EditorCommand.Save), 15000, "save") ?? throw new HarnessException("save returned no report");
        var saved = report.For(OutputIds.Folder);
        if (saved is { Success: true, Location: { } path })
        {
            RequireInsideProfile(host, path);
            ComparePng(rep, id, path, rect, expected);
        }
        else
        {
            rep.Check(id, "saved PNG size and bytes == frozen frame region", false, "save failed: " + saved?.Error);
        }

        ed.HandleKey(Key.Escape, KeyModifiers.None);
        var result = await WithTimeout(cap.Run, 5000, "pipeline end");
        Require(result.Status == PipelineStatus.EditorClosed, $"case {id}: pipeline ended {result.Status}");
        await Task.Delay(150);
    }

    private static void CheckPlacement(AppHost host, Report rep)
    {
        foreach (var w in host.Overlays.Windows)
        {
            var wr = Dwm.GetWindowRect(w.Hwnd);
            var fb = Dwm.GetFrameBounds(w.Hwnd);
            var cr = Dwm.GetClientScreenRect(w.Hwnd);
            bool ok = wr == w.Monitor.Bounds && fb == w.Monitor.Bounds && cr == w.Monitor.Bounds && Math.Abs(w.RenderScaling - w.Monitor.Scale) < 1e-6;
            rep.Check("1", $"overlay placement {w.Monitor.ShortName} ({w.Monitor.Scale * 100:F0}%)", ok,
                $"window {wr}, frame {fb}, client {cr}, monitor {w.Monitor.Bounds}, RenderScaling {w.RenderScaling} vs {w.Monitor.Scale}");
        }
    }

    /// <summary>Selection border: 1 device px, continuous, on every side (the row/column of the cursor crosshair excluded).</summary>
    private static void CheckBorder(Report rep, string id, ScreenSample g, PxRect r, uint accent, PxPoint cursor)
    {
        int Bad(IEnumerable<PxPoint> pts) => pts.Count(p => g.At(p.X, p.Y) != accent);
        var right = Enumerable.Range(r.Y, r.Height).Where(y => y != cursor.Y).Select(y => new PxPoint(r.Right, y)).ToList();
        var bottom = Enumerable.Range(r.X, r.Width).Where(x => x != cursor.X).Select(x => new PxPoint(x, r.Bottom)).ToList();
        var left = Enumerable.Range(r.Y + 1, r.Height - 1).Select(y => new PxPoint(r.X - 1, y)).ToList();
        var top = Enumerable.Range(r.X + 1, r.Width - 1).Select(x => new PxPoint(x, r.Y - 1)).ToList();
        int bR = Bad(right), bB = Bad(bottom), bL = Bad(left), bT = Bad(top);
        rep.Check(id, "border continuous (accent on every border pixel)", bR + bB + bL + bT == 0,
            $"non-accent pixels: right {bR}/{right.Count}, bottom {bB}/{bottom.Count}, left {bL}/{left.Count}, top {bT}/{top.Count}");
        int my = r.Y + r.Height / 2, mx = r.X + r.Width / 2;
        bool thick = OnePx(g, r.Right, my, accent) && OnePxV(g, mx, r.Bottom, accent) && OnePx(g, r.X - 1, my + 7, accent) && OnePxV(g, mx + 7, r.Y - 1, accent);
        rep.Check(id, "border exactly 1 device px thick (4 sides)", thick,
            $"right {Probe(g, r.Right, my)}; bottom {ProbeV(g, mx, r.Bottom)}; left {Probe(g, r.X - 1, my + 7)}; top {ProbeV(g, mx + 7, r.Y - 1)}");
    }

    /// <summary>Crosshair lines are one device pixel: the cursor row/column is brightened, its neighbours are the plain dim.</summary>
    private static void CheckCrosshair(Report rep, OverlaySession s, ScreenSample g, MonitorInfo mon, double windowScaling)
    {
        var c = s.Cursor;
        int okH = 0, totH = 0, okV = 0, totV = 0;
        for (int x = mon.Bounds.X + 40; x < c.X - 260; x += 23) // dimmed area left of the selection, away from the magnifier
        {
            totH++;
            if (Brightened(g, s, x, c.Y) && IsDim(g, s, x, c.Y - 1) && IsDim(g, s, x, c.Y + 1)) okH++;
        }
        for (int y = mon.Bounds.Y + 40; y < c.Y - 40; y += 23) // dimmed area above the selection
        {
            totV++;
            if (Brightened(g, s, c.X, y) && IsDim(g, s, c.X - 1, y) && IsDim(g, s, c.X + 1, y)) okV++;
        }
        rep.Check("6", "crosshair 1 device px on the high-DPI monitor", totH > 0 && totV > 0 && okH == totH && okV == totV,
            $"horizontal {okH}/{totH} samples, vertical {okV}/{totV} samples (line pixel brightened, neighbours = 55% dim of the frozen frame, tolerance 3)");
        double scale = windowScaling;
        int zoom = Math.Max(8, (int)Math.Round(8 * scale));
        rep.Check("6", "magnifier/readout scale with DPI", Math.Abs(scale - mon.Scale) < 1e-6 && zoom == (int)Math.Round(8 * mon.Scale),
            $"magnifier {zoom} device px per source px x 15 = {zoom * 15} device px ({zoom * 15 / scale:F0} DIP); readout text 13/11 DIP = {13 * scale:F1}/{11 * scale:F1} device px; lines/borders stay 1 device px");
    }

    private static void CheckEditor(Report rep, EditorWindow ed, MonitorInfo hi, PxRect rect, PixelBuffer expected, string? shots)
    {
        var frame = Dwm.GetFrameBounds(ed.Hwnd);
        var client = Dwm.GetClientScreenRect(ed.Hwnd);
        var mon = MonitorLayout.Dominant(Monitors.Enumerate(), frame);
        rep.Check("5", "editor opened on the high-DPI monitor", mon?.DeviceName == hi.DeviceName, $"editor frame {frame} on {mon?.ShortName}");
        rep.Check("5", "editor RenderScaling == monitor scale", Math.Abs(ed.RenderScaling - hi.Scale) < 1e-6, $"RenderScaling {ed.RenderScaling}");
        rep.Check("5", "on-screen image rect == selection (physical)", client.Size == rect.Size,
            $"client {client}; view 1:1={ed.View.IsOneToOne}, k={ed.View.DevicePixelsPerImagePixel:F4}, view {ed.View.ViewRect}");
        // Pixel-exact: the composed editor client equals the frozen crop (inset 12 px skips the DWM-rounded corners
        // and, at 150 %, the DWM border tint over the outermost client pixels).
        const int inset = 12;
        using (var g = new ScreenSample(client))
        {
            long diff = 0, n = 0;
            for (int y = inset; y < client.Height - inset; y++)
            {
                for (int x = inset; x < client.Width - inset; x++)
                {
                    n++;
                    if (g.At(client.X + x, client.Y + y) != (expected.GetPixel(x, y) & 0xFFFFFF)) diff++;
                }
            }
            rep.Check("5", "editor shows the crop 1:1 (screen pixels == frozen pixels)", diff == 0, $"{diff} of {n} interior pixels differ");
        }
        var tb = ed.Toolbar;
        var tbFrame = Dwm.GetFrameBounds(ed.ToolbarHwnd);
        double expectH = tb.Bounds.Height * hi.Scale;
        rep.Check("5", "toolbar chrome scales with the monitor", Math.Abs(tb.RenderScaling - hi.Scale) < 1e-6 && Math.Abs(tbFrame.Height - expectH) <= 3,
            $"toolbar RenderScaling {tb.RenderScaling}, {tb.Bounds.Width:F0}x{tb.Bounds.Height:F0} DIP -> frame {tbFrame.Width}x{tbFrame.Height} physical (expected ~{tb.Bounds.Width * hi.Scale:F0}x{expectH:F0})");
        // Phase 2: the toolbar grew (tools, palette, stroke sizes); it must still fit and scale at high DPI.
        var workArea = hi.WorkArea;
        rep.Check("5", "toolbar fully inside the monitor's work area", workArea.Contains(tbFrame), $"toolbar {tbFrame}, work area {workArea}");
        rep.Check("5", "toolbar does not cover the editor", !tbFrame.Intersects(frame), $"toolbar {tbFrame}, editor {frame}");
        // Phase 3: the layout follows the work area. 150 % here: one row fits; a 1024 DIP work area (a small laptop at
        // 125 %+) gets two rows, narrow enough, with every command still present and visible.
        double workDip = workArea.Width / hi.Scale;
        bool oneRowHere = !tb.IsCompact && !tb.NeedsCompact(workDip) && tbFrame.Width / hi.Scale + 2 * EditorToolbar.EdgeMargin <= workDip + 2;
        rep.Check("5", "toolbar layout fits the high-DPI work area", oneRowHere,
            $"{(tb.IsCompact ? "two rows" : "one row")}, {tbFrame.Width / hi.Scale:F0} DIP wide on a {workDip:F0} DIP work area");
        double full = tb.FullWidth, compact = tb.MeasureWidth(compact: true);
        var commands = tb.AllCommands();
        bool shown = tb.AllCommandsShown(compact: true) && tb.AllCommandsShown(compact: false);
        bool fits1024 = tb.NeedsCompact(1024) && compact + 2 * EditorToolbar.EdgeMargin <= 1024 && !tb.NeedsCompact(1707) && commands.Count == 29 && shown;
        rep.Check("5", "toolbar fits a 1024 DIP work area (two rows, nothing dropped)", fits1024,
            $"one row {full:F0} DIP (needs {full + 2 * EditorToolbar.EdgeMargin:F0}), two rows {compact:F0} DIP; compact at 1024: {tb.NeedsCompact(1024)}, at 1707: {tb.NeedsCompact(1707)}; {commands.Count} commands, all on a visible row in both layouts {shown}");
        if (ed.Controller is { } c && tb.ButtonFor(c.ActiveTool) is { } button)
        {
            double phys = button.Bounds.Height * tb.RenderScaling;
            rep.Check("5", "tool buttons 36 DIP high in physical px, active tool marked", Math.Abs(phys - 36 * hi.Scale) < 1 && button.IsChecked == true,
                $"{c.ActiveTool.Id} button {button.Bounds.Width:F0}x{button.Bounds.Height:F0} DIP = {phys:F1} px (want {36 * hi.Scale:F1}), checked {button.IsChecked}");
        }
        else
        {
            rep.Check("5", "tool buttons 36 DIP high in physical px, active tool marked", false, "no active tool button");
        }
        if (shots != null)
        {
            var all = frame.Union(tbFrame).Inflate(32);
            Grab(all, Path.Combine(shots, "dpi_editor_display1.png"));
        }
    }

    private static async Task CheckSettingsSnap(AppHost host, Report rep, MonitorInfo hi, uint accent, string? shots)
    {
        var w = host.ShowSettings(activate: false, onMonitor: hi);
        await Task.Delay(1800); // let Mica settle
        var hwnd = w.Hwnd;
        var fb = Dwm.GetFrameBounds(hwnd);
        var mon = MonitorLayout.Dominant(Monitors.Enumerate(), fb);
        rep.Check("7", "settings opened on the high-DPI monitor at its scale", mon?.DeviceName == hi.DeviceName && Math.Abs(w.RenderScaling - hi.Scale) < 1e-6,
            $"frame {fb} on {mon?.ShortName}, RenderScaling {w.RenderScaling}, {w.Bounds.Width:F0}x{w.Bounds.Height:F0} DIP, ActualTransparencyLevel {w.ActualTransparencyLevel}");
        rep.Check("7", "settings backdrop (Mica) at high DPI", w.ActualTransparencyLevel == WindowTransparencyLevel.Mica, $"ActualTransparencyLevel {w.ActualTransparencyLevel}");
        if (shots != null) Grab(fb.Inflate(24), Path.Combine(shots, "dpi_settings_display1.png"));

        var cap = await BeginCaptureAsync(host, "selftest-dpi case 7", includeOwnWindows: true);
        var session = cap.Session;
        var snap = session.Windows.FirstOrDefault(s => s.Handle == hwnd);
        rep.Check("7", "snap rect == DWMWA_EXTENDED_FRAME_BOUNDS", snap != null && snap.Rect == fb, $"snap {snap?.Rect} vs frame bounds {fb}");
        var p = new PxPoint(fb.X + fb.Width / 3, fb.Y + fb.Height / 2);
        session.PointerMoved(p);
        await Task.Delay(300);
        rep.Check("7", "hover highlight == settings frame bounds", session.Highlight == fb, $"highlight {session.Highlight}");
        using (var g = new ScreenSample(fb.Inflate(8)))
        {
            int bad = Enumerable.Range(fb.Y, fb.Height).Where(y => y != p.Y).Count(y => g.At(fb.Right, y) != accent)
                    + Enumerable.Range(fb.X, fb.Width).Where(x => x != p.X).Count(x => g.At(x, fb.Bottom) != accent);
            rep.Check("7", "snap highlight border drawn 1 px around it", bad == 0 && OnePx(g, fb.Right, fb.Y + fb.Height / 4, accent),
                $"{bad} non-accent pixels on right+bottom border; probe {Probe(g, fb.Right, fb.Y + fb.Height / 4)}");
        }
        session.Cancel();
        var result = await WithTimeout(cap.Run, 5000, "cancel");
        Require(result.Status == PipelineStatus.Cancelled, $"case 7: pipeline ended {result.Status}");
        w.Close();
    }

    private static void ComparePng(Report rep, string id, string path, PxRect rect, PixelBuffer expected)
    {
        using var png = PngDecoder.Decode(path);
        bool sizeOk = png.Size == rect.Size;
        long diff = sizeOk ? png.CountDifferentPixels(expected) : -1;
        rep.Check(id, "saved PNG size and bytes == frozen frame region", sizeOk && diff == 0,
            $"{Path.GetFileName(path)} {png.Size} (want {rect.Size}), {diff} differing pixels");
    }

    // ------------------------------------------------------------------ pixel helpers

    private static bool OnePx(ScreenSample g, int x, int y, uint accent) => g.At(x, y) == accent && g.At(x - 1, y) != accent && g.At(x + 1, y) != accent;

    private static bool OnePxV(ScreenSample g, int x, int y, uint accent) => g.At(x, y) == accent && g.At(x, y - 1) != accent && g.At(x, y + 1) != accent;

    private static string Probe(ScreenSample g, int x, int y) => $"x{x - 1}..{x + 1}@y{y}: #{g.At(x - 1, y):X6} #{g.At(x, y):X6} #{g.At(x + 1, y):X6}";

    private static string ProbeV(ScreenSample g, int x, int y) => $"y{y - 1}..{y + 1}@x{x}: #{g.At(x, y - 1):X6} #{g.At(x, y):X6} #{g.At(x, y + 1):X6}";

    private static (int R, int G, int B) Split(uint c) => ((int)(c >> 16 & 255), (int)(c >> 8 & 255), (int)(c & 255));

    private static bool Near(int a, int b) => Math.Abs(a - b) <= 3;

    private static bool IsDim(ScreenSample g, OverlaySession s, int x, int y)
    {
        var (r, gg, b) = Split(s.Frame.PixelAt(x, y));
        var (rr, rg, rb) = Split(g.At(x, y));
        return Near(rr, r * 115 / 255) && Near(rg, gg * 115 / 255) && Near(rb, b * 115 / 255);
    }

    private static bool Brightened(ScreenSample g, OverlaySession s, int x, int y)
    {
        var (r, gg, b) = Split(s.Frame.PixelAt(x, y));
        static int D(int v)
        {
            int d = v * 115 / 255;
            return d + (255 - d) * 110 / 255;
        }
        var (rr, rg, rb) = Split(g.At(x, y));
        return Near(rr, D(r)) && Near(rg, D(gg)) && Near(rb, D(b));
    }
}
