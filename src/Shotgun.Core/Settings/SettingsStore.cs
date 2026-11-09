using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.IO;
using Shotgun.Core.Time;

namespace Shotgun.Core.Settings;

/// <summary>
/// System.Text.Json source generation for settings: no reflection (trim-safe), no polymorphic deserialization.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppSettings))]
public sealed partial class SettingsJsonContext : JsonSerializerContext
{
    /// <summary>
    /// The context settings.json is read and written with. The default encoder escapes '+' and non-ASCII
    /// ("Ctrl+PrtScn"); the file is local JSON, never HTML, so the relaxed encoder keeps it hand-editable.
    /// </summary>
    public static SettingsJsonContext File => s_file ??= new(new JsonSerializerOptions(Default.Options)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    // Lazy: a static initializer here could run before the generated Default (partial-class initialization order).
    private static SettingsJsonContext? s_file;
}

public enum SettingsLoadStatus
{
    /// <summary>Read and parsed.</summary>
    Loaded,

    /// <summary>No file yet; defaults.</summary>
    Missing,

    /// <summary>Not valid JSON for the model; the file was renamed to <c>settings.json.bad-&lt;timestamp&gt;</c> and defaults are used.</summary>
    Corrupt,

    /// <summary>The file exists but could not be read (locked, access denied); defaults for this session, file untouched.</summary>
    Unreadable,
}

/// <param name="QuarantinedPath">Where a corrupt file was moved to (null if not corrupt or the rename failed).</param>
/// <param name="Issues">Values that were invalid and replaced with defaults.</param>
public sealed record SettingsLoadResult(AppSettings Settings, SettingsLoadStatus Status, string? QuarantinedPath, IReadOnlyList<string> Issues);

/// <summary>Loads and saves settings.json: atomic writes, corrupt files quarantined (V1.md 1.6).</summary>
public sealed class SettingsStore
{
    private readonly IFileSystem _fs;
    private readonly IClock _clock;

    public SettingsStore(string path, IFileSystem fileSystem, IClock clock)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        Path = path;
        _fs = fileSystem;
        _clock = clock;
    }

    public string Path { get; }

    public SettingsLoadResult Load()
    {
        if (!_fs.FileExists(Path)) return new SettingsLoadResult(new AppSettings(), SettingsLoadStatus.Missing, null, []);

        byte[] bytes;
        try
        {
            bytes = _fs.ReadAllBytes(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"settings: could not read {Path}; using defaults for this session", ex);
            return new SettingsLoadResult(new AppSettings(), SettingsLoadStatus.Unreadable, null, [ex.Message]);
        }

        AppSettings? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(bytes, SettingsJsonContext.File.AppSettings);
        }
        catch (JsonException ex)
        {
            return Quarantine(ex.Message);
        }
        if (parsed == null) return Quarantine("file contains null");

        var normalized = parsed.Normalize(out var issues);
        foreach (var i in issues) Log.Warn("settings: " + i);
        return new SettingsLoadResult(normalized, SettingsLoadStatus.Loaded, null, issues);
    }

    /// <summary>Writes settings.json atomically (temp file + rename), creating the folder if needed.</summary>
    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir)) _fs.CreateDirectory(dir);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, SettingsJsonContext.File.AppSettings);
        AtomicFile.Write(_fs, Path, bytes);
    }

    public static string Serialize(AppSettings settings) => JsonSerializer.Serialize(settings, SettingsJsonContext.File.AppSettings);

    private SettingsLoadResult Quarantine(string reason)
    {
        var stamp = _clock.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string? moved = null;
        for (int i = 0; i < 100 && moved == null; i++)
        {
            var target = Path + ".bad-" + stamp + (i == 0 ? "" : "-" + i.ToString(CultureInfo.InvariantCulture));
            if (_fs.FileExists(target)) continue;
            try
            {
                _fs.Move(Path, target, overwrite: false);
                moved = target;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"settings: could not quarantine corrupt {Path}", ex);
                break;
            }
        }
        Log.Warn($"settings: {Path} is corrupt ({reason}); using defaults; moved to {moved ?? "(not moved)"}");
        return new SettingsLoadResult(new AppSettings(), SettingsLoadStatus.Corrupt, moved, [reason]);
    }
}
