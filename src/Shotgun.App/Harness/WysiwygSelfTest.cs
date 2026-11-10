using Avalonia.Input;
using Shotgun.App.Editor;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Pipeline;
using Shotgun.Platform.Windows;
using Shotgun.Platform.Windows.Capture;
using Shotgun.Rendering;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --selftest-wysiwyg (V1.md 3.4): on the 100 % primary and on the high-DPI monitor, open the editor 1:1 on a 720 x 420
/// selection, draw one of every annotation type through the tools, read the editor's own client area back from the
/// composed desktop, and compare it with the exported PNG pixel for pixel. Then crop and compare the crop again.
/// Each comparison is made twice: with DWM corner rounding off on our window (only the DWM border ring, the outermost
/// client pixel that DWM tints at 150 %, is excluded; this pass decides the exit code) and, for information, as
/// shipped with rounded corners (ring and corner squares excluded). DWM's rounded-window composition also touches a
/// pixel outside our bitmap now and then (FRICTION P2-11, P5-16), so that pass is logged, not gated. Everything is
/// counted and reported. The toolbar is cloaked during the read-back (its shadow falls on the image).
/// Exit 0 = 0 differing pixels everywhere; 3 = passed but no monitor above 100 %; 1 = differences or an error.
/// Pass --synthetic-frame for a reproducible capture whose evidence images (--shots-dir) are safe to commit.
/// </summary>
internal static class WysiwygSelfTest
{
    private static readonly PxSize Selection = new(720, 420);

    /// <param name="Gating">Decides the exit code (square corners). The as-shipped rounded pass is informational: DWM
    /// composites a stray pixel outside our bitmap now and then (FRICTION P2-11, P5-16).</param>
    private sealed record Comparison(string Monitor, string Stage, long Compared, long Differing, long Excluded, long ExcludedDiffering, int MaxChannelDelta, bool Gating);

    public static async Task RunAsync(AppHost host)
    {
        var results = new List<Comparison>();
        int exit = Program.ExitFailure;
        bool mixed = false;
        string? error = null;
        string? shots = host.Options.ShotsDir;
        if (shots != null) Directory.CreateDirectory(shots);
        try
        {
            var mons = Monitors.Enumerate();
            var primary = MonitorLayout.Primary(mons);
            var hi = mons.FirstOrDefault(m => m.Dpi != 96);
            mixed = hi != null;
            var targets = hi != null ? new[] { primary, hi } : [primary];
            if (!mixed) Log.Warn("wysiwyg: PRECONDITION NOT MET: no monitor above 100 %; only the primary is checked");
            foreach (var mon in targets)
            {
                results.AddRange(await RunOnMonitorAsync(host, mon, shots));
            }
            bool clean = results.Where(c => c.Gating).All(c => c.Differing == 0) && results.Any(c => c.Gating);
            exit = !clean ? Program.ExitFailure : mixed ? Program.ExitOk : DpiSelfTest.ExitPreconditionNotMet;
            Log.Info($"WYSIWYG SELFTEST {(clean ? "PASSED" : "FAILED")}: " + string.Join("; ", results.Where(c => c.Gating).Select(c => $"{c.Monitor} {c.Stage}: {c.Differing} of {c.Compared} differ")));
        }
        catch (Exception ex)
        {
            error = ex.ToString();
            Log.Error("WYSIWYG SELFTEST FAILED (exception)", ex);
        }
        var r = new HarnessResult
        {
            ["ok"] = exit == Program.ExitOk,
            ["mixed_dpi_present"] = mixed,
            ["capture_backend"] = host.CaptureBackend.Name,
            ["error"] = error,
        };
        r["results"] = results.Select(c => $"{(c.Gating ? "" : "(informational) ")}{c.Monitor} {c.Stage}: {c.Differing} differing of {c.Compared} compared pixels (excluded {c.Excluded} px, {c.ExcludedDiffering} of them differ); max channel delta {c.MaxChannelDelta}").ToList();
        r.WriteTo(host.Options.ChildResult);
        host.Quit(exit);
    }

