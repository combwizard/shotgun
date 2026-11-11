using System.Text.Json;
using System.Text.Json.Nodes;
using Shotgun.App.Overlay;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Pipeline;
using Shotgun.Platform.Windows;
using Shotgun.Platform.Windows.Capture;
using Shotgun.Rendering;

namespace Shotgun.App.Harness;

/// <summary>A self-test assertion failure (reported, then the run exits non-zero).</summary>
internal sealed class HarnessException(string message) : Exception(message);

/// <summary>Result values of a harness run, written as JSON (no reflection: trim-safe).</summary>
internal sealed class HarnessResult
{
    private readonly JsonObject _json = [];

    public object? this[string key]
    {
        set => _json[key] = ToNode(value);
    }

    public JsonObject Json => _json;

    public void WriteTo(string? path)
    {
        if (path == null) return;
        try
        {
            File.WriteAllText(path, _json.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // "Ctrl+A", not "Ctrl+A"
            }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("could not write harness result", ex);
        }
    }

    public static JsonNode? ToNode(object? v) => v switch
    {
        null => null,
        JsonNode n => n,
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        double d => double.IsFinite(d) ? JsonValue.Create(Math.Round(d, 3)) : null,
        string s => JsonValue.Create(s),
        IEnumerable<string> list => new JsonArray(list.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        _ => JsonValue.Create(v.ToString()),
    };
}

internal static class Harness
{
    public static async Task<T> WithTimeout<T>(Task<T> task, int ms, string what)
    {
        if (await Task.WhenAny(task, Task.Delay(ms)) != task) throw new TimeoutException($"timed out after {ms} ms waiting for {what}");
        return await task;
    }

    public static async Task WithTimeout(Task task, int ms, string what)
    {
        if (await Task.WhenAny(task, Task.Delay(ms)) != task) throw new TimeoutException($"timed out after {ms} ms waiting for {what}");
        await task;
    }

    public static void Require(bool condition, string what)
    {
        if (!condition) throw new HarnessException(what);
    }

    public static double? Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return null;
        var s = values.Order().ToArray();
        return s.Length % 2 == 1 ? s[s.Length / 2] : (s[s.Length / 2 - 1] + s[s.Length / 2]) / 2;
    }

    /// <summary>Tone-map time of every HDR output of every capture <see cref="BeginCaptureAsync"/> started in this process (lock it).</summary>
    public static readonly List<double> HdrToneMapMs = [];

    /// <summary>A capture started by the harness: the pipeline run, its overlay session and the overlay timing.</summary>
    public sealed record StartedCapture(Task<PipelineResult> Run, OverlaySession Session, double OverlayRenderedMs, double OverlayVisibleMs);

    /// <summary>Starts an automated capture and waits until the overlays are on screen.</summary>
    public static async Task<StartedCapture> BeginCaptureAsync(AppHost host, string trigger, bool includeOwnWindows = false)
    {
        var sessionTcs = new TaskCompletionSource<OverlaySession>(TaskCreationOptions.RunContinuationsAsynchronously);
        var presented = new TaskCompletionSource<(double, double)>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSession(OverlaySession s) => sessionTcs.TrySetResult(s);
        void OnPresented(double rendered, double visible) => presented.TrySetResult((rendered, visible));
        host.CaptureSource.SessionStarted += OnSession;
        host.Overlays.OverlayPresented += OnPresented;
        host.CaptureSource.IncludeOwnWindowsInSnap = includeOwnWindows;
        try
        {
            var run = host.StartCaptureAsync(trigger, automated: true);
            var session = await WithTimeout(sessionTcs.Task, 5000, $"{trigger}: overlay session");
            var (rendered, visible) = await WithTimeout(presented.Task, 5000, $"{trigger}: overlay presented");
            lock (HdrToneMapMs)
            {
                foreach (var o in session.Frame.Outputs) if (o.Hdr && o.ConvertMs is { } ms) HdrToneMapMs.Add(ms);
            }
            return new StartedCapture(run, session, rendered, visible);
        }
        finally
        {
            host.CaptureSource.SessionStarted -= OnSession;
            host.Overlays.OverlayPresented -= OnPresented;
            host.CaptureSource.IncludeOwnWindowsInSnap = false;
        }
    }

