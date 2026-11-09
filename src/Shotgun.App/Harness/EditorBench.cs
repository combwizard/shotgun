using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Input;
using Shotgun.App.Editor;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --bench-editor FILE: how editor updates scale with the image. Opens the real editor window (DWM-composed, on the
/// primary) on synthetic captures of 800 x 500 and 3840 x 2160, drives the tools in-process and times, per update:
/// the synchronous UI-thread work (re-rendering the changed tiles of the canvas through Shotgun.Rendering, copying
/// them into the displayed bitmap) and the time until the compositor has rendered the frame. A full render of the
/// same 4K scene is timed for comparison. Writes JSON; exits 0.
/// </summary>
internal static class EditorBench
{
    private const int Samples = 15;

    public static async Task RunAsync(AppHost host)
    {
        var json = new JsonObject
        {
            ["generated_local"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["samples_per_case"] = Samples,
            ["tile_px"] = Rendering.SkiaImageRenderer.Tile,
            ["notes"] = "sync_ms = UI thread: re-render changed tiles + copy into the displayed bitmap; frame_ms = input handled -> compositor rendered the frame. Medians (p90 in brackets).",
        };
        int exit = Program.ExitFailure;
        try
        {
            foreach (var size in new[] { new PxSize(800, 500), new PxSize(3840, 2160) })
            {
                json[$"{size.Width}x{size.Height}"] = await BenchSizeAsync(host, size);
            }
            exit = Program.ExitOk;
        }
        catch (Exception ex)
        {
            json["error"] = ex.ToString();
            Log.Error("editor bench failed", ex);
        }
        var path = Path.GetFullPath(host.Options.BenchEditorOut!);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Log.Info($"editor bench written to {path}");
        host.Quit(exit);
    }

    private static async Task<JsonObject> BenchSizeAsync(AppHost host, PxSize size)
    {
        var mon = Core.Geometry.MonitorLayout.Primary(host.CurrentMonitors);
        var pixels = TestPattern.Create(new PxRect(PxPoint.Origin, size));
        var request = new CaptureRequest("bench", Timing.Now, Automated: true);
        var selection = new PxRect(mon.Bounds.TopLeft, size);
        var capture = new CaptureResult(pixels, selection, mon, host.CurrentMonitors, DateTimeOffset.Now, "bench", request) { ConfirmedTimestamp = Timing.Now };
        var context = new CaptureContext(capture.CapturedAt, selection, mon, 1, "bench");
        using var session = new EditorSession(capture, host.Renderer, host.Encoder, new OutputStage([]), context);
        using var cts = new CancellationTokenSource();
        long t0 = Timing.Now;
        var presented = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPresented(double a, double b) => presented.TrySetResult();
        host.Editor.EditorPresented += OnPresented;
        var edit = host.Editor.EditAsync(session, cts.Token);
        await WithTimeout(presented.Task, 10000, "bench editor presented");
        host.Editor.EditorPresented -= OnPresented;
        double openMs = Timing.Ms(t0, Timing.Now);
        var ed = host.Editor.Open ?? throw new HarnessException("bench editor not open");
        var d = new EditorDriver(ed);
        var o = new JsonObject { ["open_to_on_screen_ms"] = Math.Round(openMs, 1), ["zoom"] = Math.Round(ed.View.DevicePixelsPerImagePixel, 3) };
        double W = size.Width, H = size.Height;
        var rng = new Random(5);

        // Drag previews: each pointer move re-renders the changed tiles and shows the frame.
        o["rect_small_preview"] = await TimeAsync(d, session, "R", i => (0.1 * W + i * 7, 0.1 * H, 0.1 * W + 200 + i * 7, 0.1 * H + 150));
        o["rect_large_preview"] = await TimeAsync(d, session, "R", i => (0.05 * W, 0.05 * H, 0.85 * W - i * 9, 0.85 * H - i * 5));
        o["ellipse_large_preview"] = await TimeAsync(d, session, "E", i => (0.1 * W, 0.1 * H, 0.9 * W - i * 9, 0.9 * H - i * 5));
        if (!ed.View.IsOneToOne)
        {
            ed.View.ZoomToActual();
            await d.FrameAsync();
            o["ellipse_large_preview_at_100_percent"] = await TimeAsync(d, session, "E", i => (0.3 * W, 0.3 * H, 0.6 * W - i * 9, 0.6 * H - i * 5));
            ed.View.ZoomToFit();
            await d.FrameAsync();
        }
        o["arrow_preview"] = await TimeAsync(d, session, "A", i => (0.8 * W, 0.8 * H, 0.2 * W + i * 11, 0.3 * H));
        o["pixelate_preview"] = await TimeAsync(d, session, "X", i => (0.4 * W, 0.4 * H, 0.4 * W + 0.25 * W + i * 5, 0.4 * H + 0.25 * H));
        o["highlighter_preview"] = await TimeAsync(d, session, "H", i => (0.2 * W, 0.6 * H, 0.7 * W + i * 6, 0.65 * H));

        // The first cases run right after the editor opened; repeated here to separate warm-up from shape cost.
        o["rect_small_preview_again"] = await TimeAsync(d, session, "R", i => (0.5 * W + i * 7, 0.6 * H, 0.5 * W + 200 + i * 7, 0.6 * H + 150));
        o["rect_large_preview_again"] = await TimeAsync(d, session, "R", i => (0.06 * W, 0.06 * H, 0.86 * W - i * 9, 0.86 * H - i * 5));

        // Pen: one long stroke; each sample extends it (only the tail is re-rendered).
        d.Tool('P');
        var pen = new List<(double Sync, double Frame, long Px)>();
        var p0 = new PointD(0.1 * W, 0.5 * H);
        d.View.HandlePointer(PointerAction.Down, d.View.ViewFromImage(p0), ToolModifiers.None);
        for (int i = 1; i <= 120; i++)
        {
            var p = new PointD(0.1 * W + i * 0.006 * W, 0.5 * H + 0.15 * H * Math.Sin(i / 9.0));
            long a = Timing.Now;
            d.View.HandlePointer(PointerAction.Move, d.View.ViewFromImage(p), ToolModifiers.None);
            double sync = Timing.Ms(a, Timing.Now);
            await d.FrameAsync();
            pen.Add((sync, Timing.Ms(a, Timing.Now), session.LastUpdate.Pixels));
        }
        d.View.HandlePointer(PointerAction.Up, d.View.ViewFromImage(new PointD(0.82 * W, 0.5 * H)), ToolModifiers.None);
        o["pen_stroke_sample"] = Stats(pen.Skip(20).ToList());

        // Text: typing into a text annotation.
        d.Tool('T');
        d.Click(0.3 * W, 0.3 * H);
        var typing = new List<(double, double, long)>();
        foreach (char ch in "The quick brown fox jumps")
        {
            long a = Timing.Now;
            d.Type(ch.ToString());
            double sync = Timing.Ms(a, Timing.Now);
            await d.FrameAsync();
            typing.Add((sync, Timing.Ms(a, Timing.Now), session.LastUpdate.Pixels));
        }
        d.Key(Key.Enter);
        o["text_keystroke"] = Stats(typing);

        // Undo / redo of a large rectangle, and moving a large ellipse.
        var undo = new List<(double, double, long)>();
        for (int i = 0; i < Samples; i++)
        {
            long a = Timing.Now;
            d.C.Undo();
            double sync = Timing.Ms(a, Timing.Now);
            await d.FrameAsync();
            undo.Add((sync, Timing.Ms(a, Timing.Now), session.LastUpdate.Pixels));
            d.C.Redo();
            await d.FrameAsync();
        }
        o["undo_last_edit"] = Stats(undo);

        // Full render of the final 4K scene (what a non-incremental editor would pay per update).
        var full = new List<double>();
        for (int i = 0; i < 5; i++)
        {
            long a = Timing.Now;
            using var img = ImageComposer.RenderFinal(host.Renderer, new RenderScene(session.Capture.Pixels, session.Document.Annotations, session.UnitScale), new PxRect(PxPoint.Origin, size));
            full.Add(Timing.Ms(a, Timing.Now));
        }
        o["full_render_ms_median"] = Math.Round(Median(full) ?? 0, 2);
        o["annotations"] = session.Document.Annotations.Count;

        // Export of the final image (encode once).
        long e0 = Timing.Now;
        await session.EncodeAsync();
        o["encode_png_ms"] = Math.Round(Timing.Ms(e0, Timing.Now), 1);

        cts.Cancel();
        await WithTimeout(edit, 5000, "bench editor closed");
        await Task.Delay(200);
        Log.Info($"editor bench {size}: {o.ToJsonString()}");
        return o;
    }

    /// <summary>Drags one shape and times every pointer move after the first few (preview updates), then commits.</summary>
    private static async Task<JsonObject> TimeAsync(EditorDriver d, EditorSession session, string tool, Func<int, (double X0, double Y0, double X1, double Y1)> at)
    {
        d.Tool(tool[0]);
        var (x0, y0, _, _) = at(0);
        d.View.HandlePointer(PointerAction.Down, d.View.ViewFromImage(new PointD(x0, y0)), ToolModifiers.None);
        var samples = new List<(double Sync, double Frame, long Px)>();
        for (int i = 0; i < Samples + 3; i++)
        {
            var (_, _, x1, y1) = at(i);
            long a = Timing.Now;
            d.View.HandlePointer(PointerAction.Move, d.View.ViewFromImage(new PointD(x1, y1)), ToolModifiers.None);
            double sync = Timing.Ms(a, Timing.Now);
            await d.FrameAsync();
            if (i >= 3) samples.Add((sync, Timing.Ms(a, Timing.Now), session.LastUpdate.Pixels));
        }
        var (_, _, ex, ey) = at(Samples + 2);
        long c0 = Timing.Now;
        d.View.HandlePointer(PointerAction.Up, d.View.ViewFromImage(new PointD(ex, ey)), ToolModifiers.None);
        double commitSync = Timing.Ms(c0, Timing.Now);
        await d.FrameAsync();
        var o = Stats(samples);
        o["commit_sync_ms"] = Math.Round(commitSync, 2);
        o["commit_frame_ms"] = Math.Round(Timing.Ms(c0, Timing.Now), 2);
        return o;
    }

    private static JsonObject Stats(IReadOnlyList<(double Sync, double Frame, long Px)> s)
    {
        static double P90(IEnumerable<double> v)
        {
            var a = v.Order().ToArray();
            return a.Length == 0 ? 0 : a[Math.Min(a.Length - 1, (int)Math.Ceiling(a.Length * 0.9) - 1)];
        }
        return new JsonObject
        {
            ["sync_ms"] = $"{Median(s.Select(x => x.Sync).ToList()):F2} [{P90(s.Select(x => x.Sync)):F2}]",
            ["frame_ms"] = $"{Median(s.Select(x => x.Frame).ToList()):F2} [{P90(s.Select(x => x.Frame)):F2}]",
            ["rerendered_px_median"] = (long)(Median(s.Select(x => (double)x.Px).ToList()) ?? 0),
        };
    }
}
