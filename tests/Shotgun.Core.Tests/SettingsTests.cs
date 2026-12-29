using Shotgun.Core.Settings;

namespace Shotgun.Core.Tests;

public sealed class SettingsStoreTests
{
    private const string Dir = @"C:\profile\roaming\Shotgun";
    private const string File = Dir + @"\settings.json";
    private static readonly DateTimeOffset T = new(2026, 11, 9, 12, 34, 56, TimeSpan.FromHours(1));

    private static (SettingsStore Store, FakeFileSystem Fs, FakeClock Clock) Make()
    {
        var fs = new FakeFileSystem();
        var clock = new FakeClock(T);
        return (new SettingsStore(File, fs, clock), fs, clock);
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var (store, _, _) = Make();
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Missing, r.Status);
        Assert.Equal(new AppSettings(), r.Settings);
        Assert.Equal(HotkeyChord.Default, r.Settings.Capture.Hotkey);
        Assert.Equal("Ctrl+PrtScn", r.Settings.Capture.Hotkey.ToString());
        Assert.Equal(AnnotateMode.Window, r.Settings.Capture.Annotate);
        Assert.True(r.Settings.Output.CopyToClipboard);
        Assert.True(r.Settings.Output.SaveToFolder);
        Assert.False(r.Settings.Output.SaveAlsoCopies);
        Assert.False(r.Settings.Output.CopyAlsoSaves);
        Assert.False(r.Settings.General.LaunchAtSignIn);
        Assert.Equal(ThemePreference.Dark, r.Settings.General.Theme); // dark by default for a new profile (docs/SETTINGS.md 5)
    }

    [Theory]
    [InlineData("System", ThemePreference.System)]
    [InlineData("Light", ThemePreference.Light)]
    [InlineData("Dark", ThemePreference.Dark)]
    public void A_saved_theme_is_kept_whatever_the_default(string word, ThemePreference expected)
    {
        // The default became Dark; a file that says System (the old default) still follows Windows, unchanged on disk.
        var (store, fs, _) = Make();
        string content = $$"""{ "version": 2, "general": { "theme": "{{word}}" } }""";
        fs.Put(File, content);
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Empty(r.Issues);
        Assert.Equal(expected, r.Settings.General.Theme);
        Assert.Equal(content, fs.Text(File));
    }

    [Fact]
    public void Round_trip_preserves_every_value()
    {
        var (store, _, _) = Make();
        var custom = new AppSettings
        {
            Capture = new CaptureSettings { Hotkey = new HotkeyChord(HotkeyModifiers.Control | HotkeyModifiers.Shift, 'X'), Annotate = AnnotateMode.OnScreen },
            Output = new OutputSettings { CopyToClipboard = false, SaveToFolder = true, SaveAlsoCopies = true, CopyAlsoSaves = true, SaveFolder = @"\\nas\shots", FileNamePattern = "{yyyy}{MM}{dd}-{counter}", FolderTimeoutSeconds = 20 },
            Editor = new EditorSettings { DefaultColor = "#FF0000", DefaultStroke = StrokeSize.Large },
            General = new GeneralSettings { LaunchAtSignIn = true, Theme = ThemePreference.Light },
        };
        store.Save(custom);
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Empty(r.Issues);
        Assert.Equal(custom, r.Settings);
    }

    [Fact]
    public void Json_is_human_editable()
    {
        var (store, fs, _) = Make();
        store.Save(new AppSettings());
        var json = fs.Text(File);
        Assert.Contains("\"hotkey\": \"Ctrl+PrtScn\"", json, StringComparison.Ordinal);
        Assert.Contains("\"theme\": \"Dark\"", json, StringComparison.Ordinal);
        Assert.Contains("\"annotate\": \"Window\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("openEditorAfterCapture", json, StringComparison.Ordinal);
        Assert.Contains("\"version\": 2", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_is_atomic_temp_then_rename()
    {
        var (store, fs, _) = Make();
        store.Save(new AppSettings());
        Assert.Equal(2, fs.Operations.Count);
        Assert.StartsWith("write .settings.json.", fs.Operations[0], StringComparison.Ordinal);
        Assert.EndsWith(".tmp", fs.Operations[0], StringComparison.Ordinal);
        Assert.EndsWith("-> settings.json", fs.Operations[1], StringComparison.Ordinal);
        Assert.Equal([File], fs.Files);
    }

    [Fact]
    public void Failed_rename_keeps_the_old_file_and_removes_the_temp_file()
    {
        var (store, fs, _) = Make();
        fs.Put(File, "{ \"capture\": { \"openEditorAfterCapture\": false } }");
        fs.FailMove = new IOException("disk full");
        Assert.Throws<IOException>(() => store.Save(new AppSettings()));
        Assert.Equal([File], fs.Files);
        fs.FailMove = null;
        Assert.Equal(AnnotateMode.Off, store.Load().Settings.Capture.Annotate);
    }

    [Theory]
    [InlineData("this is not json")]
    [InlineData("{ \"capture\": ")]
    [InlineData("null")]
    [InlineData("[1, 2, 3]")]
    [InlineData("")]
    [InlineData("{ \"output\": { \"copyToClipboard\": \"yes\" } }")]
    [InlineData("{ \"version\": 2, \"output\": { \"nextCounter\": \"seven\" } }")]
    public void Corrupt_file_is_quarantined_and_defaults_are_used(string content)
    {
        var (store, fs, _) = Make();
        fs.Put(File, content);
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Corrupt, r.Status);
        Assert.Equal(new AppSettings(), r.Settings);
        Assert.Equal(File + ".bad-20261109-123456", r.QuarantinedPath);
        Assert.False(fs.FileExists(File));
        Assert.Equal(content, fs.Text(r.QuarantinedPath!));
    }

    [Theory]
    [InlineData("{ \"general\": { \"theme\": \"Purple\" } }")]
    [InlineData("{ \"version\": 2, \"general\": { \"theme\": \"Purple\" } }")]
    public void Unknown_enum_word_loads_as_the_default_with_an_issue_instead_of_quarantine(string content)
    {
        // Until docs/SETTINGS.md 3.1 an unknown enum word quarantined the whole file; now only the one value is lost.
        var (store, fs, _) = Make();
        fs.Put(File, content);
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Null(r.QuarantinedPath);
        Assert.Equal(ThemePreference.Dark, r.Settings.General.Theme);
        Assert.Equal(new AppSettings(), r.Settings);
        Assert.Contains(r.Issues, i => i.Contains("Purple", StringComparison.Ordinal) && i.Contains("ThemePreference", StringComparison.Ordinal));
        Assert.True(fs.FileExists(File));
    }

    [Fact]
    public void Second_corrupt_file_in_the_same_second_gets_a_suffix()
    {
        var (store, fs, _) = Make();
        fs.Put(File, "garbage 1");
        store.Load();
        fs.Put(File, "garbage 2");
        var r = store.Load();
        Assert.Equal(File + ".bad-20261109-123456-1", r.QuarantinedPath);
        Assert.Equal("garbage 1", fs.Text(File + ".bad-20261109-123456"));
    }

    [Fact]
    public void Unreadable_file_is_left_alone()
    {
        var (store, fs, _) = Make();
        fs.Put(File, "{}");
        fs.FailRead = new IOException("locked by another process");
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Unreadable, r.Status);
        Assert.Equal(new AppSettings(), r.Settings);
        Assert.True(fs.FileExists(File));
    }

    [Fact]
    public void Invalid_values_are_repaired_not_fatal()
    {
        var (store, fs, _) = Make();
        fs.Put(File, """
            {
              // comments and trailing commas are tolerated
              "capture": { "hotkey": "Ctrl+Banana", "openEditorAfterCapture": false },
              "output": { "fileNamePattern": "  ", "folderTimeoutSeconds": 999, "saveFolder": "" },
              "editor": null,
              "someFutureSection": { "x": 1 },
            }
            """);
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Equal(HotkeyChord.Default, r.Settings.Capture.Hotkey);
        Assert.Equal(AnnotateMode.Off, r.Settings.Capture.Annotate); // valid values survive (migrated from version 1)
        Assert.Equal(OutputSettings.DefaultFileNamePattern, r.Settings.Output.FileNamePattern);
        Assert.Equal(OutputSettings.MaxTimeoutSeconds, r.Settings.Output.FolderTimeoutSeconds);
        Assert.Null(r.Settings.Output.SaveFolder);
        Assert.Equal(new EditorSettings(), r.Settings.Editor);
        Assert.Contains(r.Issues, i => i.Contains("hotkey", StringComparison.Ordinal));
        Assert.Contains(r.Issues, i => i.Contains("editor section", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{ \"version\": 1, \"capture\": { \"openEditorAfterCapture\": true } }", AnnotateMode.Window)]
    [InlineData("{ \"version\": 1, \"capture\": { \"openEditorAfterCapture\": false } }", AnnotateMode.Off)]
    [InlineData("{ \"capture\": { \"openEditorAfterCapture\": false } }", AnnotateMode.Off)]
    [InlineData("{ \"version\": 1, \"capture\": { \"hotkey\": \"Ctrl+PrtScn\" } }", AnnotateMode.Window)]
    [InlineData("{ \"capture\": { \"annotate\": \"OnScreen\" } }", AnnotateMode.OnScreen)]
    [InlineData("{ \"capture\": { \"annotate\": \"Off\" } }", AnnotateMode.Off)]
    [InlineData("{ \"capture\": { \"annotate\": \"OnScreen\", \"openEditorAfterCapture\": false } }", AnnotateMode.OnScreen)]
    public void Version_1_open_editor_bool_migrates_to_annotate_mode(string json, AnnotateMode expected)
    {
        var (store, fs, _) = Make();
        fs.Put(File, json);
        var r = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Equal(expected, r.Settings.Capture.Annotate);
        Assert.Null(r.Settings.Capture.Unknown); // the old key is migrated away, not kept as an unknown member
        Assert.Equal(AppSettings.CurrentVersion, r.Settings.Version);
        // Written back in the new form only, and read back unchanged.
        store.Save(r.Settings);
        var text = fs.Text(File);
        Assert.DoesNotContain("openEditorAfterCapture", text, StringComparison.Ordinal);
        Assert.Contains($"\"annotate\": \"{expected}\"", text, StringComparison.Ordinal);
        var again = store.Load();
        Assert.Equal(r.Settings, again.Settings);
        Assert.DoesNotContain(again.Issues, i => i.Contains("migrated", StringComparison.Ordinal));
    }

    [Fact]
    public void Unknown_annotate_number_falls_back_to_the_editor_window()
    {
        var (store, fs, _) = Make();
        fs.Put(File, "{ \"capture\": { \"annotate\": 7 } }");
        var r = store.Load();
        Assert.Equal(AnnotateMode.Window, r.Settings.Capture.Annotate);
        Assert.Contains(r.Issues, i => i.Contains("annotate", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_members_keep_their_defaults()
    {
        var (store, fs, _) = Make();
        fs.Put(File, "{ \"output\": { \"copyToClipboard\": false } }");
        var s = store.Load().Settings;
        Assert.False(s.Output.CopyToClipboard);
        Assert.True(s.Output.SaveToFolder);
        Assert.Equal(HotkeyChord.Default, s.Capture.Hotkey);
    }
}

public sealed class HotkeyChordTests
{
    [Theory]
    [InlineData("Ctrl+PrtScn")]
    [InlineData("Ctrl+Shift+S")]
    [InlineData("Ctrl+Alt+Shift+Win+F24")]
    [InlineData("F12")]
    [InlineData("PrtScn")]
    [InlineData("Alt+Num5")]
    public void Format_and_parse_round_trip(string text)
    {
        Assert.True(HotkeyChord.TryParse(text, out var chord));
        Assert.Equal(text, chord.ToString());
        Assert.True(chord.IsValid);
    }

    [Theory]
    [InlineData("control+printscreen", "Ctrl+PrtScn")]
    [InlineData(" shift + ctrl + a ", "Ctrl+Shift+A")]
    [InlineData("Ctrl+0x41", "Ctrl+A")]
    public void Parsing_is_lenient_about_spelling(string text, string normalized)
    {
        Assert.True(HotkeyChord.TryParse(text, out var chord));
        Assert.Equal(normalized, chord.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Hyper+A")]
    [InlineData("Ctrl+Ctrl+A")]
    [InlineData("Ctrl+NoSuchKey")]
    public void Garbage_does_not_parse(string text) => Assert.False(HotkeyChord.TryParse(text, out _));

    [Fact]
    public void A_modifier_is_required_except_for_prtscn_and_function_keys()
    {
        Assert.False(new HotkeyChord(HotkeyModifiers.None, 'S').IsValid);
        Assert.True(new HotkeyChord(HotkeyModifiers.None, HotkeyChord.VkPrintScreen).IsValid);
        Assert.True(new HotkeyChord(HotkeyModifiers.None, 0x74).IsValid); // F5
        Assert.False(default(HotkeyChord).IsValid);
        Assert.Equal(HotkeyModifiers.Control, HotkeyChord.Default.Modifiers);
        Assert.Equal(0x2C, HotkeyChord.Default.VirtualKey);
    }
}
