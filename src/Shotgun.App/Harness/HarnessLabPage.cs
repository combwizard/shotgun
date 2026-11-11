using Shotgun.App.Settings.Pages;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Harness;

/// <summary>
/// A page registered only by <c>--selftest-settings-next</c>: the generic editors that no page of this phase uses yet
/// (the slider with its number box, the text box, a row disabled by <c>EnabledWhen</c>, choice cards over a
/// three-way enum), over real settings, and enough rows to scroll, for the anchor checks. The Capture and Output
/// pages of the next phase declare their own descriptors for these members; this page is not one of them and is not
/// in the coverage test.
/// </summary>
internal static class HarnessLabPage
{
    public const string Id = "lab";

    public static readonly SettingDescriptor<bool> SaveToFolder = new(
        new("output.saveToFolder"), "Save to a folder", "Harness: the switch that enables the file-name row below.", EditorHint.Toggle,
        new(s => s.Output.SaveToFolder, (s, v) => s with { Output = s.Output with { SaveToFolder = v } }), true);

    public static readonly SettingDescriptor<int> Timeout = new(
        new("output.folderTimeoutSeconds"), "Give up after", "Harness: a number with a range, a step and a unit.", EditorHint.Number,
        new(s => s.Output.FolderTimeoutSeconds, (s, v) => s with { Output = s.Output with { FolderTimeoutSeconds = v } }), 10)
    {
        Range = new(OutputSettings.MinTimeoutSeconds, OutputSettings.MaxTimeoutSeconds, 1, "s"),
    };

    public static readonly SettingDescriptor<string> Pattern = new(
        new("output.fileNamePattern"), "File name", "Harness: a text row with validation, disabled while Save to a folder is off.", EditorHint.Text,
        new(s => s.Output.FileNamePattern, (s, v) => s with { Output = s.Output with { FileNamePattern = v } }), OutputSettings.DefaultFileNamePattern)
    {
        EnabledWhen = s => s.Output.SaveToFolder,
        Validate = v => FileNamePattern.Validate(v) is { IsValid: false } r ? new Validation(Severity.Error, r.Error + ". The last valid pattern stays in use.") : null,
    };

    public static readonly SettingDescriptor<AnnotateMode> Annotate = new(
        new("capture.annotate"), "Where the tools are", "Harness: choice cards with descriptions.", EditorHint.Choice,
        new(s => s.Capture.Annotate, (s, v) => s with { Capture = s.Capture with { Annotate = v } }), AnnotateMode.Window)
    {
        Choices =
        [
            new(AnnotateMode.Window, "In the editor window", "A window opens with the capture"),
            new(AnnotateMode.OnScreen, "On the screen", "Annotate where you captured"),
            new(AnnotateMode.Off, "Off", "Straight to the outputs"),
        ],
    };

    public static SettingsPage Build()
    {
        var notes = Enumerable.Range(1, 6)
            .Select(i => (PageRow)new InfoRow($"lab.note{i}", $"Note {i}", "Synthetic text that makes the page tall enough to scroll, so the anchors can be checked.", _ => new Avalonia.Controls.Border { Width = 1 }))
            .ToList();
        return new SettingsPage(Id, "Lab", "Self-test page", "Generic editors over real settings, for the self-test only.", "",
        [
            new SettingsSection("switches", "Switches", "A toggle row", [new SettingRow(SaveToFolder)]),
            new SettingsSection("numbers", "Numbers", "Slider, box and unit", [new SettingRow(Timeout)]),
            new SettingsSection("text", "Text", "Validation keeps the last valid value", [new SettingRow(Pattern)]),
            new SettingsSection("choices", "Choices", "Cards with descriptions", [new SettingRow(Annotate)]),
            new SettingsSection("notes", "Notes", "Filler rows", notes),
        ]);
    }
}
