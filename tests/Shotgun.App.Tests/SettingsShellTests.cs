using System.Reflection;
using System.Text.Json;
using Avalonia.Input;
using Shotgun.App.Editor;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Settings.Rendering;
using Shotgun.App.Shell;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Tests;

/// <summary>
/// The pages' descriptors against the settings model (docs/SETTINGS.md 9): every leaf of <see cref="AppSettings"/> has a
/// descriptor or is state, never both; the lens laws hold for every registered descriptor; and each page is well formed.
/// </summary>
public sealed class SettingsCoverageTests
{
    /// <summary>
    /// TEMPORARY: members the Capture and Output pages of the next phase (docs/SETTINGS.md 10, phase 4) give rows to.
    /// Printed by <see cref="Every_leaf_has_a_descriptor_or_is_state_never_both"/>; it must be empty by the end of
    /// that phase.
    /// </summary>
    internal static readonly IReadOnlyList<string> NotYetMigrated =
    [
        "capture.hotkey",
        "capture.annotate",
        "output.copyToClipboard",
        "output.saveToFolder",
        "output.saveFolder",
        "output.fileNamePattern",
        "output.folderTimeoutSeconds",
    ];

    /// <summary>Every page registered in <c>AppHost.Compose</c>.</summary>
    internal static IReadOnlyList<SettingsPage> Pages { get; } = [EditorSettingsPage.Build(), GeneralSettingsPage.Build()];

    internal static IReadOnlyList<SettingDescriptor> Descriptors { get; } = [.. Pages.SelectMany(p => p.Descriptors)];

    private static readonly AppSettings Sample = new()
    {
        Capture = new CaptureSettings { Annotate = AnnotateMode.OnScreen },
        Output = new OutputSettings { CopyToClipboard = false, SaveFolder = @"\\nas\shots", FolderTimeoutSeconds = 30, FileNamePattern = "{counter}" },
        Editor = new EditorSettings { DefaultColor = "#E53935", DefaultStroke = StrokeSize.Large },
        General = new GeneralSettings { Theme = ThemePreference.Light, LaunchAtSignIn = true },
    };

