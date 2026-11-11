using System.Text.Json;
using System.Text.Json.Serialization;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.IO;

namespace Shotgun.Core.Settings;

/// <summary>
/// What the main window remembers for itself (docs/SETTINGS.md 3.5): the last screen and the window size. Not a
/// setting: no row, no undo, never in settings.json. A size of 0 means "not remembered" (the window uses its default).
/// Accessors are <c>set</c>, not <c>init</c>, for the same reason as <see cref="AppSettings"/> (FRICTION P1-11).
/// </summary>
public sealed record MainWindowState
{
    /// <summary>Longest screen id kept; anything longer is not one of ours.</summary>
    public const int MaxScreenIdLength = 64;

    /// <summary>The id of the screen shown last ("general"), or null.</summary>
    public string? LastScreen { get; set; }

    /// <summary>Width in DIPs of the normal (not maximised) window; 0 when not remembered.</summary>
    public double Width { get; set; }

    /// <summary>Height in DIPs of the normal window; 0 when not remembered.</summary>
    public double Height { get; set; }

    /// <summary>Repairs values a hand edit or an old file could hold: a size that is not a positive finite number
    /// becomes 0 (not remembered), an empty or overlong screen id becomes null.</summary>
    public MainWindowState Normalize()
    {
        static double Size(double v) => double.IsFinite(v) && v > 0 && v < 100_000 ? v : 0;
        var screen = string.IsNullOrWhiteSpace(LastScreen) || LastScreen.Length > MaxScreenIdLength ? null : LastScreen;
        return this with { LastScreen = screen, Width = Size(Width), Height = Size(Height) };
    }
}

/// <summary>System.Text.Json source generation for state.json: no reflection (trim-safe).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(MainWindowState))]
public sealed partial class MainWindowStateJsonContext : JsonSerializerContext;

/// <summary>
/// Loads and saves state.json with the settings store's rules (docs/SETTINGS.md 3.5): source generation, atomic
/// write (temp file and rename), defaults when the file is missing, unreadable or corrupt. A bad file is logged and
/// simply replaced by the next save: it holds nothing worth a toast or a quarantine copy.
/// </summary>
public sealed class MainWindowStateStore
{
    private readonly IFileSystem _fs;

    public MainWindowStateStore(string path, IFileSystem fileSystem)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        Path = path;
        _fs = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    }

    public string Path { get; }

    public MainWindowState Load()
    {
        try
        {
            if (!_fs.FileExists(Path)) return new MainWindowState();
            var bytes = _fs.ReadAllBytes(Path);
            ReadOnlySpan<byte> json = bytes is [0xEF, 0xBB, 0xBF, ..] ? bytes.AsSpan(3) : bytes;
            var state = JsonSerializer.Deserialize(json, MainWindowStateJsonContext.Default.MainWindowState);
            if (state == null)
            {
                Log.Warn($"window state: {Path} holds null; using defaults");
                return new MainWindowState();
            }
            return state.Normalize();
        }
        catch (JsonException ex)
        {
            Log.Warn($"window state: {Path} is not valid ({ex.Message}); using defaults");
            return new MainWindowState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"window state: could not read {Path}; using defaults", ex);
            return new MainWindowState();
        }
    }

    /// <summary>Writes atomically, creating the folder. Failures are logged, never thrown: losing the window size is
    /// not worth an error.</summary>
    public bool Save(MainWindowState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        try
        {
            var dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir)) _fs.CreateDirectory(dir);
            AtomicFile.Write(_fs, Path, JsonSerializer.SerializeToUtf8Bytes(state.Normalize(), MainWindowStateJsonContext.Default.MainWindowState));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"window state: could not write {Path}", ex);
            return false;
        }
    }
}
