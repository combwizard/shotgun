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
/// Everything persisted in settings.json (V1.md 1.6). Treat instances as immutable and change them with <c>with</c>.
/// The accessors are <c>set</c>, not <c>init</c>, on purpose: the System.Text.Json source generator constructs
/// init-only properties through an object initializer and so overwrites the defaults of members missing from the
/// file with default(T) (FRICTION P1-11). Unknown JSON members are ignored and missing ones keep their defaults.
/// </summary>
public sealed record AppSettings
{
    /// <summary>2: <c>capture.annotate</c> replaced the bool <c>capture.openEditorAfterCapture</c> (migrated on load).</summary>
    public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;

    public CaptureSettings Capture { get; set; } = new();

    public OutputSettings Output { get; set; } = new();

    public EditorSettings Editor { get; set; } = new();

    public GeneralSettings General { get; set; } = new();

    /// <summary>
    /// Replaces invalid or missing values with defaults. <paramref name="issues"/> lists what was fixed (logged
    /// on load). A null section (e.g. <c>"capture": null</c>) is treated as missing.
    /// </summary>
    public AppSettings Normalize(out IReadOnlyList<string> issues)
    {
        var list = new List<string>();
        var capture = Capture ?? new CaptureSettings();
        var output = Output ?? new OutputSettings();
        var editor = Editor ?? new EditorSettings();
        var general = General ?? new GeneralSettings();
        if (Capture == null) list.Add("capture section missing");
        if (Output == null) list.Add("output section missing");
        if (Editor == null) list.Add("editor section missing");
        if (General == null) list.Add("general section missing");

        if (capture.LegacyOpenEditorAfterCapture is { } legacy)
        {
            // A version 1 file: "openEditorAfterCapture": true / false becomes "annotate": "Window" / "Off". Version 2
            // never writes the old key, so it only meets an "annotate" of its own in a hand-edited file: an annotate
            // other than the default then wins.
            if (capture.Annotate == AnnotateMode.Window)
            {
                var migrated = legacy ? AnnotateMode.Window : AnnotateMode.Off;
                list.Add($"migrated openEditorAfterCapture {(legacy ? "true" : "false")} to annotate {migrated}");
                capture = capture with { Annotate = migrated };
            }
            capture = capture with { LegacyOpenEditorAfterCapture = null };
        }
        if (!Enum.IsDefined(capture.Annotate))
        {
            list.Add($"invalid annotate mode {(int)capture.Annotate}, using {AnnotateMode.Window}");
            capture = capture with { Annotate = AnnotateMode.Window };
        }
        if (!capture.Hotkey.IsValid)
        {
            list.Add($"invalid hotkey '{capture.Hotkey}', using {HotkeyChord.Default}");
            capture = capture with { Hotkey = HotkeyChord.Default };
        }
        if (string.IsNullOrWhiteSpace(output.FileNamePattern))
        {
            list.Add("empty file name pattern, using the default");
            output = output with { FileNamePattern = OutputSettings.DefaultFileNamePattern };
        }
        if (output.SaveFolder != null && string.IsNullOrWhiteSpace(output.SaveFolder))
        {
            output = output with { SaveFolder = null };
        }
        if (output.NextCounter < 1)
        {
            list.Add($"file name counter {output.NextCounter} is below 1, using 1");
            output = output with { NextCounter = 1 };
        }
        if (output.FolderTimeoutSeconds is < OutputSettings.MinTimeoutSeconds or > OutputSettings.MaxTimeoutSeconds)
        {
            int clamped = Math.Clamp(output.FolderTimeoutSeconds, OutputSettings.MinTimeoutSeconds, OutputSettings.MaxTimeoutSeconds);
            list.Add($"folder timeout {output.FolderTimeoutSeconds} s out of range, using {clamped} s");
            output = output with { FolderTimeoutSeconds = clamped };
        }
        var color = global::Shotgun.Core.Editor.EditorPalette.Normalize(editor.DefaultColor);
        if (color != editor.DefaultColor)
        {
            if (!string.IsNullOrWhiteSpace(editor.DefaultColor)) list.Add($"invalid editor colour '{editor.DefaultColor}', using {color}");
            editor = editor with { DefaultColor = color };
        }
        if (!Enum.IsDefined(editor.DefaultStroke))
        {
            list.Add($"invalid stroke size {(int)editor.DefaultStroke}");
            editor = editor with { DefaultStroke = StrokeSize.Medium };
        }
        if (!Enum.IsDefined(general.Theme))
        {
            list.Add($"invalid theme {(int)general.Theme}");
            general = general with { Theme = ThemePreference.System };
        }

        issues = list;
        return this with { Version = CurrentVersion, Capture = capture, Output = output, Editor = editor, General = general };
    }
}

public sealed record CaptureSettings
{
    public HotkeyChord Hotkey { get; set; } = HotkeyChord.Default;

    /// <summary>Where annotating happens after the hotkey. A version 1 file has <see cref="LegacyOpenEditorAfterCapture"/>
    /// instead; <see cref="AppSettings.Normalize"/> migrates it on load.</summary>
    public AnnotateMode Annotate { get; set; } = AnnotateMode.Window;

    /// <summary>Version 1's "open the editor after capture": read for the migration only, never written.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("openEditorAfterCapture")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyOpenEditorAfterCapture { get; set; }
}

public sealed record OutputSettings
{
    public const string DefaultFileNamePattern = global::Shotgun.Core.Output.FileNamePattern.Default;
    public const int MinTimeoutSeconds = 1;
    public const int MaxTimeoutSeconds = 120;

    public bool CopyToClipboard { get; set; } = true;

    public bool SaveToFolder { get; set; } = true;

    /// <summary>Target folder; null means the default (<c>Pictures\Shotgun</c>, or the profile's when isolated).</summary>
    public string? SaveFolder { get; set; }

    /// <summary>Tokens: see <c>Shotgun.Core.Output.FileNamePattern</c>. Sanitized when used, so any text is safe here.</summary>
    public string FileNamePattern { get; set; } = DefaultFileNamePattern;

    /// <summary>Next value of the <c>{counter}</c> token; advanced only when the pattern uses it.</summary>
    public int NextCounter { get; set; } = 1;

    /// <summary>How long a move to the save folder may take before the image is reported as kept in the spool.</summary>
    public int FolderTimeoutSeconds { get; set; } = 10;
}

public sealed record EditorSettings
{
    public const string AccentColor = "accent";

    /// <summary>"accent" (system accent colour) or "#RRGGBB". The editor remembers the last colour picked here.</summary>
    public string DefaultColor { get; set; } = AccentColor;

    /// <summary>The editor remembers the last stroke size picked here.</summary>
    public StrokeSize DefaultStroke { get; set; } = StrokeSize.Medium;
}

public sealed record GeneralSettings
{
    /// <summary>HKCU Run key; off by default (V1.md 1.1).</summary>
    public bool LaunchAtSignIn { get; set; }

    public ThemePreference Theme { get; set; } = ThemePreference.System;
}