    /// <summary>The leaves of <see cref="AppSettings"/>: every member of every section, but not <c>Version</c> and not
    /// the unknown-member holders.</summary>
    internal static IReadOnlyList<string> Leaves()
    {
        static bool IsExtension(PropertyInfo p) => p.GetCustomAttribute<System.Text.Json.Serialization.JsonExtensionDataAttribute>() != null;
        static string Camel(string n) => JsonNamingPolicy.CamelCase.ConvertName(n);
        var leaves = new List<string>();
        foreach (var section in typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!section.PropertyType.IsClass || section.PropertyType == typeof(string) || IsExtension(section)) continue;
            foreach (var member in section.PropertyType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!IsExtension(member)) leaves.Add(Camel(section.Name) + "." + Camel(member.Name));
            }
        }
        return leaves;
    }

    [Fact]
    public void Every_leaf_has_a_descriptor_or_is_state_never_both()
    {
        var described = Descriptors.Select(d => d.Key.Path).ToHashSet(StringComparer.Ordinal);
        var state = SettingsSchema.StateKeys.Keys.Select(k => k.Path).ToHashSet(StringComparer.Ordinal);
        var leaves = Leaves();
        Assert.Equal(12, leaves.Count); // a new member needs a descriptor or a StateKeys entry: update this count with it
        var problems = new List<string>();
        foreach (var leaf in leaves)
        {
            int homes = (described.Contains(leaf) ? 1 : 0) + (state.Contains(leaf) ? 1 : 0) + (NotYetMigrated.Contains(leaf) ? 1 : 0);
            if (homes == 0) problems.Add($"{leaf}: no descriptor, not in StateKeys");
            if (homes > 1) problems.Add($"{leaf}: in more than one of descriptors, StateKeys and the not-yet-migrated list");
        }
        foreach (var key in described.Concat(NotYetMigrated)) if (!leaves.Contains(key)) problems.Add($"{key}: not a member of AppSettings");
        Assert.Empty(problems);
        TestContext.Current.SendDiagnosticMessage($"not yet migrated (must be empty by the end of the Capture and Output phase): {string.Join(", ", NotYetMigrated)}");
        TestContext.Current.TestOutputHelper?.WriteLine($"not yet migrated ({NotYetMigrated.Count}): {string.Join(", ", NotYetMigrated)}");
    }

    public static TheoryData<string> DescriptorKeys()
    {
        var data = new TheoryData<string>();
        foreach (var d in Descriptors) data.Add(d.Key.Path);
        return data;
    }

    [Theory]
    [MemberData(nameof(DescriptorKeys))]
    public void Every_registered_descriptor_keeps_the_lens_laws_and_its_default(string key)
    {
        var d = Descriptors.Single(x => x.Key.Path == key);
        Assert.Empty(d.CheckLaws(Sample));
        Assert.Empty(d.CheckLaws(new AppSettings()));
    }

    [Fact]
    public void Keys_page_ids_and_section_ids_are_unique()
    {
        Assert.Empty(SettingsSchema.DuplicateKeys(Descriptors));
        Assert.Equal(Pages.Count, Pages.Select(p => p.Id).Distinct().Count());
        foreach (var p in Pages)
        {
            Assert.Equal(p.Sections.Count, p.Sections.Select(s => s.Id).Distinct().Count());
            var rows = p.Sections.SelectMany(s => s.Rows).Select(r => r.Id).ToList();
            Assert.Equal(rows.Count, rows.Distinct().Count());
            Assert.All(p.Sections, s => Assert.DoesNotContain('#', s.Id));
        }
    }

    [Fact]
    public void Every_row_has_what_its_editor_needs()
    {
        foreach (var row in Pages.SelectMany(p => p.Sections).SelectMany(s => s.Rows).OfType<SettingRow>())
        {
            var d = row.Descriptor;
            var t = d.GetType().GetGenericArguments()[0];
            switch (d.Hint)
            {
                case EditorHint.Toggle: Assert.Equal(typeof(bool), t); break;
                case EditorHint.Text: Assert.Equal(typeof(string), t); break;
                case EditorHint.Choice: Assert.NotNull(d.GetType().GetProperty("Choices")!.GetValue(d)); break;
                case EditorHint.Number: Assert.NotNull(d.GetType().GetProperty("Range")!.GetValue(d)); break;
                case EditorHint.Custom: Assert.NotNull(row.CustomEditor); break;
            }
            Assert.False(string.IsNullOrWhiteSpace(d.Name));
            Assert.False(string.IsNullOrWhiteSpace(d.Description));
        }
    }

    [Fact]
    public void Choice_layout_follows_the_descriptions_unless_set()
    {
        Assert.Equal(ChoiceLayout.Cards, new SettingRow(GeneralSettingsPage.Theme).EffectiveLayout(GeneralSettingsPage.Theme));
        Assert.Equal(ChoiceLayout.Segments, new SettingRow(EditorSettingsPage.DefaultStroke).EffectiveLayout(EditorSettingsPage.DefaultStroke));
        Assert.Equal(ChoiceLayout.Segments, (new SettingRow(GeneralSettingsPage.Theme) { Layout = ChoiceLayout.Segments }).EffectiveLayout(GeneralSettingsPage.Theme));
    }

    [Fact]
    public void Launch_at_sign_in_reads_its_own_source()
    {
        var row = GeneralSettingsPage.Build().Sections.SelectMany(s => s.Rows).OfType<SettingRow>().Single(r => r.Descriptor == GeneralSettingsPage.LaunchAtSignIn);
        Assert.IsType<Func<RowContext, IValueSource<bool>>>(row.SourceFactory);
    }

    [Fact]
    public void Output_timeout_range_matches_the_model()
    {
        // The next phase's "Give up after" row (docs/SETTINGS.md 4.3) uses the model's own range.
        Assert.Equal(1, OutputSettings.MinTimeoutSeconds);
        Assert.Equal(120, OutputSettings.MaxTimeoutSeconds);
    }
}

/// <summary>Alt+digit routing and the undo keys (docs/SETTINGS.md 2.4).</summary>
public sealed class ShellKeysTests
{
    [Theory]
    [InlineData(PhysicalKey.Digit1, 0)]
    [InlineData(PhysicalKey.Digit3, 2)]
    [InlineData(PhysicalKey.Digit5, 4)]
    public void Alt_digit_opens_the_screen_in_rail_order(PhysicalKey physical, int index)
    {
        // The logical key does not matter (AZERTY's digit row sends other symbols): the physical key does.
        Assert.Equal((ShellCommand.Screen, index), ShellKeys.Route(Key.Oem7, physical, KeyModifiers.Alt, inTextBox: false, recording: false, screenCount: 5));
        // Alt+digit works from inside a text box too.
        Assert.Equal((ShellCommand.Screen, index), ShellKeys.Route(Key.None, physical, KeyModifiers.Alt, inTextBox: true, recording: false, screenCount: 5));
    }

