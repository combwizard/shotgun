using Shotgun.Core.Capture;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Core.Pipeline;
using Shotgun.Core.Settings;

namespace Shotgun.Core.Tests;

public sealed class PipelineTests
{
    private static readonly MonitorInfo Mon = MonitorLayoutTests.Reference[0];

    // ------------------------------------------------------------------ fakes

    private sealed class FakeSource(bool cancel = false) : ICaptureSource
    {
        public string Id => "fake";

        public int Calls { get; private set; }

        public Task<CaptureResult?> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            if (cancel) return Task.FromResult<CaptureResult?>(null);
            var px = PixelBuffer.Allocate(new PxSize(4, 3));
            px.Fill(new PxRect(0, 0, 4, 3), 0xFF336699);
            px.IsOpaque = true;
            var r = new CaptureResult(px, new PxRect(10, 20, 4, 3), Mon, MonitorLayoutTests.Reference, DateTimeOffset.Now, Id, request);
            return Task.FromResult<CaptureResult?>(r);
        }
    }

    /// <summary>Copies the source (the real renderer does the same for an un-annotated image).</summary>
    private sealed class CopyRenderer : IImageRenderer
    {
        public int Calls { get; private set; }

        public void RenderRegion(RenderScene scene, PixelBuffer canvas, PxRect region)
        {
            Calls++;
            scene.Source.CopyTo(region, canvas, region.TopLeft);
        }

        public IReadOnlyList<PxRect> Footprint(Annotation annotation, double unitScale) => [new PxRect(0, 0, 4, 3)];

        public IReadOnlyList<PxRect>? ChangeFootprint(Annotation before, Annotation after, double unitScale) => null;

        public int TileSize => 64;
    }

    private sealed class CountingEncoder : IImageEncoder
    {
        private int _calls;

        public int Calls => _calls;

        public string FileExtension => ".png";

        public EncodedImage Encode(PixelBuffer pixels)
        {
            Interlocked.Increment(ref _calls);
            return new EncodedImage(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, pixels, FileExtension);
        }
    }

    private sealed class RecordingDestination(string id, DeliveryStage stage, List<string> log, bool enabled = true, bool fail = false, bool throws = false) : IOutputDestination
    {
        public string Id => id;

        public DeliveryStage Stage => stage;

        public bool IsEnabled => enabled;

        public List<EncodedImage> Received { get; } = [];

        public async Task<OutputResult> DeliverAsync(EncodedImage image, CaptureContext context, CancellationToken cancellationToken)
        {
            if (stage == DeliveryStage.Background) await Task.Yield();
            log.Add(id);
            Received.Add(image);
            if (throws) throw new InvalidOperationException("boom");
            return fail ? OutputResult.Failed(id, "nope") : OutputResult.Ok(id, $"{id}-location");
        }
    }

    /// <summary>Scripted editor: runs actions against the session, then returns an outcome.</summary>
    private sealed class ScriptedEditor(Func<EditorSession, Task<EditorOutcome>> script) : IEditorHost
    {
        public int Opens { get; private set; }

        public Task<EditorOutcome> EditAsync(EditorSession session, CancellationToken cancellationToken)
        {
            Opens++;
            return script(session);
        }
    }

    private sealed record Rig(CapturePipeline Pipeline, FakeSource Source, CopyRenderer Renderer, CountingEncoder Encoder, List<string> Log, RecordingDestination Clipboard, RecordingDestination Folder);

    private static Rig Build(IEditorHost? editor = null, bool cancel = false, bool folderFirst = true, bool clipboardEnabled = true, bool folderEnabled = true, bool clipboardThrows = false)
    {
        var log = new List<string>();
        var clipboard = new RecordingDestination("clipboard", DeliveryStage.Immediate, log, clipboardEnabled, throws: clipboardThrows);
        var folder = new RecordingDestination("folder", DeliveryStage.Background, log, folderEnabled);
        IOutputDestination[] registered = folderFirst ? [folder, clipboard] : [clipboard, folder];
        var source = new FakeSource(cancel);
        var renderer = new CopyRenderer();
        var encoder = new CountingEncoder();
        var pipeline = new CapturePipeline(source, renderer, encoder, new OutputStage(registered), editor);
        return new Rig(pipeline, source, renderer, encoder, log, clipboard, folder);
    }

    private static CaptureRequest Request() => new("test", 0, Automated: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ------------------------------------------------------------------ tests

    [Fact]
    public async Task Without_editor_encodes_once_and_delivers_clipboard_before_folder_even_if_registered_later()
    {
        var rig = Build(editor: null, folderFirst: true);
        var result = await rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        Assert.Equal(PipelineStatus.Delivered, result.Status);
        Assert.Equal(["clipboard", "folder"], rig.Log);
        Assert.Equal(["clipboard", "folder"], result.Report!.Results.Select(r => r.DestinationId));
        Assert.Equal(1, rig.Encoder.Calls);
        Assert.Same(rig.Clipboard.Received.Single(), rig.Folder.Received.Single()); // the very same bytes
        Assert.True(result.Report.AllSucceeded);
        Assert.Equal("folder-location", result.Report.For("folder")!.Location);
    }

    [Fact]
    public void Stage_orders_immediate_first_and_keeps_registration_order_within_a_stage()
    {
        var log = new List<string>();
        var stage = new OutputStage([
            new RecordingDestination("b1", DeliveryStage.Background, log),
            new RecordingDestination("i1", DeliveryStage.Immediate, log),
            new RecordingDestination("b2", DeliveryStage.Background, log),
            new RecordingDestination("i2", DeliveryStage.Immediate, log),
        ]);
        Assert.Equal(["i1", "i2", "b1", "b2"], stage.Destinations.Select(d => d.Id));
    }

    [Fact]
    public void Duplicate_destination_ids_are_rejected()
    {
        var log = new List<string>();
        Assert.Throws<ArgumentException>(() => new OutputStage([
            new RecordingDestination("x", DeliveryStage.Immediate, log),
            new RecordingDestination("x", DeliveryStage.Background, log),
        ]));
    }

    [Fact]
    public async Task Cancelled_capture_delivers_nothing()
    {
        var editor = new ScriptedEditor(_ => Task.FromResult(EditorOutcome.Done));
        var rig = Build(editor, cancel: true);
        var result = await rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        Assert.Equal(PipelineStatus.Cancelled, result.Status);
        Assert.Empty(rig.Log);
        Assert.Equal(0, rig.Encoder.Calls);
        Assert.Equal(0, editor.Opens);
    }

    [Fact]
    public async Task Editor_closed_without_done_delivers_nothing_more()
    {
        var rig = Build(new ScriptedEditor(_ => Task.FromResult(EditorOutcome.Closed)));
        var result = await rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        Assert.Equal(PipelineStatus.EditorClosed, result.Status);
        Assert.Null(result.Report);
        Assert.Empty(rig.Log);
        Assert.Equal(0, rig.Encoder.Calls);
    }

    [Fact]
    public async Task Copy_then_save_then_done_encodes_once_and_reuses_the_bytes()
    {
        var rig = Build(new ScriptedEditor(async s =>
        {
            var copy = await s.DeliverAsync(OutputSelection.Only("clipboard"), CancellationToken.None);
            Assert.Equal(["clipboard"], copy.Results.Select(r => r.DestinationId));
            var save = await s.DeliverAsync(OutputSelection.Only("folder"), CancellationToken.None);
            Assert.Equal(["folder"], save.Results.Select(r => r.DestinationId));
            return EditorOutcome.Done;
        }));
        var result = await rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        Assert.Equal(PipelineStatus.Delivered, result.Status);
        Assert.Equal(["clipboard", "folder", "clipboard", "folder"], rig.Log);
        Assert.Equal(1, rig.Encoder.Calls);
        Assert.Equal(1, rig.Renderer.Calls);
        Assert.Single(rig.Clipboard.Received.Concat(rig.Folder.Received).Distinct());
    }

    [Fact]
    public async Task A_document_change_renders_and_encodes_again()
    {
        var rig = Build(new ScriptedEditor(async s =>
        {
            await s.DeliverAsync(OutputSelection.Only("clipboard"), CancellationToken.None);
            s.History.Push(s.Document.Put(new RectangleAnnotation(1, new AnnotationStyle(new Argb(0xFFFF0000), StrokeSize.Small), new RectD(0, 0, 2, 2))), "Rectangle");
            return EditorOutcome.Done;
        }));
        await rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        Assert.Equal(2, rig.Encoder.Calls);
        Assert.Equal(2, rig.Renderer.Calls);
        Assert.NotSame(rig.Clipboard.Received[0], rig.Clipboard.Received[1]);
        Assert.Same(rig.Clipboard.Received[1], rig.Folder.Received[0]);
    }

    [Fact]
    public async Task The_editor_host_can_be_chosen_per_run()
    {
        var constructed = new ScriptedEditor(_ => Task.FromResult(EditorOutcome.Closed));
        var perRun = new ScriptedEditor(_ => Task.FromResult(EditorOutcome.Done));
        var rig = Build(constructed);
        var result = await rig.Pipeline.RunAsync(Request(), perRun, Ct);
        Assert.Equal(PipelineStatus.Delivered, result.Status);
        Assert.Equal((0, 1), (constructed.Opens, perRun.Opens));
        var none = await rig.Pipeline.RunAsync(Request(), editor: null, Ct);
        Assert.Equal(PipelineStatus.Delivered, none.Status);
        Assert.Equal((0, 1), (constructed.Opens, perRun.Opens));
    }

    [Fact]
    public async Task An_editor_that_closes_on_copy_gets_only_that_destination_as_the_final_delivery()
    {
        // The on-screen editor (V1.md 1.4.1) cannot stay open after Ctrl+C: it ends with Done and the clipboard only.
        var rig = Build(new ScriptedEditor(s =>
        {
            s.FinalOutputs = OutputSelection.Only("clipboard");
            return Task.FromResult(EditorOutcome.Done);
        }));
        OutputSelection? delivered = null;
        rig.Pipeline.SessionStarted += s => s.Delivered += (sel, _) => delivered = sel;
        var result = await rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        Assert.Equal(PipelineStatus.Delivered, result.Status);
        Assert.Equal(["clipboard"], rig.Log);
        Assert.Equal(["clipboard"], result.Report!.Results.Select(r => r.DestinationId));
        Assert.Equal("clipboard", delivered?.ToString());
        Assert.Equal(1, rig.Encoder.Calls);
    }

    [Fact]
    public async Task A_run_whose_region_is_chosen_in_the_editor_needs_an_editor()
    {
        var rig = Build();
        await Assert.ThrowsAsync<ArgumentException>(() => rig.Pipeline.RunAsync(Request() with { RegionInEditor = true }, editor: null, Ct));
        Assert.False(rig.Pipeline.IsRunning);
    }

    [Fact]
    public async Task Open_editor_off_skips_the_editor()
    {
        var editor = new ScriptedEditor(_ => Task.FromResult(EditorOutcome.Closed));
        var rig = Build(editor);
        var result = await rig.Pipeline.RunAsync(Request(), openEditor: false, Ct);
        Assert.Equal(PipelineStatus.Delivered, result.Status);
        Assert.Equal(0, editor.Opens);
        Assert.Equal(["clipboard", "folder"], rig.Log);
    }

    [Fact]
    public async Task Disabled_destinations_are_skipped_by_done_but_reachable_by_explicit_commands()
    {
        var rig = Build(new ScriptedEditor(async s =>
        {
            var copy = await s.DeliverAsync(OutputSelection.Only("clipboard"), CancellationToken.None);
            Assert.True(copy.For("clipboard")!.Success); // Ctrl+C works even when "copy to clipboard" is off
            return EditorOutcome.Done;
        }), clipboardEnabled: false);
        var result = await rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        Assert.Equal(["folder"], result.Report!.Results.Select(r => r.DestinationId));
        Assert.Equal(["clipboard", "folder"], rig.Log);
    }

    [Fact]
    public async Task A_failing_destination_does_not_stop_the_next_one()
    {
        var rig = Build(editor: null, clipboardThrows: true);
        var result = await rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        Assert.Equal(PipelineStatus.Delivered, result.Status);
        Assert.False(result.Report!.For("clipboard")!.Success);
        Assert.Equal("boom", result.Report.For("clipboard")!.Error);
        Assert.True(result.Report.For("folder")!.Success);
        Assert.False(result.Report.AllSucceeded);
    }

    [Fact]
    public async Task Only_one_run_at_a_time()
    {
        var gate = new TaskCompletionSource<EditorOutcome>();
        var rig = Build(new ScriptedEditor(_ => gate.Task));
        var first = rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        Assert.True(rig.Pipeline.IsRunning);
        var second = await rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        Assert.Equal(PipelineStatus.Busy, second.Status);
        Assert.Equal(1, rig.Source.Calls);
        gate.SetResult(EditorOutcome.Closed);
        Assert.Equal(PipelineStatus.EditorClosed, (await first).Status);
        Assert.False(rig.Pipeline.IsRunning);
    }

    [Fact]
    public async Task Cancelling_the_run_closes_the_editor()
    {
        // The editor honours cancellation, as EditorHost does (a new capture closes the open editor).
        var rig = Build(new HonouringEditor());
        var run = rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        rig.Pipeline.CancelCurrent();
        var result = await run;
        Assert.Equal(PipelineStatus.EditorClosed, result.Status);
        Assert.Empty(rig.Log);
    }

    private sealed class HonouringEditor : IEditorHost
    {
        public async Task<EditorOutcome> EditAsync(EditorSession session, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return EditorOutcome.Done;
        }
    }

    [Fact]
    public async Task Session_is_disposed_with_the_capture_after_the_run()
    {
        EditorSession? seen = null;
        var rig = Build(new ScriptedEditor(s =>
        {
            seen = s;
            return Task.FromResult(EditorOutcome.Done);
        }));
        await rig.Pipeline.RunAsync(Request(), openEditor: true, Ct);
        Assert.NotNull(seen);
        Assert.True(seen!.Capture.Pixels.IsDisposed);
        Assert.Null(rig.Pipeline.ActiveSession);
    }
}
