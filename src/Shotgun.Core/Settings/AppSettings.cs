using System.Globalization;
using System.Text.Json.Serialization;

namespace Shotgun.Core.Settings;

public enum ThemePreference
{
    System,
    Light,
    Dark,
}

/// <summary>Where annotating happens after the hotkey (V1.md 1.4 and 1.4.1).</summary>
public enum AnnotateMode
{
    /// <summary>Select a region, then annotate it in the editor window (the default; v1 behaviour).</summary>
    Window,

    /// <summary>Annotate on the frozen screen: the toolbar is on the overlay from the hotkey on, and the region decides
    /// what is exported (V1.md 1.4.1).</summary>
    OnScreen,

    /// <summary>No annotation: the selection goes straight to the outputs.</summary>
    Off,
}

public enum StrokeSize
{
    Small,
    Medium,
    Large,
}

/// <summary>
/// Everything persisted in settings.json (V1.md 1.6, docs/SETTINGS.md 3.1). Treat instances as immutable and change
/// them with <c>with</c>, through <see cref="SettingsService"/>. The accessors are <c>set</c>, not <c>init</c>, on
/// purpose: the System.Text.Json source generator constructs init-only properties through an object initializer and so
/// overwrites the defaults of members missing from the file with default(T) (FRICTION P1-11). Missing members keep
/// their defaults; unknown members are kept in <c>Unknown</c> at every level and written back unchanged.
/// </summary>
public sealed record AppSettings
{
    /// <summary>
    /// 2: <c>capture.annotate</c> replaced the bool <c>capture.openEditorAfterCapture</c>. Older files are migrated on
    /// load by the steps in <see cref="Migration.SettingsMigrations"/>; raising this needs a new step there.
    /// </summary>
    public const int CurrentVersion = 2;

    /// <summary>The file's format version. Equal to <see cref="CurrentVersion"/>, except for a file written by a newer
    /// version, which keeps its own number so that it is never saved with a lower one.</summary>
    public int Version { get; set; } = CurrentVersion;

    public CaptureSettings Capture { get; set; } = new();

    public OutputSettings Output { get; set; } = new();

    public EditorSettings Editor { get; set; } = new();

    public GeneralSettings General { get; set; } = new();

    /// <summary>Top-level members this version does not know (null when there are none).</summary>
    [JsonExtensionData]
    public UnknownJsonMembers? Unknown { get; set; }

    /// <summary>
    /// Replaces invalid or missing values with defaults; each section repairs its own values. <paramref name="issues"/>
    /// lists what was fixed (logged on load). A null section (e.g. <c>"capture": null</c>) is treated as missing.
    /// </summary>
    public AppSettings Normalize(out IReadOnlyList<string> issues)
    {
        var list = new List<string>();
        var result = Normalize(list);
        issues = list;
        return result;
    }

    /// <inheritdoc cref="Normalize(out IReadOnlyList{string})"/>
    public AppSettings Normalize(ICollection<string> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        if (Capture == null) issues.Add("capture section missing");
        if (Output == null) issues.Add("output section missing");
        if (Editor == null) issues.Add("editor section missing");
        if (General == null) issues.Add("general section missing");
        return this with
        {
            Version = Math.Max(Version, CurrentVersion),
            Capture = (Capture ?? new CaptureSettings()).Normalize(issues),
            Output = (Output ?? new OutputSettings()).Normalize(issues),
            Editor = (Editor ?? new EditorSettings()).Normalize(issues),
            General = (General ?? new GeneralSettings()).Normalize(issues),
            Unknown = UnknownJsonMembers.NullIfEmpty(Unknown),
        };
    }

    /// <summary>The repaired value of a settings enum: an undefined value becomes <paramref name="fallback"/>. An
    /// unknown word was already reported by its converter; an undefined number is reported here.</summary>
    internal static TEnum RepairEnum<TEnum>(TEnum value, TEnum fallback, string what, ICollection<string> issues)
        where TEnum : struct, Enum
    {
        if (Enum.IsDefined(value)) return value;
        if (!UnknownEnumValue.Is(value))
            issues.Add($"invalid {what} {Convert.ToInt64(value, CultureInfo.InvariantCulture)}, using {fallback}");
        return fallback;
    }
}

public sealed record CaptureSettings
{
    public HotkeyChord Hotkey { get; set; } = HotkeyChord.Default;

    /// <summary>Where annotating happens after the hotkey. A version 1 file had the bool
    /// <c>openEditorAfterCapture</c> instead; <see cref="Migration.V1ToV2"/> turns it into this on load.</summary>
    public AnnotateMode Annotate { get; set; } = AnnotateMode.Window;

    [JsonExtensionData]
    public UnknownJsonMembers? Unknown { get; set; }

    public CaptureSettings Normalize(ICollection<string> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        var s = this;
        var annotate = AppSettings.RepairEnum(s.Annotate, AnnotateMode.Window, "annotate mode", issues);
        if (annotate != s.Annotate) s = s with { Annotate = annotate };
        if (!s.Hotkey.IsValid)
        {
            issues.Add($"invalid hotkey '{s.Hotkey}', using {HotkeyChord.Default}");
            s = s with { Hotkey = HotkeyChord.Default };
        }
        return s.Unknown is { Count: 0 } ? s with { Unknown = null } : s;
    }
}

public sealed record OutputSettings
{
    public const string DefaultFileNamePattern = global::Shotgun.Core.Output.FileNamePattern.Default;
    public const int MinTimeoutSeconds = 1;
    public const int MaxTimeoutSeconds = 120;

    public bool CopyToClipboard { get; set; } = true;

    public bool SaveToFolder { get; set; } = true;

