using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.Core.Tests;

/// <summary>
/// The schema types (docs/SETTINGS.md 4.1) and their laws. The pages, and so the real descriptors, come in a later
/// phase; <see cref="Descriptors"/> holds samples of every editor hint until then, and the pages' descriptors are fed
/// through the same <see cref="SettingDescriptor.CheckLaws"/>.
/// </summary>
public sealed class SettingsSchemaTests
{
    /// <summary>Sample descriptors over real members, one per hint.</summary>
    internal static IReadOnlyList<SettingDescriptor> Descriptors { get; } =
    [
        new SettingDescriptor<bool>(new("output.copyToClipboard"), "Copy to the clipboard", "", EditorHint.Toggle,
            new(s => s.Output.CopyToClipboard, (s, v) => s with { Output = s.Output with { CopyToClipboard = v } }), true),
        new SettingDescriptor<ThemePreference>(new("general.theme"), "App theme", "", EditorHint.Choice,
            new(s => s.General.Theme, (s, v) => s with { General = s.General with { Theme = v } }), ThemePreference.System)
        {
            Choices = [new(ThemePreference.Dark, "Dark", null), new(ThemePreference.Light, "Light", null), new(ThemePreference.System, "Follow Windows", null)],
        },
        new SettingDescriptor<int>(new("output.folderTimeoutSeconds"), "Give up after", "", EditorHint.Number,
            new(s => s.Output.FolderTimeoutSeconds, (s, v) => s with { Output = s.Output with { FolderTimeoutSeconds = v } }), 10)
        {
            Range = new(OutputSettings.MinTimeoutSeconds, OutputSettings.MaxTimeoutSeconds, 1, "s"),
        },
        new SettingDescriptor<string?>(new("output.saveFolder"), "Folder", "", EditorHint.Custom,
            new(s => s.Output.SaveFolder, (s, v) => s with { Output = s.Output with { SaveFolder = v } }), null)
        {
            EnabledWhen = s => s.Output.SaveToFolder,
        },
        new SettingDescriptor<string>(new("output.fileNamePattern"), "File name", "", EditorHint.Text,
            new(s => s.Output.FileNamePattern, (s, v) => s with { Output = s.Output with { FileNamePattern = v } }), OutputSettings.DefaultFileNamePattern),
    ];

    private static AppSettings Sample { get; } = new()
    {
        Capture = new CaptureSettings { Annotate = AnnotateMode.OnScreen },
        Output = new OutputSettings { CopyToClipboard = false, SaveFolder = @"\\nas\shots", FolderTimeoutSeconds = 30, FileNamePattern = "{counter}" },
        General = new GeneralSettings { Theme = ThemePreference.Dark },
    };

    public static TheoryData<int> Indexes()
    {
        var data = new TheoryData<int>();
        for (int i = 0; i < Descriptors.Count; i++) data.Add(i);
        return data;
    }

    [Theory]
    [MemberData(nameof(Indexes))]
    public void Every_descriptor_keeps_the_lens_laws_and_its_default(int index)
    {
        var d = Descriptors[index];
        Assert.Empty(d.CheckLaws(Sample));
        Assert.Empty(d.CheckLaws(new AppSettings()));
    }

    [Fact]
    public void Keys_are_unique() => Assert.Empty(SettingsSchema.DuplicateKeys(Descriptors));

    [Fact]
    public void Every_key_names_a_real_member_or_a_state_key()
    {
        var leaves = SettingsLeaves.All().Select(l => l.Key).ToHashSet();
        foreach (var d in Descriptors) Assert.Contains(d.Key, leaves);
        foreach (var k in SettingsSchema.StateKeys.Keys) Assert.Contains(k, leaves);
        Assert.DoesNotContain(Descriptors, d => SettingsSchema.IsState(d.Key));
    }

    [Fact]
    public void The_law_check_catches_a_broken_lens()
    {
        // Writes the wrong member, so get after set does not return the value.
        var wrongMember = new SettingDescriptor<bool>(new("output.saveToFolder"), "Save", "", EditorHint.Toggle,
            new(s => s.Output.SaveToFolder, (s, v) => s with { Output = s.Output with { CopyToClipboard = v } }), true);
        Assert.Contains(wrongMember.CheckLaws(Sample), p => p.Contains("then get returned", StringComparison.Ordinal));

        // Set has a side effect on another member, so setting the current value changes the settings.
        var sideEffect = new SettingDescriptor<int>(new("output.folderTimeoutSeconds"), "Timeout", "", EditorHint.Number,
            new(s => s.Output.FolderTimeoutSeconds, (s, v) => s with { Output = s.Output with { FolderTimeoutSeconds = v, NextCounter = s.Output.NextCounter + 1 } }), 10);
        Assert.Contains(sideEffect.CheckLaws(Sample), p => p.Contains("changed the settings", StringComparison.Ordinal));

        // A default that is not the model's.
        var wrongDefault = new SettingDescriptor<int>(new("output.folderTimeoutSeconds"), "Timeout", "", EditorHint.Number,
            new(s => s.Output.FolderTimeoutSeconds, (s, v) => s with { Output = s.Output with { FolderTimeoutSeconds = v } }), 15);
        Assert.Contains(wrongDefault.CheckLaws(Sample), p => p.Contains("default", StringComparison.Ordinal));

        var duplicate = SettingsSchema.DuplicateKeys([.. Descriptors, wrongDefault]);
        Assert.Equal([new SettingKey("output.folderTimeoutSeconds")], duplicate);
    }

    [Fact]
    public void State_keys_are_the_members_the_app_writes_for_itself_and_that_have_no_row()
    {
        // The editor's colour and stroke and launch at sign-in have rows, so they are settings (docs/SETTINGS.md 3.4).
        Assert.Equal(
            ["output.nextCounter"],
            SettingsSchema.StateKeys.Keys.Select(k => k.Path).Order(StringComparer.Ordinal));
        Assert.All(SettingsSchema.StateKeys.Values, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }
}