    private static async Task<List<Comparison>> RunOnMonitorAsync(AppHost host, MonitorInfo mon, string? shots)
    {
        var list = new List<Comparison>();
        string tag = $"{mon.ShortName} {mon.Scale * 100:F0}%";
        var cap = await BeginCaptureAsync(host, $"wysiwyg {mon.ShortName}");
        var rect = new PxRect(mon.Bounds.X + (mon.Bounds.Width - Selection.Width) / 2, mon.Bounds.Y + (mon.Bounds.Height - Selection.Height) / 2, Selection.Width, Selection.Height);
        await ConfirmAndWaitForEditorAsync(host, () => cap.Session.Confirm(rect), $"wysiwyg editor on {mon.ShortName}");
        var ed = host.Editor.Open ?? throw new HarnessException("editor not open");
        Require(ed.View.IsOneToOne, $"{tag}: editor not 1:1 (k={ed.View.DevicePixelsPerImagePixel})");
        Require(Math.Abs(ed.RenderScaling - mon.Scale) < 1e-6, $"{tag}: editor RenderScaling {ed.RenderScaling}, monitor {mon.Scale}");
        var d = new EditorDriver(ed);

        d.DrawEverything();
        d.Tool('V');
        d.C.ClearSelection();
        list.AddRange(await CompareAsync(ed, d, mon, tag, "full image", shots));

        d.Tool('C');
        d.Drag(24, 20, Selection.Width - 30, Selection.Height - 26);
        Require(d.Doc.Crop != new PxRect(PxPoint.Origin, Selection), "crop did not change");
        d.Tool('V');
        d.C.ClearSelection();
        list.AddRange(await CompareAsync(ed, d, mon, tag, $"crop {d.Doc.Crop}", shots));

        if (shots != null) await GrabChromeAsync(ed, d, mon, shots);

        Require(ed.HandleKey(Key.Escape, KeyModifiers.None) && ed.IsConfirmShown, "Esc with edits should ask first");
        if (shots != null)
        {
            await d.FrameAsync();
            await Task.Delay(250);
            Grab(Dwm.GetClientScreenRect(ed.Hwnd), Path.Combine(shots, $"ui_{mon.Scale * 100:F0}_discard_banner.png"));
        }
        ed.HandleKey(Key.Escape, KeyModifiers.None);
        var result = await WithTimeout(cap.Run, 5000, "pipeline end");
        Require(result.Status == PipelineStatus.EditorClosed, $"pipeline ended {result.Status}");
        await Task.Delay(150);
        return list;
    }

    /// <summary>
    /// UI evidence for a human reviewer (--shots-dir): the toolbar, a selected annotation with its handles, the crop
    /// frame. The toolbar is acrylic (a blur of whatever is behind it), so these images stay local.
    /// </summary>
    private static async Task GrabChromeAsync(EditorWindow ed, EditorDriver d, MonitorInfo mon, string shots)
    {
        string scale = $"{mon.Scale * 100:F0}";
        var rect = d.Doc.Annotations.OfType<RectangleAnnotation>().First();
        d.Tool('V');
        d.C.Selection = rect.Id;
        await d.FrameAsync();
        await Task.Delay(400);
        Grab(Dwm.GetClientScreenRect(ed.Hwnd), Path.Combine(shots, $"ui_{scale}_selection.png"));
        Grab(Dwm.GetFrameBounds(ed.ToolbarHwnd).Inflate(2), Path.Combine(shots, $"ui_{scale}_toolbar.png"));
        d.Tool('C');
        await d.FrameAsync();
        await Task.Delay(250);
        Grab(Dwm.GetClientScreenRect(ed.Hwnd), Path.Combine(shots, $"ui_{scale}_crop_mode.png"));
        d.Tool('T');
        d.Click(40, 360);
        d.Type("Typing\u2026");
        await d.FrameAsync();
        await Task.Delay(100);
        Grab(Dwm.GetClientScreenRect(ed.Hwnd), Path.Combine(shots, $"ui_{scale}_typing.png"));
        d.Key(Key.Enter);
        d.Tool('V');
        d.C.ClearSelection();
        await d.FrameAsync();
    }

