using System.Reflection;
using System.Text.Json;
using Avalonia.Input;
using Shotgun.App.Capture;
using Shotgun.App.Editor;
using Shotgun.App.Output;
using Shotgun.App.Settings;
using Shotgun.App.Settings.Controls;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Settings.Rendering;
using Shotgun.App.Shell;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Tests;

/// <summary>
/// The pages' descriptors against the settings model (docs/SETTINGS.md 9): every leaf of <see cref="AppSettings"/> has a
/// descriptor or is state, never both; the lens laws hold for every registered descriptor; and each page is well formed.
/// </summary>
public sealed class SettingsCoverageTests
{
    /// <summary>Every page <c>AppHost.Compose</c> registers (the same table, so a new page is covered here without edits).</summary>
    internal static IReadOnlyList<SettingsPage> Pages { get; } = [.. AppScreens.Pages.Select(p => p.Build())];

    internal static IReadOnlyList<SettingDescriptor> Descriptors { get; } = [.. Pages.SelectMany(p => p.Descriptors)];

    private static readonly AppSettings Sample = new()
    {
        Capture = new CaptureSettings { Annotate = AnnotateMode.OnScreen, Hotkey = new HotkeyChord(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x53) },
        Output = new OutputSettings { CopyToClipboard = false, SaveAlsoCopies = true, CopyAlsoSaves = true, SaveFolder = @"\\nas\shots", FolderTimeoutSeconds = 30, FileNamePattern = "{counter}" },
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
        // The reflection found the sections' members (the check below covers every one of them, a new one included).
        Assert.Contains("output.saveFolder", leaves);
        Assert.Contains("general.theme", leaves);
        var problems = new List<string>();
        foreach (var leaf in leaves)
        {
            int homes = (described.Contains(leaf) ? 1 : 0) + (state.Contains(leaf) ? 1 : 0);
            if (homes == 0) problems.Add($"{leaf}: no descriptor, not in StateKeys");
            if (homes > 1) problems.Add($"{leaf}: both a descriptor and in StateKeys");
        }
        foreach (var key in described) if (!leaves.Contains(key)) problems.Add($"{key}: not a member of AppSettings");
        Assert.Empty(problems);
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
    public void The_registration_table_matches_the_pages_it_builds()
    {
        Assert.NotEmpty(AppScreens.Pages);
        foreach (var r in AppScreens.Pages) Assert.Equal(r.Id, r.Build().Id);
        Assert.Equal(AppScreens.Pages.Count, AppScreens.Pages.Select(p => p.Order).Distinct().Count());
        var registry = new ScreenRegistry();
        AppScreens.RegisterAll(registry, new AttentionHub());
        Assert.Equal([.. AppScreens.Pages.OrderBy(p => p.Order).Select(p => p.Id), StatusScreen.Id], registry.Registrations.Select(r => r.Id));
        Assert.Equal(0, registry.FactoryCalls);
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
        // "Give up after" (docs/SETTINGS.md 4.3): 1 to 120 s, the model's own range, step 1.
        Assert.Equal(1, OutputSettings.MinTimeoutSeconds);
        Assert.Equal(120, OutputSettings.MaxTimeoutSeconds);
        Assert.Equal(new NumberRange(1, 120, 1, "s"), OutputSettingsPage.FolderTimeoutSeconds.Range);
    }

    [Fact]
    public void The_folder_rows_follow_save_to_a_folder()
    {
        var on = new AppSettings();
        var off = on with { Output = on.Output with { SaveToFolder = false } };
        foreach (var d in new SettingDescriptor[] { OutputSettingsPage.SaveFolder, OutputSettingsPage.FileNamePattern, OutputSettingsPage.FolderTimeoutSeconds })
        {
            Assert.True(d.EnabledWhen!(on), d.Key.Path);
            Assert.False(d.EnabledWhen!(off), d.Key.Path);
            // Copy also saves writes there too, so the folder can be set up with Save to a folder off.
            Assert.True(d.EnabledWhen!(off with { Output = off.Output with { CopyAlsoSaves = true } }), d.Key.Path);
        }
        Assert.Null(OutputSettingsPage.SaveToFolder.EnabledWhen);
        Assert.Null(OutputSettingsPage.CopyToClipboard.EnabledWhen);
        Assert.Null(OutputSettingsPage.SaveAlsoCopies.EnabledWhen);
        Assert.Null(OutputSettingsPage.CopyAlsoSaves.EnabledWhen);
        var folder = OutputSettingsPage.Build().Sections.Single(s => s.Id == "folder");
        Assert.Contains(folder.Rows, r => r is InfoRow { Id: OutputSettingsPage.SpoolRowId });
        Assert.Empty(folder.Validate!(on));
        Assert.Single(folder.Validate!(off with { Output = off.Output with { CopyToClipboard = false } }));
    }

    [Fact]
    public void The_shortcut_row_has_its_own_source_and_status_and_the_annotate_row_cards()
    {
        var row = CaptureSettingsPage.Build().Sections.SelectMany(s => s.Rows).OfType<SettingRow>().Single(r => r.Descriptor == CaptureSettingsPage.Hotkey);
        Assert.IsType<Func<RowContext, IValueSource<HotkeyChord>>>(row.SourceFactory);
        Assert.NotNull(row.CustomEditor);
        Assert.NotNull(row.Status);
        Assert.Equal(ChoiceLayout.Cards, new SettingRow(CaptureSettingsPage.Annotate).EffectiveLayout(CaptureSettingsPage.Annotate));
        Assert.Equal(["In the editor window", "On the screen", "Off"], CaptureSettingsPage.Annotate.Choices!.Select(c => c.Label));
    }

    [Theory]
    [InlineData("{yyyy}-{MM}-{dd}", true)]
    [InlineData("CON", true)]                 // allowed: the preview shows "_CON" and says why
    [InlineData("a:b?c", true)]
    [InlineData("{window} title", false)]     // unknown token
    [InlineData("   ", false)]                // empty
    [InlineData("...", false)]                // nothing left after sanitizing
    public void The_file_name_row_validates_with_the_pattern_rules(string pattern, bool valid)
    {
        var v = OutputSettingsPage.FileNamePattern.Validate!(pattern);
        Assert.Equal(valid, v == null);
        if (!valid) Assert.EndsWith("Files are still named with the pattern in use until this one is valid.", v!.Message, StringComparison.Ordinal);
        // The same pattern stored (hand-edited): the row says it is the one in use, and how it is made safe.
        var stored = StoredPatternStatus.Describe(pattern);
        Assert.Equal(valid, stored == null);
        if (!valid) Assert.StartsWith("This saved pattern is the one in use: ", stored!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stored_pattern_says_how_it_is_made_safe()
    {
        Assert.Contains("does not know {window}, so it is written into file names as text", StoredPatternStatus.Describe("{window} shot")!.Message, StringComparison.Ordinal);
        Assert.Contains("the default pattern", StoredPatternStatus.Describe("...")!.Message, StringComparison.Ordinal);
        Assert.Equal(Severity.Warning, StoredPatternStatus.Describe("{a}{b}")!.Severity);
    }

    [Fact]
    public void The_shortcut_row_refuses_a_chord_that_cannot_be_used()
    {
        Assert.Null(CaptureSettingsPage.Hotkey.Validate!(HotkeyChord.Default));
        Assert.Null(CaptureSettingsPage.Hotkey.Validate!(new HotkeyChord(HotkeyModifiers.None, 0x7B))); // F12 alone
        Assert.StartsWith("Add Ctrl", CaptureSettingsPage.Hotkey.Validate!(new HotkeyChord(HotkeyModifiers.None, 0x41))!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Reset_tooltips_say_what_the_default_is()
    {
        Assert.Equal("the default folder", OutputSettingsPage.SaveFolder.Format!(null));
        Assert.Equal(@"D:\Shots", OutputSettingsPage.SaveFolder.Format!(@"D:\Shots"));
    }
}

/// <summary>The folder box's text and the folder line (docs/SETTINGS.md 6): parsed and described without touching a disk.</summary>
public sealed class SaveFolderEntryTests
{
    [Theory]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("\"\"", null)]
    [InlineData(@"D:\Shots", @"D:\Shots")]
    [InlineData(@"  ""D:\Shots\""  ", @"D:\Shots")]      // "Copy as path", with a trailing separator
    [InlineData(@"D:\", @"D:\")]                           // a root keeps its separator
    [InlineData(@"\\nas\share\shots\", @"\\nas\share\shots")]
    public void Usable_entries_become_the_folder_or_the_default(string text, string? folder)
    {
        var p = SaveFolderEntry.Parse(text);
        Assert.True(p.IsValid);
        Assert.Equal(folder, p.Folder);
    }

    [Theory]
    [InlineData(@"relative\path")]
    [InlineData(@"D:shots")]           // drive-relative
    [InlineData(@"D:\shots\*")]
    [InlineData(@"D:\shots?")]
    [InlineData(@"C:\a:b")]            // an alternate data stream
    [InlineData("D:\\a\0b")]
    public void Unusable_entries_are_errors_that_change_nothing(string text)
    {
        var p = SaveFolderEntry.Parse(text);
        Assert.False(p.IsValid);
        Assert.StartsWith("Enter a full path", p.Error, StringComparison.Ordinal);
        Assert.NotNull(SaveFolderEntry.Problem(text.Trim()));
    }

    [Fact]
    public void A_stored_null_is_the_default_and_valid()
    {
        Assert.Null(SaveFolderEntry.Problem(null));
        Assert.Null(SaveFolderEntry.Problem(@"\\nas\share"));
        Assert.Null(OutputSettingsPage.SaveFolder.Validate!(null));
        Assert.NotNull(OutputSettingsPage.SaveFolder.Validate!("shots"));
    }

    [Fact]
    public async Task The_picker_never_starts_on_a_share()
    {
        Assert.Null(await SaveFolderEntry.SafePickerStartAsync(@"\\shotgun-test.invalid\share"));
        Assert.Null(await SaveFolderEntry.SafePickerStartAsync("//shotgun-test.invalid/share"));
        Assert.Null(await SaveFolderEntry.SafePickerStartAsync("relative"));
        Assert.Null(await SaveFolderEntry.SafePickerStartAsync(""));
    }

    [Theory]
    [InlineData("Reachable", @"D:\Shots", false, Severity.Info, "Images are saved here.")]
    [InlineData("Reachable", @"\\nas\shots", false, Severity.Info, "Network folder, reachable.")]
    [InlineData("WillBeCreated", @"D:\Shots", true, Severity.Info, "Default folder. The folder does not exist yet")]
    [InlineData("Unreachable", @"\\nas\shots", false, Severity.Warning, "Cannot be reached right now.")]
    [InlineData("Invalid", "x", false, Severity.Error, "This is not a usable folder path.")]
    public void The_folder_line_says_what_happens_to_the_images(string status, string folder, bool isDefault, Severity severity, string start)
    {
        // FolderStatus is internal: a public test method takes its name.
        var v = FolderReachability.Describe(Enum.Parse<FolderStatus>(status), folder, isDefault);
        Assert.Equal(severity, v.Severity);
        Assert.StartsWith(start, v.Message, StringComparison.Ordinal);
    }
}

/// <summary>
/// The capture hotkey's registration and its gate (docs/SETTINGS.md 3.3): register first, keep the old chord on failure,
/// pauses for a recording, the automated runs' probe-only rule. With a fake registrar: no RegisterHotKey, no window.
/// </summary>
public sealed class HotkeyGateTests
{
    private static readonly HotkeyChord A = new(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x86);
    private static readonly HotkeyChord B = new(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x84);
    private static readonly HotkeyChord C = new(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x85);

    private sealed class FakeRegistrar : IHotkeyRegistrar
    {
        public HashSet<HotkeyChord> TakenElsewhere { get; } = [];

        public HotkeyChord? Registered { get; private set; }

        public List<string> Calls { get; } = [];

        public HotkeyRegistration Register(HotkeyChord chord)
        {
            Registered = null;
            Calls.Add("register " + chord);
            if (TakenElsewhere.Contains(chord)) return new HotkeyRegistration(chord, false, HotkeyRegistration.ErrorHotkeyAlreadyRegistered);
            Registered = chord;
            return new HotkeyRegistration(chord, true, 0);
        }

        public void Unregister()
        {
            Calls.Add("unregister");
            Registered = null;
        }
    }

    private static AppSettings With(HotkeyChord c) => new() { Capture = new CaptureSettings { Hotkey = c } };

    [Fact]
    public async Task A_change_registers_the_new_chord_first()
    {
        var reg = new FakeRegistrar();
        var hk = new CaptureHotkey(reg, _ => true);
        hk.Register(A);
        var gate = new HotkeyGate(hk);
        Assert.True(gate.Applies(With(A), With(B)));
        Assert.False(gate.Applies(With(A), With(A) with { Output = new OutputSettings { CopyToClipboard = false } }));
        var r = await gate.TryApplyAsync(With(A), With(B));
        Assert.True(r.Applied);
        Assert.Equal(B, reg.Registered);
        Assert.Equal(B, hk.Status!.Chord);
        Assert.True(hk.Status.Success);
    }

    [Fact]
    public async Task A_taken_chord_is_refused_and_the_old_one_stays_registered()
    {
        var reg = new FakeRegistrar();
        var hk = new CaptureHotkey(reg, _ => true);
        hk.Register(A);
        reg.TakenElsewhere.Add(C);
        var r = await new HotkeyGate(hk).TryApplyAsync(With(A), With(C));
        Assert.False(r.Applied);
        Assert.Equal($"{C} is already used by another application. Pick another shortcut; {A} still works.", r.Error);
        Assert.Equal(A, reg.Registered);
        Assert.Equal(new HotkeyRegistration(A, true, 0), hk.Status);
        Assert.Equal(new[] { "register " + A, "register " + C, "register " + A }, reg.Calls); // the taken chord tried, the old one back
    }

    [Fact]
    public async Task A_refusal_without_a_working_old_chord_says_only_what_failed()
    {
        var reg = new FakeRegistrar();
        reg.TakenElsewhere.Add(A);
        var hk = new CaptureHotkey(reg, _ => true);
        Assert.False(hk.Register(A).Success); // start-up: taken
        reg.TakenElsewhere.Add(C);
        var r = await new HotkeyGate(hk).TryApplyAsync(With(A), With(C));
        Assert.Equal($"{C} is already used by another application. Pick another shortcut.", r.Error);
        Assert.Equal(new HotkeyRegistration(A, false, HotkeyRegistration.ErrorHotkeyAlreadyRegistered), hk.Status); // unchanged
        Assert.Null(reg.Registered);
    }

    [Fact]
    public async Task The_service_refuses_the_change_and_keeps_its_settings()
    {
        var dir = Directory.CreateTempSubdirectory("shotgun-gate-");
        try
        {
            using var service = new SettingsService(new SettingsStore(Path.Combine(dir.FullName, "settings.json"), Core.IO.PhysicalFileSystem.Instance, Core.Time.SystemClock.Instance));
            var reg = new FakeRegistrar();
            var hk = new CaptureHotkey(reg, _ => true);
            hk.Register(service.Current.Capture.Hotkey);
            service.AddGate(new HotkeyGate(hk));
            Assert.Throws<InvalidOperationException>(() => service.Update(s => s with { Capture = s.Capture with { Hotkey = B } }, "sync", ChangeOrigin.Ui));
            Assert.True((await service.UpdateAsync(s => s with { Capture = s.Capture with { Hotkey = B } }, "b", ChangeOrigin.Ui)).Applied);
            Assert.Equal(B, service.Current.Capture.Hotkey);
            reg.TakenElsewhere.Add(C);
            var refused = await service.UpdateAsync(s => s with { Capture = s.Capture with { Hotkey = C } }, "c", ChangeOrigin.Undo);
            Assert.False(refused.Applied);
            Assert.Equal(B, service.Current.Capture.Hotkey);
            Assert.Equal(B, reg.Registered);
            service.Flush(TimeSpan.FromSeconds(5));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Automated_runs_register_only_probe_chords()
    {
        Assert.True(CaptureHotkey.IsHarnessProbe(A));
        Assert.False(CaptureHotkey.IsHarnessProbe(HotkeyChord.Default));
        Assert.False(CaptureHotkey.IsHarnessProbe(new HotkeyChord(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x86)));
        var reg = new FakeRegistrar();
        var hk = new CaptureHotkey(reg, CaptureHotkey.IsHarnessProbe);
        var gate = new HotkeyGate(hk);
        Assert.True((await gate.TryApplyAsync(With(HotkeyChord.Default), With(A))).Applied);
        Assert.Equal(A, reg.Registered);
        // Back to the default: accepted, the probe released, nothing registered ("not registered in test runs").
        Assert.True((await gate.TryApplyAsync(With(A), With(HotkeyChord.Default))).Applied);
        Assert.Null(reg.Registered);
        Assert.Null(hk.Status);
        Assert.DoesNotContain("register " + HotkeyChord.Default, reg.Calls);
    }

    [Fact]
    public void A_pause_releases_the_chord_and_the_last_one_to_end_registers_it_again()
    {
        var reg = new FakeRegistrar();
        var hk = new CaptureHotkey(reg, _ => true);
        hk.Register(A);
        var first = hk.Suspend(() => A);
        var second = hk.Suspend(() => A);
        Assert.True(hk.IsSuspended);
        Assert.Null(reg.Registered);
        first.Dispose();
        first.Dispose(); // once only
        Assert.Null(reg.Registered);
        Assert.Equal(1, hk.Suspensions);
        second.Dispose();
        Assert.Equal(A, reg.Registered);
        Assert.False(hk.IsSuspended);
        Assert.Equal(0, hk.Suspensions);
    }

    [Fact]
    public void A_change_during_a_pause_ends_it_and_the_pause_does_not_register_the_old_chord_again()
    {
        var reg = new FakeRegistrar();
        var hk = new CaptureHotkey(reg, _ => true);
        hk.Register(A);
        var pause = hk.Suspend(() => B);
        Assert.True(hk.TryChange(A, B).Applied);
        Assert.False(hk.IsSuspended);
        reg.Calls.Clear();
        pause.Dispose();
        Assert.Empty(reg.Calls);
        Assert.Equal(B, reg.Registered);
    }

    [Fact]
    public void A_refused_change_during_a_pause_registers_the_old_chord_again()
    {
        var reg = new FakeRegistrar();
        var hk = new CaptureHotkey(reg, _ => true);
        hk.Register(A);
        var pause = hk.Suspend(() => A);
        reg.TakenElsewhere.Add(C);
        Assert.False(hk.TryChange(A, C).Applied);
        Assert.Equal(A, reg.Registered);
        pause.Dispose();
        Assert.Equal(A, reg.Registered);
        Assert.True(hk.Status!.Success);
    }

    [Fact]
    public void A_lost_chord_is_reported_and_the_same_chord_again_retries_it()
    {
        var reg = new FakeRegistrar();
        var hk = new CaptureHotkey(reg, _ => true);
        hk.Register(A);
        int changes = 0;
        hk.StatusChanged += () => changes++;
        var pause = hk.Suspend(() => A);
        reg.TakenElsewhere.Add(A); // taken while it was released
        pause.Dispose();
        Assert.False(hk.Status!.Success);
        Assert.True(hk.Status.IsConflict);
        Assert.True(changes > 0);
        Assert.False(hk.Retry(A).Applied);
        reg.TakenElsewhere.Clear();
        Assert.True(hk.Retry(A).Applied);
        Assert.Equal(A, reg.Registered);
        reg.Calls.Clear();
        Assert.True(hk.Retry(A).Applied);
        Assert.Empty(reg.Calls); // registered already: nothing to do
    }

    [Fact]
    public void Undoing_a_change_swaps_the_arguments()
    {
        // The service undoes an applied gate after a later gate refused by calling it with before and after swapped.
        var reg = new FakeRegistrar();
        var hk = new CaptureHotkey(reg, _ => true);
        hk.Register(A);
        Assert.True(hk.TryChange(A, B).Applied);
        Assert.True(hk.TryChange(B, A).Applied);
        Assert.Equal(A, reg.Registered);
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

/// <summary>Opening Settings: the command line, deep links and the toast that sends you to a row (docs/SETTINGS.md 2.4).</summary>
public sealed class OpenSettingsTests
{
    [Fact]
    public void Open_settings_takes_an_optional_deep_link()
    {
        var withLink = AppOptions.Parse(["--open-settings", "capture#capture.hotkey", "--on-monitor", "1"]);
        Assert.True(withLink.OpenSettings);
        Assert.Equal("capture#capture.hotkey", withLink.OpenSettingsLink);
        Assert.Equal("1", withLink.OnMonitor);
        var screenOnly = AppOptions.Parse(["--open-settings", "general"]);
        Assert.Equal("general", screenOnly.OpenSettingsLink);
        var bare = AppOptions.Parse(["--open-settings", "--exit-after", "5"]);
        Assert.True(bare.OpenSettings);
        Assert.Null(bare.OpenSettingsLink);
        Assert.Equal(5, bare.ExitAfterSeconds);
        Assert.False(bare.IsAutomated); // a window for a person
        var last = AppOptions.Parse(["--open-settings"]);
        Assert.True(last.OpenSettings);
        Assert.Null(last.OpenSettingsLink);
    }

    [Theory]
    [InlineData("--selftest-settings")]
    [InlineData("--measure-settings")]
    public void The_harness_flags_are_automated_and_need_an_isolated_profile(string flag)
    {
        Assert.Throws<FormatException>(() => AppOptions.Parse([flag]));
        var o = AppOptions.Parse([flag, "--profile-dir", @"C:\t"]);
        Assert.True(o.IsAutomated);
        Assert.False(o.OpenSettings);
    }

    [Theory]
    [InlineData("capture", "capture", null)]
    [InlineData("capture#capture.hotkey", "capture", "capture.hotkey")]
    [InlineData("output#spool", "output", "spool")]
    [InlineData("general#", "general", null)]           // nothing after the '#': the screen only
    [InlineData(" editor#defaults ", "editor", "defaults")]
    [InlineData("#about", "", "about")]                 // no screen: the window opens the first one and logs a warning
    public void A_link_is_a_screen_and_an_optional_key(string link, string screen, string? key) =>
        Assert.Equal((screen, key), SettingsLink.Parse(link));

    [Fact]
    public void Links_round_trip()
    {
        Assert.Equal("output#output.saveFolder", SettingsLink.To("output", "output.saveFolder"));
        Assert.Equal("status", SettingsLink.To("status"));
        Assert.Equal("status", SettingsLink.To("status", ""));
        Assert.Equal(("output", "output.saveFolder"), SettingsLink.Parse(SettingsLink.To("output", "output.saveFolder")));
        Assert.Throws<ArgumentException>(() => SettingsLink.To(""));
    }

    [Theory]
    [InlineData(HotkeyRegistration.ErrorHotkeyAlreadyRegistered,
        "Ctrl+PrtScn is already used by another application (for example ShareX), so Shotgun could not register it.")]
    [InlineData(5, "Ctrl+PrtScn could not be registered (Win32 error 5).")]
    public void Shortcut_unavailable_says_why_once(int error, string body)
    {
        var failed = new HotkeyRegistration(HotkeyChord.Default, false, error);
        Assert.Equal(body, CaptureSettingsPage.ShortcutUnavailableToast(failed, _ => { }).Body);
    }

    [Fact]
    public void Shortcut_unavailable_opens_Settings_at_the_shortcut_row()
    {
        var failed = new HotkeyRegistration(HotkeyChord.Default, false, HotkeyRegistration.ErrorHotkeyAlreadyRegistered);
        var opened = new List<string>();
        var toast = CaptureSettingsPage.ShortcutUnavailableToast(failed, opened.Add);
        Assert.Equal("Shortcut unavailable", toast.Title);
        Assert.False(toast.IsOutput);
        var action = Assert.Single(toast.Actions);
        Assert.Equal("Open Settings", action.Label);
        Assert.Empty(opened); // nothing opens until the button is clicked
        action.Invoke();
        Assert.Equal("capture#capture.hotkey", Assert.Single(opened));

        // The link names a real row of a real page: the Capture page, its shortcut row.
        var (screen, key) = SettingsLink.Parse(opened[0]);
        var page = CaptureSettingsPage.Build();
        Assert.Equal(page.Id, screen);
        Assert.Contains(page.Sections.SelectMany(s => s.Rows).OfType<SettingRow>(), r => r.Descriptor.Key.Path == key);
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

/// <summary>The number box's parse (docs/SETTINGS.md 6): the culture's decimal separator, never a thousands separator.</summary>
public sealed class NumberEntryTests
{
    [Theory]
    [InlineData("en-US", "12.4", "12.4")]
    [InlineData("en-US", " 30 ", "30")]
    [InlineData("en-US", "-2", "-2")]
    [InlineData("en-US", "1,000", null)]   // a group separator is not a number here
    [InlineData("en-US", "12,4", null)]
    [InlineData("de-DE", "12,4", "12.4")]
    [InlineData("de-DE", "12.4", null)]    // not 124
    [InlineData("de-DE", "1.000", null)]
    [InlineData("fr-FR", "12,5", "12.5")]
    [InlineData("fr-FR", "1 000", null)]
    [InlineData("en-US", "", null)]
    [InlineData("en-US", "abc", null)]
    public void Parses_in_the_given_culture_without_group_separators(string culture, string text, string? expected)
    {
        var got = Shotgun.App.Settings.Editors.NumberEntry.Parse(text, System.Globalization.CultureInfo.GetCultureInfo(culture));
        Assert.Equal(expected == null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), got);
    }
}

/// <summary>The rail with more screens than fit (docs/SETTINGS.md 2.1): the bottom group pinned, the top group by whole items.</summary>
public sealed class RailLayoutTests
{
    // Seven top items of 62 px and Status at the bottom.
    private static readonly double[] Heights = [62, 62, 62, 62, 62, 62, 62, 62];
    private static readonly bool[] Bottom = [false, false, false, false, false, false, false, true];

    [Fact]
    public void Everything_fits_when_there_is_room()
    {
        var r = RailLayout.Place(Heights, Bottom, 600, first: 0);
        Assert.Equal(0, r.HiddenAbove);
        Assert.Equal(0, r.HiddenBelow);
        Assert.Equal(0, r.Tops[0]);
        Assert.Equal(600 - 62, r.Tops[7]);
    }

    [Fact]
    public void Status_stays_pinned_and_the_top_group_scrolls_by_whole_items()
    {
        // 400 px: 338 for the top group, five items fit.
        var r = RailLayout.Place(Heights, Bottom, 400, first: 0);
        Assert.Equal(400 - 62, r.Tops[7]);
        Assert.Equal(0, r.HiddenAbove);
        Assert.Equal(2, r.HiddenBelow);
        Assert.Null(r.Tops[5]);
        var scrolled = RailLayout.Place(Heights, Bottom, 400, first: 99); // clamped to the last first item that fills the room
        Assert.Equal(2, scrolled.First);
        Assert.Equal(2, scrolled.HiddenAbove);
        Assert.Equal(0, scrolled.HiddenBelow);
        Assert.Equal(0, scrolled.Tops[2]);
        Assert.Null(scrolled.Tops[1]);
        Assert.Equal(400 - 62, scrolled.Tops[7]);
    }

    [Fact]
    public void Bringing_an_item_into_view_moves_as_little_as_it_can()
    {
        Assert.Equal(0, RailLayout.FirstToShow(Heights, Bottom, 400, first: 0, index: 3)); // visible already
        Assert.Equal(2, RailLayout.FirstToShow(Heights, Bottom, 400, first: 0, index: 6)); // the last top item at the bottom
        Assert.Equal(1, RailLayout.FirstToShow(Heights, Bottom, 400, first: 2, index: 1)); // above: at the top
        Assert.Equal(2, RailLayout.FirstToShow(Heights, Bottom, 400, first: 2, index: 7)); // the pinned item: nothing moves
    }
}

/// <summary>Small wordings that more than one screen uses.</summary>
public sealed class StatusWordingTests
{
    [Theory]
    [InlineData("gdi", "gdi", "GDI")]
    [InlineData("auto", "dxgi", "auto, the last capture used DXGI")]
    [InlineData("auto", "mixed", "auto, the last capture used DXGI and GDI")]
    [InlineData("auto", null, "auto, nothing captured yet")]
    [InlineData("synthetic", "synthetic", "synthetic")]
    public void The_backend_in_use_is_named(string requested, string? lastUsed, string expected) =>
        Assert.Equal(expected, AppServices.DescribeBackend(requested, lastUsed));

    [Fact]
    public void Attention_has_words_for_automation()
    {
        Assert.Null(Attention.None.Describe());
        Assert.Equal("Needs attention: 2 images are waiting", Attention.Warning("2 images are waiting").Describe());
        Assert.Equal("Not working: Ctrl+PrtScn could not be registered", Attention.Error("Ctrl+PrtScn could not be registered").Describe());
    }

    [Fact]
    public void One_spool_describer_for_the_row_and_the_status_card()
    {
        var none = SpoolSummary.Of([]);
        Assert.Equal("0 waiting", none.Value);
        Assert.Equal(SpoolSummary.NothingWaiting + ".", none.Sentence);
        var item = new Shotgun.Core.Output.Spool.SpoolItemInfo("a", @"C:\spool\a.png", @"D:\Shots", "a.png", Shotgun.Core.Output.Spool.SpoolItemState.WaitingRetry, 1, 1, null,
            "The network path was not found.", DateTimeOffset.UnixEpoch, Recovered: false);
        var one = SpoolSummary.Of([item]);
        Assert.Equal("1 waiting", one.Value);
        Assert.Equal(@"1 image is waiting to be moved to D:\Shots. Trying soon. Last error: The network path was not found.", one.Sentence);
        Assert.Equal("Trying soon. Last error: The network path was not found.", one.Detail);
        Assert.Equal(one.Sentence, SpoolStatusRow.Describe([item]));
    }

    [Fact]
    public void An_unreachable_folder_is_worded_once()
    {
        Assert.Equal("The save folder cannot be reached right now", FolderReachability.UnreachableReason);
        Assert.StartsWith("Cannot be reached", FolderReachability.Describe(FolderStatus.Unreachable, @"D:\Shots", false).Message, StringComparison.Ordinal);
    }
}