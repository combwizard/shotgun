using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.IO;
using Shotgun.Core.Settings.Migration;
using Shotgun.Core.Time;

namespace Shotgun.Core.Settings;

/// <summary>
/// System.Text.Json source generation for settings: no reflection (trim-safe), no polymorphic deserialization. Enums
/// go through <see cref="LenientEnumConverter{TEnum}"/> (an unknown word is repaired, not fatal); a unit test checks
/// that every enum in the model has one here.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    Converters = [typeof(LenientEnumConverter<AnnotateMode>), typeof(LenientEnumConverter<StrokeSize>), typeof(LenientEnumConverter<ThemePreference>)])]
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
    /// <summary>Read and parsed (possibly migrated, repaired, or from a newer version: see the result's flags).</summary>
    Loaded,

    /// <summary>No file yet; defaults.</summary>
    Missing,

    /// <summary>Not valid JSON for the model; the file was renamed to <c>settings.json.bad-&lt;timestamp&gt;</c> and defaults are used.</summary>
    Corrupt,

    /// <summary>The file exists but could not be read (locked, access denied); defaults for this session, file untouched.</summary>
    Unreadable,
}

/// <param name="QuarantinedPath">Where a corrupt file was moved to (null if not corrupt or the rename failed).</param>
/// <param name="Issues">What was repaired or migrated (each is logged).</param>
public sealed record SettingsLoadResult(AppSettings Settings, SettingsLoadStatus Status, string? QuarantinedPath, IReadOnlyList<string> Issues)
{
    /// <summary>The version the file was written in (a file without <c>version</c> counts as 1); 0 when not loaded.</summary>
    public int FileVersion { get; init; }

    /// <summary>
    /// The file is from a newer version of Shotgun. It was read as far as this version understands it; it must not be
    /// saved for the rest of the session (it would lose what this version cannot represent), and the user is told.
    /// </summary>
    public bool IsFromNewerVersion => Status == SettingsLoadStatus.Loaded && FileVersion > AppSettings.CurrentVersion;

    /// <summary>The file was migrated from an older version and rewritten; this is the copy of the original.</summary>
    public string? BackupPath { get; init; }
}

/// <summary>
/// Loads and saves settings.json (docs/SETTINGS.md 3.1): atomic writes, corrupt files quarantined, older versions
/// migrated (with a backup) and rewritten, unknown members and newer files kept intact.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonReaderOptions ReaderOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonDocumentOptions DocumentOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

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

    /// <summary>Where the original of a file migrated from <paramref name="version"/> is kept: <c>settings.json.v1.bak</c>.</summary>
    public string BackupPathFor(int version) => Path + ".v" + version.ToString(CultureInfo.InvariantCulture) + ".bak";

    /// <summary>
    /// Reads settings.json. A file of the current version is deserialized directly (no JSON tree). An older one is
    /// parsed into a tree, migrated step by step, deserialized from the tree, then backed up and rewritten. A newer one
    /// is deserialized as far as it can be (unknown members are kept) and flagged. Values are then repaired per section.
    /// </summary>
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

        var json = StripUtf8Bom(bytes);
        var issues = new List<string>();
        int fileVersion;
        AppSettings? parsed;
        try
        {
            fileVersion = PeekVersion(json) is { } v && v >= SettingsMigrations.ImplicitVersion ? v : SettingsMigrations.ImplicitVersion;
            using (SettingsLoadIssues.Collect(issues))
            {
                if (fileVersion >= AppSettings.CurrentVersion)
                {
                    // Fast path (every start but the first after an upgrade), and a newer file read as far as it goes.
                    parsed = JsonSerializer.Deserialize(json, SettingsJsonContext.File.AppSettings);
                }
                else
                {
                    var root = JsonNode.Parse(json, documentOptions: DocumentOptions) as JsonObject ?? throw new JsonException("not a JSON object");
                    SettingsMigrations.Run(root, fileVersion, issues);
                    parsed = root.Deserialize(SettingsJsonContext.File.AppSettings);
                }
            }
        }
        catch (JsonException ex)
        {
            return Quarantine(ex.Message);
        }
        if (parsed == null) return Quarantine("file contains null");

        var normalized = parsed.Normalize(issues);
        foreach (var i in issues) Log.Warn("settings: " + i);
        string? backup = null;
        if (fileVersion < AppSettings.CurrentVersion) backup = RewriteMigrated(bytes, fileVersion, normalized);
        else if (fileVersion > AppSettings.CurrentVersion)
            Log.Warn($"settings: {Path} is version {fileVersion}, newer than this Shotgun ({AppSettings.CurrentVersion}); it is not saved this session");
        return new SettingsLoadResult(normalized, SettingsLoadStatus.Loaded, null, issues) { FileVersion = fileVersion, BackupPath = backup };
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

    /// <summary>
    /// The top-level <c>version</c> number, or null when there is none (or it is not an integer: the typed read then
    /// decides). One forward pass with <see cref="Utf8JsonReader"/>, no allocation; it also rejects malformed JSON and a
    /// top level that is not an object.
    /// </summary>
    internal static int? PeekVersion(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, ReaderOptions);
        if (!reader.Read()) throw new JsonException("the file is empty");
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException($"the top level is {reader.TokenType}, not an object");
        int? version = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            bool isVersion = reader.ValueTextEquals("version"u8);
            reader.Read();
            if (isVersion) version = reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int v) ? v : null;
            else reader.Skip();
        }
        return version;
    }

    private static byte[] StripUtf8Bom(byte[] bytes) =>
        bytes is [0xEF, 0xBB, 0xBF, ..] ? bytes[3..] : bytes;

    /// <summary>
    /// A migrated file is copied to <c>settings.json.v&lt;old&gt;.bak</c>, then rewritten in the current form. If the
    /// copy fails the file is not rewritten (the migration is repeated on the next start); a failed rewrite is logged.
    /// </summary>
    private string? RewriteMigrated(byte[] original, int fromVersion, AppSettings migrated)
    {
        var backup = BackupPathFor(fromVersion);
        try
        {
            AtomicFile.Write(_fs, backup, original);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"settings: could not back up {Path} before migrating it from version {fromVersion}; the file is left as it is", ex);
            return null;
        }
        try
        {
            Save(migrated);
            Log.Info($"settings: migrated {Path} from version {fromVersion} to {AppSettings.CurrentVersion}; the original is {backup}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"settings: migrated {Path} from version {fromVersion} in memory, but could not rewrite it", ex);
        }
        return backup;
    }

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
