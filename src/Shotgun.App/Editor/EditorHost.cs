using Avalonia.Threading;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;

namespace Shotgun.App.Editor;

/// <summary>
/// <see cref="IEditorHost"/> over the re-used <see cref="EditorWindow"/>: opens it on the session's monitor and
/// completes with the outcome when the window's session ends.
/// </summary>
internal sealed class EditorHost : IEditorHost
{
    private readonly Func<IReadOnlyList<MonitorInfo>> _monitors;
    private readonly IImageRenderer _renderer;
    private readonly IImageEncoder _encoder;
    private readonly EditorToolRegistry _tools;
    private readonly ITextMeasurer _text;
    private readonly Func<Avalonia.Media.Color> _accent;
    private readonly Func<(string, StrokeSize)> _loadStyle;
    private readonly Action<string, StrokeSize> _saveStyle;
    private readonly bool _automated;
    private readonly Func<(bool Copy, bool Save)> _outputs;
    private EditorWindow? _window;

    /// <param name="automated">Harness process: the editor is created topmost (see <see cref="EditorWindow"/>).</param>
    public EditorHost(Func<IReadOnlyList<MonitorInfo>> monitors, IImageRenderer renderer, IImageEncoder encoder, EditorToolRegistry tools,
        ITextMeasurer text, Func<Avalonia.Media.Color> accent, Func<(string, StrokeSize)> loadStyle, Action<string, StrokeSize> saveStyle, bool automated,
        Func<(bool Copy, bool Save)> outputs)
    {
        _outputs = outputs;
        _monitors = monitors;
        _automated = automated;
        _renderer = renderer;
        _encoder = encoder;
        _tools = tools;
        _text = text;
        _accent = accent;
        _loadStyle = loadStyle;
        _saveStyle = saveStyle;
    }

    public EditorToolRegistry Tools => _tools;

    /// <summary>The editor window, created on first use (or by <see cref="Prewarm"/>).</summary>
    public EditorWindow Window => _window ??= Create();

    /// <summary>The window if an editor session is open.</summary>
    public EditorWindow? Open => _window is { IsSessionOpen: true } w ? w : null;

    /// <summary>(confirm -> rendered, confirm -> on screen) of every real (non warm-up) open.</summary>
    public event Action<double, double>? EditorPresented;

    public event Action<EditorOutcome>? EditorClosed;

    /// <summary>An editor Copy / Save failed with an exception (the host shows an error toast).</summary>
    public event Action<EditorCommand, Exception>? CommandFailed;

    public void Prewarm() => _ = Window;

    private EditorWindow Create()
    {
        long t0 = Timing.Now;
        var w = new EditorWindow(_monitors, _tools, _text, _accent, _loadStyle, _saveStyle, _outputs, topmost: _automated);
        w.FirstFramePresented += (rendered, visible) => EditorPresented?.Invoke(rendered, visible);
        w.CommandFailed += (command, ex) => CommandFailed?.Invoke(command, ex);
        Log.Info($"editor window pre-created (hidden) in {Timing.Ms(t0, Timing.Now):F1} ms");
        return w;
    }

    public async Task<EditorOutcome> EditAsync(EditorSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var window = Window;
        var done = new TaskCompletionSource<EditorOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnEnded(EditorSession s, EditorOutcome o)
        {
            if (s == session) done.TrySetResult(o);
        }
        window.SessionEnded += OnEnded;
        try
        {
            var capture = session.Capture;
            window.Open(session, capture.Monitor, capture.ConfirmedTimestamp, activate: !capture.Request.Automated);
            await using var reg = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (window.Session == session) window.EndSession(EditorOutcome.Closed);
            }));
            var outcome = await done.Task;
            // Copy / Save started from the editor finish before the pipeline continues (and disposes the session).
            await window.PendingDeliveries;
            EditorClosed?.Invoke(outcome);
            return outcome;
        }
        finally
        {
            window.SessionEnded -= OnEnded;
        }
    }

    /// <summary>Opens and closes one DWM-cloaked editor session at startup so the first real open is warm.</summary>
    public async Task WarmupAsync(MonitorInfo monitor)
    {
        long t0 = Timing.Now;
        var pixels = PixelBuffer.Allocate(new PxSize(320, 200), clear: false);
        pixels.Fill(new PxRect(0, 0, 320, 200), 0xFF000000u);
        pixels.IsOpaque = true;
        var request = new CaptureRequest("warm-up", t0, Automated: true);
        var capture = new CaptureResult(pixels, new PxRect(monitor.Bounds.X, monitor.Bounds.Y, 320, 200), monitor, [monitor], DateTimeOffset.Now, "warm-up", request) { ConfirmedTimestamp = t0 };
        var context = new CaptureContext(capture.CapturedAt, capture.Selection, monitor, 1, "warm-up");
        using var session = new EditorSession(capture, _renderer, _encoder, new OutputStage([]), context);
        var window = Window;
        var shown = new TaskCompletionSource();
        void OnFirstFrame(long ts) => shown.TrySetResult();
        window.View.FirstFramePresented += OnFirstFrame;
        try
        {
            window.Open(session, monitor, t0, activate: false, silent: true);
            await Task.WhenAny(shown.Task, Task.Delay(3000));
            // Draw one of every annotation through the tools, so the first real use of each pays no JIT, Skia shader
            // or HarfBuzz face set-up. Nothing is visible (the window stays cloaked); the session is discarded.
            WarmTools(window);
            // Also warm the encoder (first PNG encode pays Skia / zlib start-up).
            await session.EncodeAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("editor warm-up failed", ex);
        }
        finally
        {
            window.View.FirstFramePresented -= OnFirstFrame;
            window.EndSession(EditorOutcome.Closed);
        }
        Log.Info($"editor warm-up (cloaked, nothing visible) took {Timing.Ms(t0, Timing.Now):F1} ms");
    }

    private void WarmTools(EditorWindow window)
    {
        var c = window.Controller;
        if (c == null) return;
        long t0 = Timing.Now;
        foreach (var tool in _tools.Tools)
        {
            c.SelectTool(tool);
            var a = new ToolPointer(40, 40, ToolModifiers.None);
            var b = new ToolPointer(120, 90, ToolModifiers.Shift);
            c.PointerDown(a);
            c.PointerMove(new ToolPointer(80, 60, ToolModifiers.None));
            c.PointerMove(b);
            c.PointerUp(b);
            if (c.TextEdit != null)
            {
                c.TextInput("Aa 1");
                c.KeyDown(EditorKey.Enter, ToolModifiers.None);
            }
        }
        c.Undo();
        c.Redo();
        Log.Info($"editor tools warmed ({_tools.Tools.Count} tools, {c.Document.Annotations.Count} annotations) in {Timing.Ms(t0, Timing.Now):F1} ms");
    }

    public void CloseForReal() => _window?.CloseForReal();
}
