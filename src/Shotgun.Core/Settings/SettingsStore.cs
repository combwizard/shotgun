using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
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

    /// <summary>
    /// The file exists but could not be read, even after retrying for about a second (locked by another program, access
    /// denied); defaults for this session, the file untouched. It must not be saved this session: a save would replace
    /// the user's settings with the defaults.
    /// </summary>
    Unreadable,
}

/// <param name="QuarantinedPath">Where a corrupt file was moved to (null if not corrupt or the rename failed).</param>
/// <param name="Issues">What was repaired or migrated (each is logged).</param>
public sealed record SettingsLoadResult(AppSettings Settings, SettingsLoadStatus Status, string? QuarantinedPath, IReadOnlyList<string> Issues)
{
    /// <summary>The version the file was written in (a file without <c>version</c> counts as 1); 0 when not loaded or
    /// when its version is not a whole number (<see cref="UnreadableVersion"/>).</summary>
    public int FileVersion { get; init; }

    /// <summary>
    /// The top-level <c>version</c> as written, when it is there but not a whole number this version can read
    /// (<c>99999999999</c>, <c>"3"</c>, <c>2.5</c>); null otherwise. Such a file is treated like one from a newer
    /// version.
    /// </summary>
    public string? UnreadableVersion { get; init; }

    /// <summary>
    /// The file is from a newer version of Shotgun (or says a version this one cannot read). It was read as far as this
    /// version understands it, section by section; it must not be saved for the rest of the session (it would lose what
    /// this version cannot represent), and the user is told.
    /// </summary>
    public bool IsFromNewerVersion => Status == SettingsLoadStatus.Loaded && (FileVersion > AppSettings.CurrentVersion || UnreadableVersion != null);

    /// <summary>The file was migrated from an older version and rewritten; this is the copy of the original.</summary>
    public string? BackupPath { get; init; }

    /// <summary>A migrated file could not be written back (it is migrated again at the next start): the error. Later
    /// saves will most likely fail the same way.</summary>
    public string? RewriteError { get; init; }
}

/// <summary>The top-level <c>version</c> of a settings file as written: a whole number, something else, or absent.</summary>
/// <param name="Number">The version when it is a 32-bit whole number.</param>
/// <param name="Unreadable">The member's JSON text when it is there but not a 32-bit whole number.</param>
internal readonly record struct FileVersionPeek(int? Number, string? Unreadable)
{
    /// <summary>Written by a newer version, or in a form this version cannot read: never migrated, never saved.</summary>
    public bool IsNewer => Unreadable != null || Number > AppSettings.CurrentVersion;
}

/// <summary>
/// Loads and saves settings.json (docs/SETTINGS.md 3.1): atomic writes, corrupt files quarantined, older versions
/// migrated (with a backup that is never overwritten) and rewritten, unknown members and newer files kept intact, and a
/// file that cannot be read tried again briefly and then left alone.
/// </summary>
public sealed class SettingsStore
{
    /// <summary>
    /// The waits between read attempts when the file is there but cannot be read: about a second in all. A sharing
    /// violation (an editor or a sync tool writing the file, a virus scanner) lasts milliseconds. The normal start reads
    /// once and never waits.
    /// </summary>
    public static readonly IReadOnlyList<TimeSpan> DefaultReadRetryDelays =
        [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(450)];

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

    /// <summary>Tests: the waits between read attempts (<see cref="DefaultReadRetryDelays"/>) and how to wait.</summary>
    internal IReadOnlyList<TimeSpan> ReadRetryDelays { get; set; } = DefaultReadRetryDelays;

    internal Action<TimeSpan> Sleep { get; set; } = Thread.Sleep;

    /// <summary>Where the original of a file migrated from <paramref name="version"/> is kept: <c>settings.json.v1.bak</c>
    /// (or <c>settings.json.v1-1.bak</c>, <c>-2</c>... when that name holds a different file: a backup is never
    /// overwritten).</summary>
    public string BackupPathFor(int version) => Path + ".v" + version.ToString(CultureInfo.InvariantCulture) + ".bak";

