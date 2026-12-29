using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Migration;

namespace Shotgun.Core.Tests;

/// <summary>Loading rules of docs/SETTINGS.md 3.1: migration steps, backup, fast path, newer files.</summary>
public sealed class SettingsMigrationTests
{
    private const string Dir = @"C:\profile\roaming\Shotgun";
    private const string File = Dir + @"\settings.json";

    private static (SettingsStore Store, FakeFileSystem Fs) Make()
    {
        var fs = new FakeFileSystem();
        return (new SettingsStore(File, fs, new FakeClock(new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero))), fs);
    }

    [Fact]
    public void Steps_cover_every_version_once_in_order()
    {
        Assert.Equal(Enumerable.Range(1, AppSettings.CurrentVersion - 1), SettingsMigrations.Steps.Select(s => s.FromVersion));
    }

    [Theory]
    [InlineData("""{ "capture": { "openEditorAfterCapture": true } }""", """{ "capture": { "annotate": "Window" } }""")]
    [InlineData("""{ "capture": { "openEditorAfterCapture": false } }""", """{ "capture": { "annotate": "Off" } }""")]
    [InlineData("""{ "capture": { "annotate": "window", "openEditorAfterCapture": false } }""", """{ "capture": { "annotate": "Off" } }""")]
    [InlineData("""{ "capture": { "annotate": 0, "openEditorAfterCapture": false } }""", """{ "capture": { "annotate": "Off" } }""")]
    [InlineData("""{ "capture": { "annotate": "OnScreen", "openEditorAfterCapture": false } }""", """{ "capture": { "annotate": "OnScreen" } }""")]
    [InlineData("""{ "capture": { "openEditorAfterCapture": null, "hotkey": "F9" } }""", """{ "capture": { "hotkey": "F9" } }""")]
    [InlineData("""{ "capture": { "hotkey": "Ctrl+PrtScn" } }""", """{ "capture": { "hotkey": "Ctrl+PrtScn" } }""")]
    [InlineData("""{ "capture": null, "x": 1 }""", """{ "capture": null, "x": 1 }""")]
    [InlineData("""{ }""", """{ }""")]
    public void V1_to_v2_fixtures(string input, string expected)
    {
        var root = (JsonObject)JsonNode.Parse(input)!;
        var issues = new List<string>();
        new V1ToV2().Apply(root, issues);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), root), root.ToJsonString());
        // Content-based: applying it to its own output changes nothing (a versionless v2 file is read as v1).
        var again = root.DeepClone().AsObject();
        new V1ToV2().Apply(again, issues);
        Assert.True(JsonNode.DeepEquals(root, again));
    }

    [Fact]
    public void V1_to_v2_drops_a_legacy_value_that_is_not_a_bool_with_an_issue()
    {
        var root = (JsonObject)JsonNode.Parse("""{ "capture": { "openEditorAfterCapture": "yes" } }""")!;
        var issues = new List<string>();
        new V1ToV2().Apply(root, issues);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "capture": { } }"""), root));
        Assert.Contains(issues, i => i.Contains("openEditorAfterCapture", StringComparison.Ordinal));
    }

    [Fact]
    public void Run_sets_the_current_version_and_leaves_current_and_newer_trees_alone()
    {
        var old = (JsonObject)JsonNode.Parse("""{ "version": 1 }""")!;
        SettingsMigrations.Run(old, 1, []);
        Assert.Equal(AppSettings.CurrentVersion, (int)old["version"]!);
        var newer = (JsonObject)JsonNode.Parse("""{ "version": 9, "capture": { "openEditorAfterCapture": false } }""")!;
        var before = newer.DeepClone();
        SettingsMigrations.Run(newer, 9, []);
        Assert.True(JsonNode.DeepEquals(before, newer));
    }

    [Theory]
    [InlineData("""{ "version": 1, "capture": { "openEditorAfterCapture": false } }""")]
    [InlineData("""{ "capture": { "openEditorAfterCapture": false } }""")]
    public void A_v1_file_with_or_without_version_is_backed_up_then_rewritten(string original)
    {
        var (store, fs) = Make();
        fs.Put(File, original);
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Equal(1, r.FileVersion);
        Assert.Equal(AnnotateMode.Off, r.Settings.Capture.Annotate);
        Assert.Equal(File + ".v1.bak", r.BackupPath);
        Assert.Equal(original, fs.Text(File + ".v1.bak"));
        // The backup is written before the file is replaced.
        var ops = fs.Operations;
        int backup = ops.FindIndex(o => o.EndsWith("-> settings.json.v1.bak", StringComparison.Ordinal));
        int rewrite = ops.FindIndex(o => o.EndsWith("-> settings.json", StringComparison.Ordinal));
        Assert.True(backup >= 0 && rewrite > backup, string.Join(" | ", ops));
        var text = fs.Text(File);
        Assert.Contains($"\"version\": {AppSettings.CurrentVersion}", text, StringComparison.Ordinal);
        Assert.Contains("\"annotate\": \"Off\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("openEditorAfterCapture", text, StringComparison.Ordinal);

        var again = store.Load();
        Assert.Equal(r.Settings, again.Settings);
        Assert.Equal(AppSettings.CurrentVersion, again.FileVersion);
        Assert.Null(again.BackupPath);
        Assert.Empty(again.Issues);
    }

    [Fact]
    public void A_current_file_takes_the_fast_path_and_is_never_written_on_load()
    {
        var (store, fs) = Make();
        fs.Put(File, """{ "version": 2, "output": { "copyToClipboard": false }, "later": { "a": [1, 2] } }""");
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.False(r.Settings.Output.CopyToClipboard);
        Assert.Null(r.BackupPath);
        Assert.Empty(fs.Operations);
        Assert.Equal([File], fs.Files);
    }

    [Fact]
    public void If_the_backup_cannot_be_written_the_file_is_not_rewritten()
    {
        var (store, fs) = Make();
        const string original = """{ "version": 1, "capture": { "openEditorAfterCapture": false } }""";
        fs.Put(File, original);
        fs.FailMove = new IOException("disk full");
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Equal(AnnotateMode.Off, r.Settings.Capture.Annotate); // migrated in memory
        Assert.Null(r.BackupPath);
        Assert.Equal(original, fs.Text(File));
        Assert.Equal([File], fs.Files);
    }

    [Fact]
    public void A_newer_file_is_read_as_far_as_possible_and_keeps_its_version()
    {
        var (store, fs) = Make();
        const string newer = """
            {
              "version": 7,
              "capture": { "annotate": "Lasso", "hotkey": "Ctrl+Shift+F12", "actions": [ { "id": "a" } ] },
              "general": { "theme": "Light" },
              "uploads": { "service": "x" }
            }
            """;
        fs.Put(File, newer);
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.True(r.IsFromNewerVersion);
        Assert.Equal(7, r.FileVersion);
        Assert.Equal(7, r.Settings.Version);
        Assert.Equal(ThemePreference.Light, r.Settings.General.Theme);
        Assert.Equal("Ctrl+Shift+F12", r.Settings.Capture.Hotkey.ToString());
        Assert.Equal(AnnotateMode.Window, r.Settings.Capture.Annotate);
        Assert.Contains(r.Issues, i => i.Contains("Lasso", StringComparison.Ordinal));
        Assert.Empty(fs.Operations);
        // Even a save that slipped through would keep the higher number.
        Assert.Contains("\"version\": 7", SettingsStore.Serialize(r.Settings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_newer_file_turns_saving_off_and_is_never_downgraded()
    {
        var (store, fs) = Make();
        const string newer = """{ "version": 3, "output": { "copyToClipboard": false }, "uploads": { } }""";
        fs.Put(File, newer);
        using var service = new SettingsService(store);
        var r = service.Load();
        Assert.True(r.IsFromNewerVersion);
        Assert.NotNull(service.SavingDisabledReason);
        var result = service.Update(s => s with { Output = s.Output with { CopyToClipboard = true } }, "test", ChangeOrigin.Harness);
        Assert.True(result.Applied);
        Assert.True(service.Current.Output.CopyToClipboard); // applies in memory
        await service.Saved.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(service.Flush(TimeSpan.FromSeconds(1)));
        Assert.Equal(newer, fs.Text(File));
        Assert.Empty(fs.Operations);
    }

    [Fact]
    public void A_file_with_a_utf8_bom_loads()
    {
        var (store, fs) = Make();
        fs.Put(File, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("""{ "version": 2, "general": { "theme": "Light" } }""")]);
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Equal(ThemePreference.Light, r.Settings.General.Theme);
    }

    [Theory]
    [InlineData("""{ "version": 2 }""", 2, null)]
    [InlineData("""{ "a": { "version": 9 }, "version": 3, "b": [ { "version": 4 } ] }""", 3, null)]
    [InlineData("""{ "a": 1 }""", null, null)]
    [InlineData("""{ "version": "2" }""", null, "\"2\"")]
    [InlineData("""{ "version": 99999999999 }""", null, "99999999999")]
    [InlineData("""{ "version": 2.5 }""", null, "2.5")]
    [InlineData("""{ "version": null }""", null, "null")]
    [InlineData("""{ "version": { "major": 3 }, "after": 1 }""", null, "an object")]
    [InlineData("{ // comment\n \"version\": 2, }", 2, null)]
    public void Peek_reads_only_the_top_level_version(string json, int? number, string? unreadable)
    {
        var peek = SettingsStore.PeekVersion(Encoding.UTF8.GetBytes(json));
        Assert.Equal(new FileVersionPeek(number, unreadable), peek);
        Assert.Equal(unreadable != null || number > AppSettings.CurrentVersion, peek.IsNewer);
    }

    [Theory]
    [InlineData("""{ "version": 99999999999, "general": { "theme": "Light" } }""", "99999999999")]
    [InlineData("""{ "version": "3", "general": { "theme": "Light" } }""", "\"3\"")]
    [InlineData("""{ "version": 2.5, "general": { "theme": "Light" } }""", "2.5")]
    [InlineData("""{ "version": null, "general": { "theme": "Light" } }""", "null")]
    public async Task A_version_that_is_not_a_whole_number_is_never_migrated_or_saved(string original, string raw)
    {
        var (store, fs) = Make();
        fs.Put(File, original);
        using var service = new SettingsService(store);
        var r = service.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.True(r.IsFromNewerVersion);
        Assert.Equal(raw, r.UnreadableVersion);
        Assert.Null(r.BackupPath);
        Assert.Equal(ThemePreference.Light, r.Settings.General.Theme); // read as far as it goes
        Assert.Contains(raw, service.SavingDisabledReason, StringComparison.Ordinal);
        Assert.True(service.Update(s => s with { Output = s.Output with { CopyToClipboard = false } }, "test", ChangeOrigin.Harness).Applied);
        Assert.True(await service.FlushAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(original, fs.Text(File));
        Assert.Empty(fs.Operations);
    }

    [Fact]
    public async Task A_newer_file_with_members_whose_type_changed_is_read_member_by_member_and_never_quarantined()
    {
        var (store, fs) = Make();
        const string newer = """
            {
              "version": 3,
              "output": { "copyToClipboard": false, "folderTimeoutSeconds": 2.5, "saveFolder": { "id": "nas" }, "fileNamePattern": "{counter}" },
              "general": { "theme": "Light" },
              "capture": "a capture section that became text",
              "editor": { "defaultStroke": "Large" }
            }
            """;
        fs.Put(File, newer);
        using var service = new SettingsService(store);
        var r = service.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Null(r.QuarantinedPath);
        Assert.True(r.IsFromNewerVersion);
        Assert.Equal(3, r.Settings.Version);
        // What fits is kept, member by member; what does not keeps its default and is reported.
        Assert.False(r.Settings.Output.CopyToClipboard);
        Assert.Equal("{counter}", r.Settings.Output.FileNamePattern);
        Assert.Equal(new OutputSettings().FolderTimeoutSeconds, r.Settings.Output.FolderTimeoutSeconds);
        Assert.Null(r.Settings.Output.SaveFolder);
        Assert.Equal(ThemePreference.Light, r.Settings.General.Theme);
        Assert.Equal(StrokeSize.Large, r.Settings.Editor.DefaultStroke);
        Assert.Equal(new CaptureSettings(), r.Settings.Capture);
        Assert.Contains(r.Issues, i => i.Contains("output.folderTimeoutSeconds", StringComparison.Ordinal));
        Assert.Contains(r.Issues, i => i.Contains("output.saveFolder", StringComparison.Ordinal));
        Assert.Contains(r.Issues, i => i.Contains("capture section", StringComparison.Ordinal));
        Assert.NotNull(service.SavingDisabledReason);
        service.Update(s => s with { General = s.General with { Theme = ThemePreference.Dark } }, "test", ChangeOrigin.Harness);
        Assert.True(await service.FlushAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(newer, fs.Text(File));
        Assert.Equal([File], fs.Files);
        Assert.Empty(fs.Operations);
    }

    [Fact]
    public void The_newer_path_reads_every_section_the_model_has()
    {
        // A fully populated model written as a newer version reads back the same: no section is left out.
        var full = new AppSettings
        {
            Capture = new CaptureSettings { Hotkey = new HotkeyChord(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x53), Annotate = AnnotateMode.OnScreen },
            Output = new OutputSettings { CopyToClipboard = false, SaveToFolder = false, SaveAlsoCopies = true, CopyAlsoSaves = true, SaveFolder = @"D:\Shots", FileNamePattern = "{counter}", NextCounter = 7, FolderTimeoutSeconds = 30 },
            Editor = new EditorSettings { DefaultColor = "#E53935", DefaultStroke = StrokeSize.Small },
            General = new GeneralSettings { LaunchAtSignIn = true, Theme = ThemePreference.System },
        };
        var tree = JsonNode.Parse(SettingsStore.Serialize(full))!.AsObject();
        tree["version"] = 5;
        tree["future"] = new JsonObject { ["x"] = 1 };
        var (store, fs) = Make();
        fs.Put(File, tree.ToJsonString());
        var r = store.Load();
        Assert.True(r.IsFromNewerVersion);
        Assert.Empty(r.Issues);
        Assert.Equal(full with { Version = 5 }, r.Settings with { Unknown = null });
        Assert.True(r.Settings.Unknown!.ContainsKey("future"));
    }

    [Fact]
    public void A_newer_file_that_is_not_json_is_still_corrupt()
    {
        // Nothing can be read from it, whatever version it says; the rename keeps every byte.
        var (store, fs) = Make();
        const string broken = """{ "version": 3, "general": { "theme": """;
        fs.Put(File, broken);
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Corrupt, r.Status);
        Assert.Equal(broken, fs.Text(r.QuarantinedPath!));
    }

    [Fact]
    public async Task A_file_that_stays_locked_is_retried_for_about_a_second_then_left_alone_and_never_saved()
    {
        var (store, fs) = Make();
        const string original = """{ "version": 2, "general": { "theme": "Light" } }""";
        fs.Put(File, original);
        var waits = new List<TimeSpan>();
        store.Sleep = waits.Add;
        int reads = 0;
        fs.Hook = (op, _) =>
        {
            if (op != "read") return;
            reads++;
            throw new IOException("The process cannot access the file because it is being used by another process.");
        };
        using var service = new SettingsService(store);
        var r = service.Load();
        Assert.Equal(SettingsLoadStatus.Unreadable, r.Status);
        Assert.Equal(SettingsStore.DefaultReadRetryDelays.Count + 1, reads);
        Assert.Equal(SettingsStore.DefaultReadRetryDelays, waits);
        Assert.InRange(waits.Sum(w => w.TotalMilliseconds), 900, 1100);
        Assert.Equal(new AppSettings(), r.Settings);
        Assert.NotNull(service.SavingDisabledReason);
        Assert.Contains("could not be read", service.SavingDisabledReason, StringComparison.Ordinal);

        // The finding this guards: one change and a flush used to replace the user's file with the defaults.
        fs.Hook = null;
        Assert.True(service.Update(s => s with { Output = s.Output with { NextCounter = 5 } }, "test", ChangeOrigin.Harness).Applied);
        Assert.True(await service.FlushAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(original, fs.Text(File));
        Assert.Empty(fs.Operations);
    }

    [Fact]
    public void A_short_sharing_violation_costs_only_the_retries_and_the_normal_start_never_waits()
    {
        var (store, fs) = Make();
        fs.Put(File, """{ "version": 2, "general": { "theme": "Light" } }""");
        var waits = new List<TimeSpan>();
        store.Sleep = waits.Add;
        Assert.Equal(ThemePreference.Light, store.Load().Settings.General.Theme);
        Assert.Empty(waits); // the normal path: one read, no wait

        int reads = 0;
        fs.Hook = (op, _) =>
        {
            if (op == "read" && ++reads <= 2) throw new IOException("sharing violation");
        };
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Equal(ThemePreference.Light, r.Settings.General.Theme);
        Assert.Equal(2, waits.Count);
    }

    [Fact]
    public void A_file_that_vanishes_before_the_read_is_missing()
    {
        var (store, fs) = Make();
        fs.Put(File, """{ "version": 2 }""");
        fs.Hook = (op, path) =>
        {
            if (op == "read") throw new FileNotFoundException("gone", path);
        };
        Assert.Equal(SettingsLoadStatus.Missing, store.Load().Status);
    }

    [Fact]
    public void A_backup_is_never_overwritten()
    {
        var (store, fs) = Make();
        const string older = """{ "version": 1, "capture": { "openEditorAfterCapture": true } }""";
        const string original = """{ "version": 1, "capture": { "openEditorAfterCapture": false } }""";
        fs.Put(File + ".v1.bak", older);
        fs.Put(File, original);
        var r = store.Load();
        Assert.Equal(File + ".v1-1.bak", r.BackupPath);
        Assert.Equal(older, fs.Text(File + ".v1.bak"));
        Assert.Equal(original, fs.Text(File + ".v1-1.bak"));

        // A backup with the same bytes is used as it is (a file whose rewrite keeps failing migrates at every start).
        var (store2, fs2) = Make();
        fs2.Put(File + ".v1.bak", original);
        fs2.Put(File, original);
        var r2 = store2.Load();
        Assert.Equal(File + ".v1.bak", r2.BackupPath);
        Assert.DoesNotContain(fs2.Files, f => f.EndsWith("-1.bak", StringComparison.Ordinal));
    }

    [Fact]
    public void A_migrated_file_that_cannot_be_written_back_is_reported_as_a_save_error()
    {
        var (store, fs) = Make();
        const string original = """{ "version": 1, "capture": { "openEditorAfterCapture": false } }""";
        fs.Put(File, original);
        fs.Hook = (op, path) =>
        {
            if (op == "move" && path.EndsWith("settings.json", StringComparison.Ordinal)) throw new UnauthorizedAccessException("Access to the path is denied.");
        };
        using var service = new SettingsService(store);
        int raised = 0;
        service.SaveStatusChanged += () => raised++;
        var r = service.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Equal(AnnotateMode.Off, r.Settings.Capture.Annotate); // migrated in memory
        Assert.Equal("Access to the path is denied.", r.RewriteError);
        Assert.Equal(r.RewriteError, service.LastSaveError);
        Assert.Equal(1, raised);
        Assert.False(service.Flush(TimeSpan.FromSeconds(1))); // the last write failed
        Assert.Equal(original, fs.Text(File));
        Assert.Equal(original, fs.Text(File + ".v1.bak"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[ 1 ]")]
    [InlineData("null")]
    [InlineData("{ \"version\": ")]
    public void Peek_rejects_what_is_not_a_json_object(string json) =>
        Assert.ThrowsAny<JsonException>(() => SettingsStore.PeekVersion(Encoding.UTF8.GetBytes(json)));
}
