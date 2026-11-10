using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Core.Output.Spool;
using Shotgun.Core.Profiles;
using Shotgun.Core.Settings;

namespace Shotgun.App.Output;

/// <summary>
/// The folder destination (V1.md 1.5): names the file from the pattern (sanitized), hands the encoded bytes to the
/// <see cref="Spooler"/> and returns once the image is safe in the local spool. The move to the target folder (often a
/// network share) happens on the spooler's worker; <see cref="OutputResult.Completion"/> reports its outcome: the
/// final path, or "kept in the spool, will retry". Nothing here touches the target folder, so it is safe on the UI thread.
/// </summary>
internal sealed class FolderDestination : IOutputDestination
{
    private readonly Func<AppSettings> _settings;
    private readonly ProfilePaths _profile;
    private readonly Spooler _spool;
    private readonly Func<int> _takeCounter;
    private readonly Action<int> _returnCounter;

    /// <param name="takeCounter">Returns the next <c>{counter}</c> value and advances it (only called when the pattern uses it).</param>
    /// <param name="returnCounter">Gives a taken value back when the image could not be spooled (no gap in the numbering).</param>
    public FolderDestination(Func<AppSettings> settings, ProfilePaths profile, Spooler spool, Func<int> takeCounter, Action<int> returnCounter)
    {
        _settings = settings;
        _profile = profile;
        _spool = spool;
        _takeCounter = takeCounter;
        _returnCounter = returnCounter;
    }

    public string Id => OutputIds.Folder;

    public DeliveryStage Stage => DeliveryStage.Background;

    public bool IsEnabled => _settings().Output.SaveToFolder;

    /// <summary>Folder images go to with the current settings (a string only: never checked from here).</summary>
    public string TargetFolder => _profile.SaveFolder(_settings().Output.SaveFolder);

    /// <summary>The base name an image captured now would get (Settings preview), without advancing the counter.</summary>
    public SanitizedName PreviewName(string pattern, DateTimeOffset time, int monitor) =>
        FileNamePattern.Render(pattern, new FileNameValues(time, _settings().Output.NextCounter, monitor));

    public async Task<OutputResult> DeliverAsync(EncodedImage image, CaptureContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(context);
        var output = _settings().Output;
        var folder = TargetFolder;
        bool usesCounter = FileNamePattern.UsesCounter(output.FileNamePattern);
        int counter = usesCounter ? _takeCounter() : output.NextCounter;
        var name = FileNamePattern.Render(output.FileNamePattern, new FileNameValues(context.CapturedAt, counter, context.MonitorIndex));
        if (name.Changed) Core.Diagnostics.Log.Info($"folder: file name adjusted: {string.Join("; ", name.Changes)}");
        // The move timeout is kept current by the host on every settings change (it applies to Retry now as well).

        SpoolTicket ticket;
        try
        {
            // Local disk only (the spool), on the thread pool; the UI thread just awaits.
            ticket = await _spool.EnqueueAsync(image.Bytes, folder, name.Name, image.FileExtension, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Core.Diagnostics.Log.Warn($"folder: could not write to the spool {_spool.Directory}", ex);
            if (usesCounter) _returnCounter(counter); // nothing was saved under this number
            return OutputResult.Failed(Id, "Could not write to the local spool: " + ex.Message);
        }
        var completion = ticket.FirstAttempt.ContinueWith(t => Map(t.Result), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return new OutputResult(Id, true, ticket.Item.ImagePath) { Completion = completion };
    }

    private OutputResult Map(SpoolAttemptResult r) => r.Outcome switch
    {
        SpoolOutcome.Delivered => OutputResult.Ok(Id, r.FinalPath),
        SpoolOutcome.Lost => OutputResult.Failed(Id, r.Error ?? "The image in the spool is gone"), // never retried: not "will retry"
        _ => new OutputResult(Id, false, r.SpoolPath, r.Error) { IsDeferred = true },
    };
}
