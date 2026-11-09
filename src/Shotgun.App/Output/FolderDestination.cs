using System.Globalization;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Imaging;
using Shotgun.Core.IO;
using Shotgun.Core.Output;
using Shotgun.Core.Profiles;
using Shotgun.Core.Settings;

namespace Shotgun.App.Output;

/// <summary>
/// Phase-1 folder output: a direct atomic write (temp file + rename, never overwriting: collisions get -1, -2...)
/// on a worker thread, never the UI thread (the target may be a network share). Bounded by the configured timeout;
/// on timeout the write keeps going in the background and the result reports the failure. Phase 3 replaces this
/// with spool-and-move (V1.md 1.5).
/// </summary>
internal sealed class FolderDestination : IOutputDestination
{
    private readonly Func<AppSettings> _settings;
    private readonly ProfilePaths _profile;
    private readonly IFileSystem _fs;

    public FolderDestination(Func<AppSettings> settings, ProfilePaths profile, IFileSystem fileSystem)
    {
        _settings = settings;
        _profile = profile;
        _fs = fileSystem;
    }

    public string Id => OutputIds.Folder;

    public DeliveryStage Stage => DeliveryStage.Background;

    public bool IsEnabled => _settings().Output.SaveToFolder;

    /// <summary>Folder images go to with the current settings.</summary>
    public string TargetFolder => _profile.SaveFolder(_settings().Output.SaveFolder);

    public async Task<OutputResult> DeliverAsync(EncodedImage image, CaptureContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(context);
        var folder = TargetFolder;
        var timeout = TimeSpan.FromSeconds(_settings().Output.FolderTimeoutSeconds);
        var baseName = context.CapturedAt.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var bytes = image.Bytes; // the pipeline's bytes; nothing else from the image is used off the UI thread
        var write = Task.Run(() =>
        {
            _fs.CreateDirectory(folder);
            return AtomicFile.WriteUnique(_fs, folder, baseName, image.FileExtension, bytes.Span);
        }, CancellationToken.None);
        try
        {
            var path = await write.WaitAsync(timeout, cancellationToken);
            Log.Info($"folder: saved {bytes.Length} bytes to {path}");
            return OutputResult.Ok(Id, path);
        }
        catch (TimeoutException)
        {
            Log.Warn($"folder: writing to {folder} did not finish within {timeout.TotalSeconds:F0} s");
            return OutputResult.Failed(Id, $"timed out after {timeout.TotalSeconds:F0} s");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"folder: could not save to {folder}", ex);
            return OutputResult.Failed(Id, ex.Message);
        }
    }
}