    /// <summary>
    /// Reads settings.json. A file of the current version is deserialized directly (no JSON tree). An older one is
    /// parsed into a tree, migrated step by step, deserialized from the tree, then backed up and rewritten. A newer one
    /// (or one whose version this one cannot read) is never migrated, quarantined or saved: it is read section by
    /// section, as far as it can be, and flagged. Values are then repaired per section. A file that cannot be read is
    /// tried again for about a second (<see cref="DefaultReadRetryDelays"/>), then reported as
    /// <see cref="SettingsLoadStatus.Unreadable"/> and left alone.
    /// </summary>
    public SettingsLoadResult Load()
    {
        if (!_fs.FileExists(Path)) return new SettingsLoadResult(new AppSettings(), SettingsLoadStatus.Missing, null, []);

        var bytes = ReadWithRetries(out var readError);
        if (bytes == null)
        {
            if (readError == null) return new SettingsLoadResult(new AppSettings(), SettingsLoadStatus.Missing, null, []);
            Log.Warn($"settings: could not read {Path}; using the defaults, and nothing is saved this session", readError);
            return new SettingsLoadResult(new AppSettings(), SettingsLoadStatus.Unreadable, null, [readError.Message]);
        }

        var json = StripUtf8Bom(bytes);
        FileVersionPeek peek;
        try
        {
            peek = PeekVersion(json);
        }
        catch (JsonException ex)
        {
            // Not JSON at all: corrupt, whatever version it may say. The rename keeps every byte of it.
            return Quarantine(ex.Message);
        }
        if (peek.IsNewer) return LoadNewer(json, peek);

        int fileVersion = peek.Number is { } v && v >= SettingsMigrations.ImplicitVersion ? v : SettingsMigrations.ImplicitVersion;
        var issues = new List<string>();
        AppSettings? parsed;
        try
        {
            using (SettingsLoadIssues.Collect(issues))
            {
                if (fileVersion == AppSettings.CurrentVersion)
                {
                    // Fast path (every start but the first after an upgrade): no JSON tree.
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
        string? backup = null, rewriteError = null;
        if (fileVersion < AppSettings.CurrentVersion) (backup, rewriteError) = RewriteMigrated(bytes, fileVersion, normalized);
        return new SettingsLoadResult(normalized, SettingsLoadStatus.Loaded, null, issues) { FileVersion = fileVersion, BackupPath = backup, RewriteError = rewriteError };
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
    /// The top-level <c>version</c>: a whole number, the text of something else, or neither when there is none. One
    /// forward pass with <see cref="Utf8JsonReader"/>, no tree; it also rejects malformed JSON and a top level that is
    /// not an object.
    /// </summary>
    internal static FileVersionPeek PeekVersion(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, ReaderOptions);
        if (!reader.Read()) throw new JsonException("the file is empty");
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException($"the top level is {reader.TokenType}, not an object");
        FileVersionPeek version = default;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            bool isVersion = reader.ValueTextEquals("version"u8);
            reader.Read();
            if (isVersion) version = ReadVersion(ref reader);
            else reader.Skip();
        }
        return version;
    }

    private static FileVersionPeek ReadVersion(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int v)) return new FileVersionPeek(v, null);
        string text = reader.TokenType switch
        {
            JsonTokenType.Number => Encoding.UTF8.GetString(reader.ValueSpan),
            JsonTokenType.String => "\"" + reader.GetString() + "\"",
            JsonTokenType.True => "true",
            JsonTokenType.False => "false",
            JsonTokenType.Null => "null",
            JsonTokenType.StartArray => "a list",
            _ => "an object",
        };
        reader.Skip(); // past a nested object or list; nothing for a single value
        return new FileVersionPeek(null, text);
    }

    private static byte[] StripUtf8Bom(byte[] bytes) =>
        bytes is [0xEF, 0xBB, 0xBF, ..] ? bytes[3..] : bytes;