    /// <summary>Confirms a rectangle and waits for the editor to be on screen. Returns (rendered, visible) ms.</summary>
    public static async Task<(double Rendered, double Visible)> ConfirmAndWaitForEditorAsync(AppHost host, Action confirm, string what)
    {
        var tcs = new TaskCompletionSource<(double, double)>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPresented(double rendered, double visible) => tcs.TrySetResult((rendered, visible));
        host.Editor.EditorPresented += OnPresented;
        try
        {
            confirm();
            return await WithTimeout(tcs.Task, 5000, what);
        }
        finally
        {
            host.Editor.EditorPresented -= OnPresented;
        }
    }

    /// <summary>
    /// Opens Settings as the app does (<see cref="AppHost.ShowSettings"/>, never activated in a harness run) and waits
    /// until its first frame is on screen (the window is cloaked until then).
    /// </summary>
    public static async Task<Shell.MainWindow> OpenSettingsAsync(AppHost host, string? link = null, MonitorInfo? onMonitor = null)
    {
        var w = host.ShowSettings(link, activate: false, onMonitor: onMonitor ?? host.ResolveMonitorOption());
        await FirstFrameAsync(w);
        return w;
    }

    /// <summary>Completes once the window's first frame is on screen (at once if it already is).</summary>
    public static Task FirstFrameAsync(Shell.MainWindow w)
    {
        ArgumentNullException.ThrowIfNull(w);
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.FirstFramePresented += () => shown.TrySetResult();
        if (w.FirstFramePresentedAt != 0) shown.TrySetResult();
        return WithTimeout(shown.Task, 10000, "the Settings window's first frame");
    }

    /// <summary>Closes the window and waits until it has closed.</summary>
    public static Task CloseSettingsAsync(Shell.MainWindow w)
    {
        ArgumentNullException.ThrowIfNull(w);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Closed += (_, _) => closed.TrySetResult();
        w.Close();
        return WithTimeout(closed.Task, 5000, "the Settings window to close");
    }

    /// <summary>The overlay window on a given monitor.</summary>
    public static OverlayWindow OverlayOn(AppHost host, MonitorInfo monitor) =>
        host.Overlays.Windows.First(w => w.Monitor.DeviceName == monitor.DeviceName);

    /// <summary>A path the harness wrote must be inside the isolated profile.</summary>
    public static void RequireInsideProfile(AppHost host, string path)
    {
        var root = host.Profile.IsolatedRoot ?? throw new HarnessException("harness run without an isolated profile");
        var full = Path.GetFullPath(path);
        Require(full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase), $"{full} is outside the isolated profile {root}");
    }

    /// <summary>Evidence screenshot of a real screen region (stays local: screenshots/ and *.png are gitignored).</summary>
    public static void Grab(PxRect r, string path, int zoom = 1)
    {
        using var g = ScreenReader.Grab(r);
        using var scaled = zoom == 1 ? null : Upscale(g, zoom);
        File.WriteAllBytes(path, PngEncoder.EncodeBytes(scaled ?? g, PngEncoder.DefaultOptions));
        Log.Info($"evidence {path} ({r} at {zoom}x)");
    }

    private static PixelBuffer Upscale(PixelBuffer src, int zoom)
    {
        var dst = PixelBuffer.Allocate(new PxSize(src.Width * zoom, src.Height * zoom), clear: false);
        for (int y = 0; y < dst.Height; y++)
        {
            for (int x = 0; x < dst.Width; x++) dst.SetPixel(x, y, src.GetPixel(x / zoom, y / zoom));
        }
        dst.IsOpaque = true;
        return dst;
    }
}
