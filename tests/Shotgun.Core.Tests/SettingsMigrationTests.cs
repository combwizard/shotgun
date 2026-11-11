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
    [InlineData("""{ "version": 2 }""", 2)]
    [InlineData("""{ "a": { "version": 9 }, "version": 3, "b": [ { "version": 4 } ] }""", 3)]
    [InlineData("""{ "a": 1 }""", null)]
    [InlineData("""{ "version": "2" }""", null)]
    [InlineData("{ // comment\n \"version\": 2, }", 2)]
    public void Peek_reads_only_the_top_level_version(string json, int? expected) =>
        Assert.Equal(expected, SettingsStore.PeekVersion(Encoding.UTF8.GetBytes(json)));

    [Theory]
    [InlineData("")]
    [InlineData("[ 1 ]")]
    [InlineData("null")]
    [InlineData("{ \"version\": ")]
    public void Peek_rejects_what_is_not_a_json_object(string json) =>
        Assert.ThrowsAny<JsonException>(() => SettingsStore.PeekVersion(Encoding.UTF8.GetBytes(json)));
}
