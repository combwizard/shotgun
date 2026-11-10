using System.Diagnostics;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;

namespace Shotgun.Core.Pipeline;

public enum PipelineStatus
{
    /// <summary>The capture was cancelled (Esc / right-click in the overlay).</summary>
    Cancelled,

    /// <summary>The editor was closed without Done. Copy / Save made while it was open were delivered at the time
    /// (see <see cref="EditorSession.Delivered"/>); nothing more is delivered.</summary>
    EditorClosed,

    /// <summary>The final image was delivered to every enabled destination.</summary>
    Delivered,

    /// <summary>Another run is in progress, or the open editor asked before discarding its edits; nothing happened.</summary>
    Busy,

    /// <summary>The run failed with an exception (the host logged it and showed an error).</summary>
    Failed,
}

/// <param name="Report">Delivery of the final image (Done, or no editor). Null if nothing was delivered at the end.</param>
public sealed record PipelineResult(PipelineStatus Status, OutputReport? Report);

/// <summary>
/// The fixed pipeline (V1.md 2.2): capture source, then the optional editor, then encode once, then the output
/// destinations in order (clipboard before folder). New features plug into one of the three seams
/// (<see cref="ICaptureSource"/>, <see cref="IEditorTool"/>, <see cref="IOutputDestination"/>); this class does
/// not change for them. One run at a time.
/// </summary>
public sealed class CapturePipeline
{
    private readonly ICaptureSource _source;
    private readonly IImageRenderer _renderer;
    private readonly IImageEncoder _encoder;
    private readonly OutputStage _outputs;
    private readonly IEditorHost? _editor;
    private CancellationTokenSource? _cts;

    public CapturePipeline(ICaptureSource source, IImageRenderer renderer, IImageEncoder encoder, OutputStage outputs, IEditorHost? editor)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _encoder = encoder ?? throw new ArgumentNullException(nameof(encoder));
        _outputs = outputs ?? throw new ArgumentNullException(nameof(outputs));
        _editor = editor;
    }

    public OutputStage Outputs => _outputs;

    /// <summary>The run in progress, if any.</summary>
    public Task<PipelineResult>? Current { get; private set; }

    public bool IsRunning => Current is { IsCompleted: false };

    /// <summary>The editor session of the run in progress (between confirm and editor close).</summary>
    public EditorSession? ActiveSession { get; private set; }

    /// <summary>Raised when an editor session starts (harness hooks, toasts).</summary>
    public event Action<EditorSession>? SessionStarted;

    /// <summary>Asks the current run to stop (closes the editor; the overlay treats it as cancel). No-op when idle.</summary>
    public void CancelCurrent()
    {
        try
        {
            Volatile.Read(ref _cts)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run finished between the read and the cancel.
        }
    }

    /// <param name="openEditor">True: the editor given to the constructor; false delivers the capture directly.</param>
    public Task<PipelineResult> RunAsync(CaptureRequest request, bool openEditor, CancellationToken cancellationToken = default) =>
        RunAsync(request, openEditor ? _editor : null, cancellationToken);

    /// <param name="editor">The editor host for this run (the composition root picks it from the settings), or null to
    /// deliver the capture directly. A request with <see cref="CaptureRequest.RegionInEditor"/> needs one.</param>
    public Task<PipelineResult> RunAsync(CaptureRequest request, IEditorHost? editor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RegionInEditor && editor == null) throw new ArgumentException("a run whose region is chosen in the editor needs an editor", nameof(editor));
        if (IsRunning) return Task.FromResult(new PipelineResult(PipelineStatus.Busy, null));
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cts = cts;
        var run = RunCoreAsync(request, editor, cts.Token);
        Current = run;
        _ = run.ContinueWith(_ =>
        {
            Interlocked.CompareExchange(ref _cts, null, cts);
            cts.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return run;
    }

    private async Task<PipelineResult> RunCoreAsync(CaptureRequest request, IEditorHost? editor, CancellationToken ct)
    {
        CaptureResult? capture;
        try
        {
            capture = await _source.CaptureAsync(request, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            capture = null;
        }
        if (capture == null)
        {
            Log.Info($"pipeline ({request.Trigger}): capture cancelled");
            return new PipelineResult(PipelineStatus.Cancelled, null);
        }

        var context = new CaptureContext(capture.CapturedAt, capture.Selection, capture.Monitor,
            IndexOf(capture), capture.SourceId);
        using var session = new EditorSession(capture, _renderer, _encoder, _outputs, context);
        ActiveSession = session;
        try
        {
            SessionStarted?.Invoke(session);
            if (editor != null)
            {
                EditorOutcome outcome;
                try
                {
                    outcome = await editor.EditAsync(session, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    outcome = EditorOutcome.Closed;
                }
                if (outcome != EditorOutcome.Done)
                {
                    Log.Info($"pipeline ({request.Trigger}): editor closed without Done");
                    return new PipelineResult(PipelineStatus.EditorClosed, null);
                }
            }

            long t0 = Stopwatch.GetTimestamp();
            // Not cancellable from here on: the user asked for the output (a new capture must not drop it).
            var report = await session.DeliverAsync(session.FinalOutputs, CancellationToken.None);
            Log.Info($"pipeline ({request.Trigger}): delivered {session.Crop.Size} to [{string.Join(", ", report.Results.Select(r => r.DestinationId + (r.Success ? "" : " FAILED")))}] in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F1} ms");
            return new PipelineResult(PipelineStatus.Delivered, report);
        }
        finally
        {
            ActiveSession = null;
        }
    }

    private static int IndexOf(CaptureResult c)
    {
        for (int i = 0; i < c.Monitors.Count; i++)
        {
            if (c.Monitors[i].DeviceName == c.Monitor.DeviceName) return i + 1;
        }
        return 1;
    }
}
