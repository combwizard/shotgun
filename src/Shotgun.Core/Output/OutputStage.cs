using System.Diagnostics;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Imaging;

namespace Shotgun.Core.Output;

/// <summary>
/// Runs output destinations in the fixed order: every <see cref="DeliveryStage.Immediate"/> destination (in
/// registration order) on the calling thread, then every <see cref="DeliveryStage.Background"/> one (in
/// registration order). All receive the same <see cref="EncodedImage"/> instance. One failing destination never
/// stops the others.
/// </summary>
public sealed class OutputStage
{
    public OutputStage(IEnumerable<IOutputDestination> destinations)
    {
        ArgumentNullException.ThrowIfNull(destinations);
        // OrderBy is stable: registration order is kept within a stage.
        Destinations = destinations.OrderBy(d => d.Stage).ToArray();
        var dup = Destinations.GroupBy(d => d.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) throw new ArgumentException($"duplicate destination id '{dup.Key}'", nameof(destinations));
    }

    /// <summary>Destinations in execution order.</summary>
    public IReadOnlyList<IOutputDestination> Destinations { get; }

    public async Task<OutputReport> DeliverAsync(EncodedImage image, CaptureContext context, OutputSelection selection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(selection);
        var results = new List<OutputResult>();
        foreach (var d in Destinations)
        {
            if (!selection.Includes(d)) continue;
            cancellationToken.ThrowIfCancellationRequested();
            long t0 = Stopwatch.GetTimestamp();
            OutputResult r;
            try
            {
                // No ConfigureAwait(false): immediate destinations must stay on the caller's (UI) thread.
                r = await d.DeliverAsync(image, context, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                r = OutputResult.Failed(d.Id, ex.Message);
                Log.Error($"output '{d.Id}' threw", ex);
            }
            r = r with { Elapsed = Stopwatch.GetElapsedTime(t0) };
            Log.Info($"output '{d.Id}' ({d.Stage}): {(r.Success ? "ok" : "FAILED " + r.Error)} in {r.Elapsed.TotalMilliseconds:F1} ms");
            results.Add(r);
        }
        return new OutputReport(results);
    }
}