    [Theory]
    [InlineData(PhysicalKey.Digit6, KeyModifiers.Alt)]          // past the last screen
    [InlineData(PhysicalKey.Digit0, KeyModifiers.Alt)]          // 0 opens nothing
    [InlineData(PhysicalKey.NumPad1, KeyModifiers.Alt)]         // Alt+number pad types a character code
    [InlineData(PhysicalKey.Digit1, KeyModifiers.None)]
    [InlineData(PhysicalKey.Digit1, KeyModifiers.Alt | KeyModifiers.Control)] // AltGr
    [InlineData(PhysicalKey.Digit1, KeyModifiers.Alt | KeyModifiers.Shift)]
    public void Other_digits_and_modifiers_open_nothing(PhysicalKey physical, KeyModifiers modifiers) =>
        Assert.Equal(ShellCommand.None, ShellKeys.Route(Key.D1, physical, modifiers, inTextBox: false, recording: false, screenCount: 5).Command);

    [Fact]
    public void Undo_and_redo_keys_follow_the_layout_letters_and_skip_text_boxes()
    {
        Assert.Equal(ShellCommand.Undo, ShellKeys.Route(Key.Z, PhysicalKey.Y, KeyModifiers.Control, false, false, 3).Command); // QWERTZ: Z is where Y is
        Assert.Equal(ShellCommand.Redo, ShellKeys.Route(Key.Y, PhysicalKey.Z, KeyModifiers.Control, false, false, 3).Command);
        Assert.Equal(ShellCommand.Redo, ShellKeys.Route(Key.Z, PhysicalKey.Z, KeyModifiers.Control | KeyModifiers.Shift, false, false, 3).Command);
        Assert.Equal(ShellCommand.None, ShellKeys.Route(Key.Z, PhysicalKey.Z, KeyModifiers.Control, inTextBox: true, false, 3).Command);
        Assert.Equal(ShellCommand.None, ShellKeys.Route(Key.Y, PhysicalKey.Y, KeyModifiers.Control, inTextBox: true, false, 3).Command);
        Assert.Equal(ShellCommand.None, ShellKeys.Route(Key.Z, PhysicalKey.Z, KeyModifiers.Alt, false, false, 3).Command);
    }

    [Fact]
    public void A_recording_control_has_priority_over_every_shortcut()
    {
        Assert.Equal(ShellCommand.None, ShellKeys.Route(Key.D1, PhysicalKey.Digit1, KeyModifiers.Alt, false, recording: true, 5).Command);
        Assert.Equal(ShellCommand.None, ShellKeys.Route(Key.Z, PhysicalKey.Z, KeyModifiers.Control, false, recording: true, 5).Command);
    }

    [Fact]
    public void Shortcut_labels() => Assert.Equal(["Alt+1", "Alt+9", null], new[] { ShellKeys.ShortcutFor(0), ShellKeys.ShortcutFor(8), ShellKeys.ShortcutFor(9) });
}

/// <summary>The temporary flags of this phase.</summary>
public sealed class SettingsNextOptionsTests
{
    [Fact]
    public void Open_settings_next_takes_an_optional_deep_link()
    {
        var withLink = AppOptions.Parse(["--open-settings-next", "general#general.launchAtSignIn", "--on-monitor", "1"]);
        Assert.True(withLink.OpenSettingsNext);
        Assert.Equal("general#general.launchAtSignIn", withLink.OpenSettingsNextLink);
        Assert.Equal("1", withLink.OnMonitor);
        var bare = AppOptions.Parse(["--open-settings-next", "--exit-after", "5"]);
        Assert.True(bare.OpenSettingsNext);
        Assert.Null(bare.OpenSettingsNextLink);
        Assert.Equal(5, bare.ExitAfterSeconds);
        Assert.False(bare.IsAutomated); // like --open-settings: a window for a person
    }

    [Theory]
    [InlineData("--selftest-settings-next")]
    [InlineData("--measure-settings")]
    public void The_harness_flags_are_automated_and_need_an_isolated_profile(string flag)
    {
        Assert.Throws<FormatException>(() => AppOptions.Parse([flag]));
        Assert.True(AppOptions.Parse([flag, "--profile-dir", @"C:\t"]).IsAutomated);
    }
}

/// <summary>"On this page" selection for given offsets (docs/SETTINGS.md 2.4).</summary>
public sealed class AnchorSelectionTests
{
    private static readonly double[] Tops = [0, 300, 700, 1100];

    [Theory]
    [InlineData(0, 0)]       // top
    [InlineData(209, 0)]     // 300 is 91 px below the offset: not yet
    [InlineData(210, 1)]     // 300 is exactly 90 px below: section 1
    [InlineData(650, 2)]
    [InlineData(1009, 2)]
    [InlineData(1010, 3)]
    public void The_last_section_whose_top_is_within_90_px_of_the_offset(double offset, int expected) =>
        Assert.Equal(expected, AnchorSelection.Select(Tops, offset, viewport: 400, extent: 1600));

