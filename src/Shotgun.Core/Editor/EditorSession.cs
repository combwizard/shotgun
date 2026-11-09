using Shotgun.Core.Capture;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;

namespace Shotgun.Core.Editor;

/// <summary>Shows a capture to the user for editing. Implemented by the editor window in Shotgun.App.</summary>
public interface IEditorHost
{
    /// <summary>
    /// Opens the editor on the session and completes when it closes: <see cref="EditorOutcome.Done"/> means
    /// "run the output pipeline" (Enter / Done button). Copy and Save while open go through
    /// <see cref="EditorSession.DeliverAsync"/>. Cancelling the token closes the editor (outcome Closed).
    /// </summary>
    Task<EditorOutcome> EditAsync(EditorSession session, CancellationToken cancellationToken);
}

public enum EditorOutcome
{
    /// <summary>Closed without running the pipeline (Esc, Close button, a new capture).</summary>
    Closed,

    /// <summary>Done / Enter: deliver to every enabled destination.</summary>
    Done,
}

/// <summary>
/// One capture being edited: the source pixels, the document (phase 2: annotations), and the render/encode
/// caches. The current state is rendered once and encoded once per document version, so Copy, Save and Done
/// all hand the destinations the same bytes. Owns the capture result.
/// </summary>
public sealed class EditorSession : IEditorDocument, IDisposable
{
    private readonly IImageRenderer _renderer;
    private readonly IImageEncoder _encoder;
    private readonly OutputStage _outputs;
    private readonly List<PixelBuffer> _retired = [];
    private PixelBuffer? _rendered;
    private int _renderedVersion = -1;
    private Task<EncodedImage>? _encoding;
    private int _encodedVersion = -1;
    private bool _disposed;

    public EditorSession(CaptureResult capture, IImageRenderer renderer, IImageEncoder encoder, OutputStage outputs, CaptureContext context)
    {
        ArgumentNullException.ThrowIfNull(capture);
        Capture = capture;
        _renderer = renderer;
        _encoder = encoder;
        _outputs = outputs;
        Context = context;
    }

    public CaptureResult Capture { get; }

    public CaptureContext Context { get; }

    public PxSize ImageSize => Capture.Pixels.Size;

    /// <summary>Final image bounds inside the capture. Phase 2's Crop tool changes this.</summary>
    public PxRect Crop => new(PxPoint.Origin, ImageSize);

    /// <summary>Increments whenever the document changes; render and encode caches are keyed by it.</summary>
    public int Version { get; private set; }

    /// <summary>Number of encodes performed (diagnostics and tests: "encode once").</summary>
    public int EncodeCount { get; private set; }

    /// <summary>Raised after every delivery made through this session.</summary>
    public event Action<OutputSelection, OutputReport>? Delivered;

    /// <summary>Call after any document change.</summary>
    public void MarkChanged() => Version++;

    /// <summary>The final image for the current version (what the editor shows and what is exported). Owned by the session.</summary>
    public PixelBuffer Render()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_rendered == null || _renderedVersion != Version)
        {
            if (_rendered != null) _retired.Add(_rendered); // may still be referenced by an in-flight delivery
            _rendered = _renderer.Render(new RenderRequest(Capture.Pixels, Crop));
            _renderedVersion = Version;
        }
        return _rendered;
    }

    /// <summary>Encodes the current version once (on the thread pool); concurrent callers share the task.</summary>
    public Task<EncodedImage> EncodeAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_encoding == null || _encodedVersion != Version || _encoding.IsFaulted)
        {
            var pixels = Render();
            EncodeCount++;
            _encodedVersion = Version;
            _encoding = Task.Run(() => _encoder.Encode(pixels));
        }
        return _encoding;
    }

    /// <summary>Encodes (once per version) and delivers to the selected destinations, clipboard before folder.</summary>
    public async Task<OutputReport> DeliverAsync(OutputSelection selection, CancellationToken cancellationToken)
    {
        // Resume on the caller's context: immediate destinations (clipboard) need the UI thread.
        var encoded = await EncodeAsync();
        var report = await _outputs.DeliverAsync(encoded, Context, selection, cancellationToken);
        Delivered?.Invoke(selection, report);
        return report;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _rendered?.Dispose();
        foreach (var b in _retired) b.Dispose();
        _retired.Clear();
        Capture.Dispose();
    }
}