    private static async Task<List<Comparison>> CompareAsync(EditorWindow ed, EditorDriver d, MonitorInfo mon, string tag, string stage, string? shots)
    {
        var list = new List<Comparison>();
        var session = d.C.Session;
        Require(d.C.TextEdit == null && !d.C.IsDragging && d.C.Selection == null && !ed.IsConfirmShown, "chrome would be on the image");
        // The exported PNG, exactly as Copy / Save / Done deliver it.
        var encoded = await session.EncodeAsync();
        using var png = PngDecoder.Decode(encoded.Bytes.Span);
        var crop = session.Document.Crop;
        Require(png.Size == crop.Size, $"export {png.Size} != crop {crop.Size}");

        Dwm.Cloak(ed.ToolbarHwnd, true);
        try
        {
            // Pass 1, DWM corner rounding off on our editor window (a per-window attribute): DWM still draws its
            // border over the outermost client pixel ring at 150 %; that ring is all we exclude.
            // Pass 2, as shipped (rounded), informational: DWM's corner treatment touches pixels near the corners, and
            // now and then one more pixel elsewhere (FRICTION P2-11, P5-16); corner squares (two radii) are excluded and
            // everything is counted and logged, but only pass 1 decides the exit code.
            foreach (bool rounded in new[] { false, true })
            {
                Dwm.SetCornerPreference(ed.Hwnd, rounded ? CornerPreference.Round : CornerPreference.DoNotRound);
                await d.FrameAsync();
                Dwm.Flush();
                await Task.Delay(150);
                Dwm.Flush();

                // Where the crop is on screen: client origin + view offset (whole device pixels at 1:1) + crop offset.
                var client = Dwm.GetClientScreenRect(ed.Hwnd);
                var off = ed.View.ImageOffsetDevice;
                var screen = new PxRect(client.X + off.X + crop.X, client.Y + off.Y + crop.Y, crop.Width, crop.Height);
                using var grab = ScreenReader.Grab(screen);
                int corner = rounded ? (int)Math.Ceiling(16 * mon.Scale) : 0; // two corner radii (8 DIP each)
                long compared = 0, diff = 0, excluded = 0, exDiff = 0;
                int maxDelta = 0;
                var where = new List<string>();
                for (int y = 0; y < crop.Height; y++)
                {
                    int cy = off.Y + crop.Y + y;
                    for (int x = 0; x < crop.Width; x++)
                    {
                        int cx = off.X + crop.X + x;
                        bool ring = cx == 0 || cy == 0 || cx == client.Width - 1 || cy == client.Height - 1;
                        bool inCorner = (cx < corner || cx >= client.Width - corner) && (cy < corner || cy >= client.Height - corner);
                        uint a = grab.GetPixel(x, y) & 0xFFFFFF, b = png.GetPixel(x, y) & 0xFFFFFF;
                        bool differs = a != b;
                        if (ring || inCorner)
                        {
                            excluded++;
                            if (differs) exDiff++;
                            continue;
                        }
                        compared++;
                        if (!differs) continue;
                        diff++;
                        if (where.Count < 12) where.Add($"({cx},{cy}) screen {a:X6} export {b:X6}");
                        for (int sh = 0; sh < 24; sh += 8) maxDelta = Math.Max(maxDelta, Math.Abs((int)((a >> sh) & 255) - (int)((b >> sh) & 255)));
                    }
                }
                string mode = rounded ? "rounded corners (as shipped), ring + corner squares excluded" : "square corners, DWM ring excluded";
                Log.Info($"WYSIWYG {tag} {stage}, {mode}: screen {screen} vs export {png.Size}: {diff} of {compared} pixels differ (max delta {maxDelta}); excluded {excluded} px, {exDiff} of them differ" +
                         (where.Count > 0 ? $"; client {client.Size}, corner squares {corner} px; differing at (client px) {string.Join(", ", where)}" : ""));
                list.Add(new Comparison(tag, $"{stage}, {mode}", compared, diff, excluded, exDiff, maxDelta, Gating: !rounded));
                if (shots != null)
                {
                    string slug = $"wysiwyg_{mon.Scale * 100:F0}_{(stage.StartsWith("crop", StringComparison.Ordinal) ? "crop" : "full")}{(rounded ? "" : "_square")}";
                    File.WriteAllBytes(Path.Combine(shots, slug + "_screen.png"), PngEncoder.EncodeBytes(grab, PngEncoder.DefaultOptions));
                    if (rounded) File.WriteAllBytes(Path.Combine(shots, slug + "_export.png"), encoded.Bytes.ToArray());
                }
            }
            return list;
        }
        finally
        {
            Dwm.SetCornerPreference(ed.Hwnd, CornerPreference.Round);
            Dwm.Cloak(ed.ToolbarHwnd, false);
        }
    }
}
