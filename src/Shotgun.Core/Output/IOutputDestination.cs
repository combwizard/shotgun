using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;

namespace Shotgun.Core.Output;

/// <summary>When a destination runs relative to the others (V1.md 1.5: clipboard first, then folder).</summary>
public enum DeliveryStage
{
    /// <summary>Runs first, before any background destination; completes before they start (the clipboard: its hand-over
    /// needs the UI thread, so the stage resumes there; the work it can do elsewhere it does on a worker).</summary>
    Immediate = 0,

    /// <summary>Runs after every immediate destination; must not block the caller (does its I/O on a worker).</summary>
    Background = 1,
}

/// <summary>
/// Pipeline seam 3 (V1.md 2.2): receives the encoded image. v1: <c>ClipboardDestination</c>,
/// <c>FolderDestination</c>, registered in the composition root. Core never names a concrete destination.
/// </summary>
public interface IOutputDestination
{
    /// <summary>Stable identifier ("clipboard", "folder"); editor commands select destinations by id.</summary>
    string Id { get; }

    DeliveryStage Stage { get; }

    /// <summary>Whether the destination is on in the current settings (used by "run the output pipeline").</summary>
    bool IsEnabled { get; }

    /// <summary>Delivers the image. Failures are reported in the result; exceptions are also caught by the stage.</summary>
    Task<OutputResult> DeliverAsync(EncodedImage image, CaptureContext context, CancellationToken cancellationToken);
}

/// <summary>Facts about the capture that destinations may use (file name tokens, toast text).</summary>
/// <param name="CapturedAt">Capture time, local.</param>
/// <param name="Selection">Selection in virtual-screen pixels.</param>
/// <param name="Monitor">Monitor the selection was made on.</param>
/// <param name="MonitorIndex">1-based index of that monitor in the layout (the <c>{monitor}</c> file name token).</param>
/// <param name="SourceId">Capture source id.</param>
public sealed record CaptureContext(DateTimeOffset CapturedAt, PxRect Selection, MonitorInfo Monitor, int MonitorIndex, string SourceId);

/// <summary>Outcome of one destination.</summary>
/// <param name="Location">Where the image ended up (file path), if meaningful.</param>
public sealed record OutputResult(string DestinationId, bool Success, string? Location = null, string? Error = null)
{
    public TimeSpan Elapsed { get; init; }

    /// <summary>
    /// Background destinations whose work outlives <see cref="IOutputDestination.DeliverAsync"/> (the folder: the image
    /// is safe in the local spool when DeliverAsync returns, the move to the target follows): completes with the
    /// final result, never faults. Null when this result is already final.
    /// </summary>
    public Task<OutputResult>? Completion { get; init; }

    /// <summary>Not delivered yet, but kept and retried (the folder spool: "saved locally, will retry"). <see cref="Location"/> is the kept copy.</summary>
    public bool IsDeferred { get; init; }

    /// <summary>The final result: awaits <see cref="Completion"/> if there is one.</summary>
    public async Task<OutputResult> FinalAsync() => Completion is { } c ? await c.ConfigureAwait(false) : this;

    public static OutputResult Ok(string id, string? location = null) => new(id, true, location);

    public static OutputResult Failed(string id, string error) => new(id, false, null, error);
}

/// <summary>Which destinations a delivery targets.</summary>
public sealed class OutputSelection
{
    private readonly HashSet<string>? _ids;

    private OutputSelection(HashSet<string>? ids) => _ids = ids;

    /// <summary>Every destination enabled in settings (editor Done / Enter, or no editor).</summary>
    public static OutputSelection AllEnabled { get; } = new(null);

    /// <summary>Exactly these destinations, enabled or not (editor Ctrl+C = clipboard, Ctrl+S = folder).</summary>
    public static OutputSelection Only(params string[] ids) => new(new HashSet<string>(ids, StringComparer.Ordinal));

    public bool Includes(IOutputDestination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return _ids == null ? destination.IsEnabled : _ids.Contains(destination.Id);
    }

    public override string ToString() => _ids == null ? "all enabled" : string.Join("+", _ids.Order(StringComparer.Ordinal));
}

/// <summary>Results of one delivery, in the order the destinations ran.</summary>
public sealed record OutputReport(IReadOnlyList<OutputResult> Results)
{
    public bool AllSucceeded => Results.All(r => r.Success);

    public OutputResult? For(string destinationId) => Results.FirstOrDefault(r => r.DestinationId == destinationId);
}
