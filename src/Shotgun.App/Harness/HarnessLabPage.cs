using Avalonia.Controls;
using Shotgun.App.Settings.Pages;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Harness;

/// <summary>
/// A page registered only by <c>--selftest-settings</c>, for what no real page exercises: the generic text editor
/// (the file name row is the bespoke <c>PatternField</c>) and a page tall enough to scroll, with enough sections for the
/// "On this page" checks. Its text row reads and writes a value in memory (<see cref="LabTextSource"/>), never
/// settings.json: every member of the settings has its row on a real page, so the lab declares no settings key and is
/// not in the coverage test. The slider, the number box, choice cards, switches, reset and <c>EnabledWhen</c> are
/// checked on the Output and Capture pages' real rows.
/// </summary>
internal static class HarnessLabPage
{
    public const string Id = "lab";

    public const string TextDefault = "lab {counter}";

    /// <summary>A text row with validation over a value in memory (its lens is never used: the row has its own source).</summary>
    public static readonly SettingDescriptor<string> Text = new(
        new("lab.text"), "Text", "Harness: a text row with validation (the file name rules), over a value in memory.", EditorHint.Text,
        new(_ => TextDefault, (s, _) => s), TextDefault)
    {
        Validate = v => FileNamePattern.Validate(v) is { IsValid: false } r ? new Validation(Severity.Error, r.Error + ". The last valid text stays in use.") : null,
        Samples = ["walk {counter}"],
    };

    public static SettingsPage Build()
    {
        static PageRow Note(string section, int i) =>
            new InfoRow($"lab.{section}{i}", $"Note {i}", "Synthetic text that makes the page tall enough to scroll, so the anchors can be checked.", _ => new Border { Width = 1 });
        return new SettingsPage(Id, "Lab", "Self-test page", "Generic editors no real page uses, for the self-test only.", "",
        [
            new SettingsSection("text", "Text", "Validation keeps the last valid value", [SettingRow.WithSource(Text, _ => new LabTextSource())]),
            new SettingsSection("first", "First", "Filler rows", [.. Enumerable.Range(1, 3).Select(i => Note("first", i))]),
            new SettingsSection("second", "Second", "Filler rows", [.. Enumerable.Range(1, 4).Select(i => Note("second", i))]),
            new SettingsSection("third", "Third", "Filler rows", [.. Enumerable.Range(1, 4).Select(i => Note("third", i))]),
            new SettingsSection("fourth", "Fourth", "Filler rows", [.. Enumerable.Range(1, 2).Select(i => Note("fourth", i))]),
        ]);
    }
}

/// <summary>The lab text row's value: in memory, never in settings.json; no gate.</summary>
internal sealed class LabTextSource : IValueSource<string>
{
    public string Current { get; private set; } = HarnessLabPage.TextDefault;

    public event Action? Changed;

    public ValueTask<CommitResult> CommitAsync(string value, ChangeOrigin origin)
    {
        if (value == Current) return new ValueTask<CommitResult>(CommitResult.Ok);
        Current = value;
        Changed?.Invoke();
        return new ValueTask<CommitResult>(CommitResult.Ok);
    }
}