    [Fact]
    public void At_the_end_of_a_page_that_scrolls_the_last_entry_wins()
    {
        // Short last section: it never reaches the top, but at the end of the scroll range it is the current one.
        Assert.Equal(3, AnchorSelection.Select([0, 300, 700, 1500], offset: 1200, viewport: 400, extent: 1600));
        Assert.Equal(2, AnchorSelection.Select([0, 300, 700, 1500], offset: 1150, viewport: 400, extent: 1600));
    }

    [Fact]
    public void A_page_that_does_not_scroll_highlights_by_position_only()
    {
        Assert.Equal(0, AnchorSelection.Select([0, 150, 300], offset: 0, viewport: 600, extent: 500));
        Assert.Equal(-1, AnchorSelection.Select([], 0, 100, 100));
    }

    [Theory]
    [InlineData(700, 680)]    // 20 px below the top
    [InlineData(10, 0)]       // cannot scroll above the top
    [InlineData(1500, 1200)]  // nor past the end
    public void Revealing_puts_the_card_20_px_below_the_top_within_the_range(double cardTop, double expected) =>
        Assert.Equal(expected, AnchorSelection.RevealOffset(cardTop, viewport: 400, extent: 1600));
}

/// <summary>The screen registry and the attention hub (docs/SETTINGS.md 2.3, 2.5, 7).</summary>
public sealed class ShellRegistryTests
{
    private sealed class FakeScreen(string id) : IScreen
    {
        public string Id => id;

        public string Title => id;

        public string Glyph => "";

        public Attention Attention => Attention.None;

        public event Action? AttentionChanged
        {
            add { }
            remove { }
        }

        public bool Disposed { get; private set; }

        public Avalonia.Controls.Control CreateView(ScreenContext context) => throw new NotSupportedException();

        public void OnActivated()
        {
        }

        public void OnDeactivated()
        {
        }

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Factories_are_counted_only_when_they_run_and_ids_are_unique()
    {
        var r = new ScreenRegistry();
        r.Add(new ScreenRegistration("status", 100, AtBottom: true, () => new FakeScreen("status")));
        r.Add(new ScreenRegistration("general", 40, AtBottom: false, () => new FakeScreen("general")));
        r.Add(new ScreenRegistration("editor", 30, AtBottom: false, () => new FakeScreen("editor")));
        Assert.Equal(0, r.FactoryCalls);
        Assert.Equal(["editor", "general", "status"], r.Registrations.Select(x => x.Id));
        Assert.Throws<InvalidOperationException>(() => r.Add(new ScreenRegistration("General", 1, false, () => new FakeScreen("x"))));
        Assert.Throws<ArgumentException>(() => r.Add(new ScreenRegistration("a#b", 1, false, () => new FakeScreen("a#b"))));
        Assert.Equal(0, r.FactoryCalls);
        Assert.Equal("general", r.Create(r.Registrations[1]).Id);
        Assert.Equal(1, r.FactoryCalls);
    }

    [Fact]
    public void A_factory_that_makes_another_screen_is_refused()
    {
        var r = new ScreenRegistry();
        var wrong = new FakeScreen("other");
        r.Add(new ScreenRegistration("editor", 30, false, () => wrong));
        Assert.Throws<InvalidOperationException>(() => r.Create(r.Registrations[0]));
        Assert.True(wrong.Disposed);
    }

    [Fact]
    public void The_hub_keeps_the_worst_state_per_screen_and_raises_only_on_change()
    {
        var hub = new AttentionHub();
        var raised = new List<string>();
        hub.Changed += raised.Add;
        Assert.True(hub.ForScreen("output").IsNone);
        hub.Set("output#spool", Attention.Warning("2 images are waiting"));
        hub.Set("output#spool", Attention.Warning("2 images are waiting"));
        hub.Set("output#folder", Attention.Error("unreachable"));
        hub.Set("outputs", Attention.Error("another screen whose id starts the same"));
        Assert.Equal(AttentionLevel.Error, hub.ForScreen("output").Level);
        Assert.Equal("unreachable", hub.ForScreen("output").Reason);
        hub.Set("output#folder", Attention.None);
        Assert.Equal(AttentionLevel.Warning, hub.ForScreen("output").Level);
        Assert.Equal(["output#spool", "output#folder", "outputs", "output#folder"], raised);
        Assert.Equal("output", AttentionHub.ScreenOf("output#folder"));
        Assert.Equal("capture", AttentionHub.ScreenOf("capture"));
    }
}
