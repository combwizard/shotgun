using Shotgun.App.Settings.Controls;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Shell;
using Shotgun.Core.Editor;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Editor;

/// <summary>
/// The Editor page (docs/SETTINGS.md 4.3): what a new annotation starts with. Both values are also written by the
/// editor, which remembers the last colour and stroke picked (a setting with another writer, 3.4); the history's stale
/// check covers that.
/// </summary>
internal static class EditorSettingsPage
{
    public const string Id = "editor";

    public static readonly SettingDescriptor<string> DefaultColor = new(
        new("editor.defaultColor"), "Colour",
        "For new annotations. The accent colour is the one the capture frame uses.",
        EditorHint.Custom,
        new(s => s.Editor.DefaultColor, (s, v) => s with { Editor = s.Editor with { DefaultColor = v } }),
        EditorSettings.AccentColor)
    {
        Validate = v => EditorPalette.Normalize(v) == v ? null : new Validation(Severity.Error, "Pick one of the palette's colours."),
        Keywords = ["color", "colour", "palette", "annotation"],
    };

    public static readonly SettingDescriptor<StrokeSize> DefaultStroke = new(
        new("editor.defaultStroke"), "Stroke",
        "Line width, text size, step size and pixelate block of new annotations.",
        EditorHint.Choice,
        new(s => s.Editor.DefaultStroke, (s, v) => s with { Editor = s.Editor with { DefaultStroke = v } }),
        StrokeSize.Medium)
    {
        Choices = [new(StrokeSize.Small, "Thin", null), new(StrokeSize.Medium, "Medium", null), new(StrokeSize.Large, "Thick", null)],
        Keywords = ["width", "size", "thickness", "line"],
    };

    public static IReadOnlyList<SettingDescriptor> Descriptors { get; } = [DefaultColor, DefaultStroke];

    public static SettingsPage Build() => new(Id, "Editor", "Annotation defaults",
        "What a new annotation starts with. The editor also remembers the last colour and stroke you pick, so these change as you work.",
        "",
        [
            new SettingsSection("defaults", "Defaults", "New annotations",
            [
                new SettingRow(DefaultColor, CustomEditor: ctx => new PaletteField(ctx.Binding<string>(), AppServices.FixedAccent)),
                new SettingRow(DefaultStroke) { Layout = ChoiceLayout.Segments },
            ]),
        ]);
}