    /// <summary>The editors' Save (Ctrl+S) also puts the image on the clipboard, whatever <see cref="CopyToClipboard"/> says.</summary>
    public bool SaveAlsoCopies { get; set; }

    /// <summary>The editors' Copy (Ctrl+C) also saves the image to the folder, whatever <see cref="SaveToFolder"/> says.</summary>
    public bool CopyAlsoSaves { get; set; }

    /// <summary>Target folder; null means the default (<c>Pictures\Shotgun</c>, or the profile's when isolated).</summary>
    public string? SaveFolder { get; set; }

    /// <summary>Tokens: see <c>Shotgun.Core.Output.FileNamePattern</c>. Sanitized when used, so any text is safe here.</summary>
    public string FileNamePattern { get; set; } = DefaultFileNamePattern;

    /// <summary>Next value of the <c>{counter}</c> token; advanced only when the pattern uses it (state, not a
    /// setting: <see cref="Schema.SettingsSchema.StateKeys"/>).</summary>
    public int NextCounter { get; set; } = 1;

    /// <summary>How long a move to the save folder may take before the image is reported as kept in the spool.</summary>
    public int FolderTimeoutSeconds { get; set; } = 10;

    [JsonExtensionData]
    public UnknownJsonMembers? Unknown { get; set; }

    /// <summary>Something other than an explicit Save writes to the folder: its rows and its reachability matter.</summary>
    public bool FolderInUse() => SaveToFolder || CopyAlsoSaves;

    public OutputSettings Normalize(ICollection<string> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        var s = this;
        if (string.IsNullOrWhiteSpace(s.FileNamePattern))
        {
            issues.Add("empty file name pattern, using the default");
            s = s with { FileNamePattern = DefaultFileNamePattern };
        }
        else if (global::Shotgun.Core.Output.FileNamePattern.Validate(s.FileNamePattern) is { IsValid: false } pattern)
        {
            // Not repaired: a pattern is made safe when it is used (unknown tokens are written as text, and a name with
            // nothing left falls back to the default), so no stored pattern can produce a bad file name. Replacing a
            // hand-written one with the default would only throw the user's text away.
            issues.Add($"file name pattern '{s.FileNamePattern}': {pattern.Error}; it is used as it is");
        }
        if (s.SaveFolder != null && string.IsNullOrWhiteSpace(s.SaveFolder))
        {
            s = s with { SaveFolder = null };
        }
        else if (s.SaveFolder != null && !global::Shotgun.Core.Output.SaveFolderPath.IsUsable(s.SaveFolder))
        {
            // The folder row refuses these; a relative path would resolve against whatever the working directory is.
            issues.Add($"save folder '{s.SaveFolder}' is not a full folder path, using the default folder");
            s = s with { SaveFolder = null };
        }
        if (s.NextCounter < 1)
        {
            issues.Add($"file name counter {s.NextCounter} is below 1, using 1");
            s = s with { NextCounter = 1 };
        }
        if (s.FolderTimeoutSeconds is < MinTimeoutSeconds or > MaxTimeoutSeconds)
        {
            int clamped = Math.Clamp(s.FolderTimeoutSeconds, MinTimeoutSeconds, MaxTimeoutSeconds);
            issues.Add($"folder timeout {s.FolderTimeoutSeconds} s out of range, using {clamped} s");
            s = s with { FolderTimeoutSeconds = clamped };
        }
        return s.Unknown is { Count: 0 } ? s with { Unknown = null } : s;
    }
}

public sealed record EditorSettings
{
    public const string AccentColor = "accent";

    /// <summary>"accent" (Shotgun's accent colour, docs/SETTINGS.md 5.1) or "#RRGGBB". The editor remembers the last colour picked here.</summary>
    public string DefaultColor { get; set; } = AccentColor;

    /// <summary>The editor remembers the last stroke size picked here.</summary>
    public StrokeSize DefaultStroke { get; set; } = StrokeSize.Medium;

    [JsonExtensionData]
    public UnknownJsonMembers? Unknown { get; set; }

    public EditorSettings Normalize(ICollection<string> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        var s = this;
        var color = global::Shotgun.Core.Editor.EditorPalette.Normalize(s.DefaultColor);
        if (color != s.DefaultColor)
        {
            if (!string.IsNullOrWhiteSpace(s.DefaultColor)) issues.Add($"invalid editor colour '{s.DefaultColor}', using {color}");
            s = s with { DefaultColor = color };
        }
        var stroke = AppSettings.RepairEnum(s.DefaultStroke, StrokeSize.Medium, "stroke size", issues);
        if (stroke != s.DefaultStroke) s = s with { DefaultStroke = stroke };
        return s.Unknown is { Count: 0 } ? s with { Unknown = null } : s;
    }
}

public sealed record GeneralSettings
{
    /// <summary>HKCU Run key; off by default (V1.md 1.1). A cache of the Run key's state: the Settings row reads the
    /// Run key itself, through its own value source (docs/SETTINGS.md 4.1).</summary>
    public bool LaunchAtSignIn { get; set; }

    /// <summary>Dark for a new profile (docs/SETTINGS.md 5); a saved value is kept as it is.</summary>
    public ThemePreference Theme { get; set; } = ThemePreference.Dark;

    [JsonExtensionData]
    public UnknownJsonMembers? Unknown { get; set; }

    public GeneralSettings Normalize(ICollection<string> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        var s = this;
        var theme = AppSettings.RepairEnum(s.Theme, ThemePreference.Dark, "theme", issues);
        if (theme != s.Theme) s = s with { Theme = theme };
        return s.Unknown is { Count: 0 } ? s with { Unknown = null } : s;
    }
}