    /// <summary>The file's bytes; null with no error when it vanished meanwhile (missing), null with the last error when
    /// it stayed unreadable through every retry.</summary>
    private byte[]? ReadWithRetries(out Exception? error)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                error = null;
                return _fs.ReadAllBytes(Path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                error = null;
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= ReadRetryDelays.Count)
                {
                    error = ex;
                    return null;
                }
                if (attempt == 0) Log.Info($"settings: {Path} could not be read ({ex.Message}); trying again for about {ReadRetryDelays.Sum(d => d.TotalMilliseconds):F0} ms");
                Sleep(ReadRetryDelays[attempt]);
            }
        }
    }

    /// <summary>
    /// A file of a newer version, or with a version this one cannot read (docs/SETTINGS.md 3.1): read section by section
    /// through the generated metadata, so a member whose type changed in that version (a number that became a fraction,
    /// a text that became an object) costs only that member, which then keeps its default and is reported. Never
    /// quarantined and never migrated; the service turns saving off.
    /// </summary>
    private SettingsLoadResult LoadNewer(byte[] json, FileVersionPeek peek)
    {
        var issues = new List<string>();
        AppSettings parsed;
        try
        {
            using var doc = JsonDocument.Parse(json, DocumentOptions);
            using (SettingsLoadIssues.Collect(issues)) parsed = ReadSectionBySection(doc.RootElement, issues);
        }
        catch (JsonException ex)
        {
            // The peek read the whole file, so only a limit (nesting depth, trailing text) ends up here.
            issues.Add($"the file could not be read ({ex.Message}), using the defaults");
            parsed = new AppSettings();
        }
        // Above every version this one writes, so even a save that slipped through would never lower it.
        parsed = parsed with { Version = peek.Number ?? int.MaxValue };
        var normalized = parsed.Normalize(issues);
        foreach (var i in issues) Log.Warn("settings: " + i);
        Log.Warn(peek.Unreadable != null
            ? $"settings: {Path} says version {peek.Unreadable}, which this Shotgun cannot read; it was read as far as possible and is not saved this session"
            : $"settings: {Path} is version {peek.Number}, newer than this Shotgun ({AppSettings.CurrentVersion}); it was read as far as possible and is not saved this session");
        return new SettingsLoadResult(normalized, SettingsLoadStatus.Loaded, null, issues) { FileVersion = peek.Number ?? 0, UnreadableVersion = peek.Unreadable };
    }

    /// <summary>
    /// Every section the model knows is read on its own (and within a section that fails, every member on its own);
    /// what fails keeps its default and is reported in <paramref name="issues"/>. Members the model does not know are
    /// kept, as with a typed read. <c>version</c> is the caller's.
    /// </summary>
    private static AppSettings ReadSectionBySection(JsonElement root, List<string> issues)
    {
        var context = SettingsJsonContext.File;
        var model = context.AppSettings;
        var result = new AppSettings();
        UnknownJsonMembers? unknown = null;
        foreach (var member in root.EnumerateObject())
        {
            var property = model.Properties.FirstOrDefault(p => !p.IsExtensionData && string.Equals(p.Name, member.Name, StringComparison.Ordinal));
            if (property == null)
            {
                (unknown ??= new UnknownJsonMembers())[member.Name] = member.Value.Clone();
                continue;
            }
            if (string.Equals(property.Name, "version", StringComparison.Ordinal) || property.Set == null) continue;
            if (TryReadSection(member.Name, member.Value, context.GetTypeInfo(property.PropertyType)!, issues, out var section))
                property.Set(result, section);
        }
        result.Unknown = unknown;
        return result;
    }

    private static bool TryReadSection(string name, JsonElement value, JsonTypeInfo typeInfo, List<string> issues, out object? section)
    {
        try
        {
            section = JsonSerializer.Deserialize(value, typeInfo);
            return true;
        }
        catch (JsonException ex) when (value.ValueKind == JsonValueKind.Object)
        {
            // One member does not fit this version's type: try each member alone and keep the ones that do.
            var kept = new JsonObject();
            foreach (var m in value.EnumerateObject())
            {
                try
                {
                    using (SettingsLoadIssues.Collect([])) // probes only: the final read below reports
                        _ = JsonSerializer.Deserialize(new JsonObject { [m.Name] = ToNode(m.Value) }, typeInfo);
                    kept[m.Name] = ToNode(m.Value);
                }
                catch (JsonException)
                {
                    issues.Add($"{name}.{m.Name} has a type this version cannot read ({m.Value.ValueKind}), using the default");
                }
            }
            try
            {
                section = JsonSerializer.Deserialize(kept, typeInfo);
                return true;
            }
            catch (JsonException again)
            {
                issues.Add($"the {name} section could not be read ({again.Message}; first: {ex.Message}), using the defaults");
                section = null;
                return false;
            }
        }
        catch (JsonException ex)
        {
            issues.Add($"the {name} section could not be read ({ex.Message}), using the defaults");
            section = null;
            return false;
        }
    }

    private static JsonNode? ToNode(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => JsonObject.Create(e),
        JsonValueKind.Array => JsonArray.Create(e),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => JsonValue.Create(e),
    };

    /// <summary>
    /// A migrated file is copied to <c>settings.json.v&lt;old&gt;.bak</c>, then rewritten in the current form. If the
    /// copy fails the file is not rewritten (the migration is repeated on the next start); a failed rewrite is logged and
    /// returned (the service shows it as a save failure).
    /// </summary>
    private (string? Backup, string? RewriteError) RewriteMigrated(byte[] original, int fromVersion, AppSettings migrated)
    {
        string backup;
        try
        {
            backup = WriteBackup(original, fromVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"settings: could not back up {Path} before migrating it from version {fromVersion}; the file is left as it is", ex);
            return (null, null);
        }
        try
        {
            Save(migrated);
            Log.Info($"settings: migrated {Path} from version {fromVersion} to {AppSettings.CurrentVersion}; the original is {backup}");
            return (backup, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"settings: migrated {Path} from version {fromVersion} in memory, but could not rewrite it", ex);
            return (backup, ex.Message);
        }
    }

    /// <summary>
    /// Keeps the original under <see cref="BackupPathFor"/>. A backup already there is never overwritten: one with the
    /// same bytes is used as it is (a file whose rewrite keeps failing is migrated at every start), any other gets the
    /// next free name (<c>settings.json.v1-1.bak</c>, <c>-2</c>...).
    /// </summary>
    private string WriteBackup(byte[] original, int fromVersion)
    {
        var dir = System.IO.Path.GetDirectoryName(Path) ?? "";
        var baseName = System.IO.Path.GetFileName(Path) + ".v" + fromVersion.ToString(CultureInfo.InvariantCulture);
        for (int i = 0; i < 1000; i++)
        {
            var candidate = System.IO.Path.Combine(dir, AtomicFile.CandidateName(baseName, ".bak", i));
            if (!_fs.FileExists(candidate)) break;
            if (HasBytes(candidate, original)) return candidate;
        }
        return AtomicFile.WriteUnique(_fs, dir, baseName, ".bak", original);
    }

    private bool HasBytes(string path, byte[] expected)
    {
        try
        {
            return _fs.ReadAllBytes(path).AsSpan().SequenceEqual(expected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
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

