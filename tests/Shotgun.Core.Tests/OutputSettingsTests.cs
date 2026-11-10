using Shotgun.Core.IO;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;

namespace Shotgun.Core.Tests;

/// <summary>File name pattern tokens (V1.md 1.5).</summary>
public sealed class FileNamePatternTests
{
    private static readonly FileNameValues V = new(new DateTimeOffset(2026, 3, 7, 14, 5, 9, 42, TimeSpan.FromHours(1)), 17, 2);

    [Fact]
    public void Default_pattern_matches_the_spec() =>
        Assert.Equal("2026-03-07_14-05-09", FileNamePattern.Render(null, V).Name);

    [Theory]
    [InlineData("{yyyy}{yy}{MM}{dd}", "20262603" + "07")]
    [InlineData("{HH}h{hh}{tt}", "14h02PM")]
    [InlineData("{mm}-{ss}.{fff}", "05-09.042")]
    [InlineData("shot {counter} on {monitor}", "shot 17 on 2")]
    [InlineData("{MM} is not {mm}", "03 is not 05")]
    public void Tokens_expand(string pattern, string expected) => Assert.Equal(expected, FileNamePattern.Render(pattern, V).Name);

    [Fact]
    public void Midnight_and_noon_in_12_hour_form()
    {
        Assert.Equal("12AM", FileNamePattern.Render("{hh}{tt}", V with { Time = new DateTimeOffset(2026, 1, 1, 0, 30, 0, TimeSpan.Zero) }).Name);
        Assert.Equal("12PM", FileNamePattern.Render("{hh}{tt}", V with { Time = new DateTimeOffset(2026, 1, 1, 12, 30, 0, TimeSpan.Zero) }).Name);
    }

    [Theory]
    [InlineData("{window}")]
    [InlineData("{YYYY}")]
    [InlineData("x{title}y{MM}")]
    public void Unknown_tokens_are_rejected_by_validation_and_literal_when_rendered(string pattern)
    {
        var v = FileNamePattern.Validate(pattern);
        Assert.False(v.IsValid);
        Assert.Contains("Unknown token", v.Error, StringComparison.Ordinal);
        var name = FileNamePattern.Render(pattern, V).Name;
        Assert.DoesNotContain("{", name, StringComparison.Ordinal);
        Assert.NotEmpty(name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("...")]
    [InlineData(" . . ")]
    public void Patterns_that_leave_nothing_are_rejected_and_fall_back_to_the_default(string pattern)
    {
        Assert.False(FileNamePattern.Validate(pattern).IsValid);
        Assert.Equal("2026-03-07_14-05-09", FileNamePattern.Render(pattern, V).Name.Trim('_'));
    }

    [Fact]
    public void Counter_is_only_used_when_the_pattern_mentions_it()
    {
        Assert.True(FileNamePattern.UsesCounter("a {counter}"));
        Assert.False(FileNamePattern.UsesCounter(FileNamePattern.Default));
        Assert.False(FileNamePattern.UsesCounter(null));
    }

    [Fact]
    public void Every_documented_token_expands() =>
        Assert.All(FileNamePattern.Tokens, t => Assert.DoesNotContain("{", FileNamePattern.Expand(t.Token, V), StringComparison.Ordinal));
}

/// <summary>Sanitizing against the whitelist, reserved names, length (V1.md 1.5), including hostile input.</summary>
public sealed class FileNameSanitizerTests
{
    private static string S(string raw) => FileNameSanitizer.Sanitize(raw).Name;

    [Theory]
    [InlineData("..", "")]
    [InlineData(".", "")]
    [InlineData("../../Windows/System32/evil", "_.._Windows_System32_evil")]
    [InlineData(@"..\..\x", "_.._x")]
    [InlineData(@"C:\temp\x", "C_temp_x")]
    [InlineData(@"\\server\share\x", "_server_share_x")]
    [InlineData("a:b*c?d\"e<f>g|h", "a_b_c_d_e_f_g_h")]
    [InlineData("tab\there\r\nnewline", "tab_here_newline")]
    [InlineData("trailing dots...", "trailing dots")]
    [InlineData("trailing spaces   ", "trailing spaces")]
    [InlineData("  .leading", "leading")]
    [InlineData("a   b", "a b")]
    [InlineData("a\u00A0b\u3000c", "a b c")]
    [InlineData("100% {done} [x] #1 & $5 @home", "100_ _done_ _x_ _1 _ _5 _home")]
    [InlineData("keep-these_.()", "keep-these_.()")]
    public void Hostile_and_odd_input(string raw, string expected) => Assert.Equal(expected, S(raw));

    [Theory]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("NUL.txt")]
    [InlineData("nul .txt")]
    [InlineData("PRN")]
    [InlineData("AUX.tar.gz")]
    [InlineData("COM1")]
    [InlineData("LPT9")]
    [InlineData("COM0")]
    public void Reserved_device_names_get_a_prefix(string raw)
    {
        var r = FileNameSanitizer.Sanitize(raw);
        Assert.StartsWith("_", r.Name, StringComparison.Ordinal);
        Assert.False(FileNameSanitizer.IsReserved(r.Name));
        Assert.Contains(r.Changes, c => c.Contains("reserved", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CONSOLE")]
    [InlineData("COM10")]
    [InlineData("NULL")]
    [InlineData("my CON")]
    public void Names_that_only_look_reserved_are_kept(string raw) => Assert.Equal(raw, S(raw));

    [Fact]
    public void Colon_tricks_cannot_produce_a_reserved_name_or_a_stream()
    {
        Assert.Equal("CON_", S("CON:"));
        Assert.Equal("shot.png_Zone.Identifier", S("shot.png:Zone.Identifier"));
        Assert.Equal("_", S("<>:|?*")); // legal, if useless
    }

    [Fact]
    public void Long_input_is_capped_and_never_splits_a_surrogate_pair()
    {
        var r = FileNameSanitizer.Sanitize(new string('a', 300));
        Assert.Equal(FileNameSanitizer.DefaultMaxLength, r.Name.Length);
        Assert.Contains(r.Changes, c => c.Contains("shortened", StringComparison.Ordinal));

        // U+20000 (CJK extension B) is a letter outside the BMP: two UTF-16 units each.
        var cjk = string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(0x20000), 100));
        var c = FileNameSanitizer.Sanitize("x" + cjk).Name;
        Assert.True(c.Length <= FileNameSanitizer.DefaultMaxLength);
        Assert.False(char.IsHighSurrogate(c[^1]), "cut inside a surrogate pair");
    }

    [Fact]
    public void Long_pattern_is_capped_end_to_end()
    {
        var pattern = string.Concat(Enumerable.Repeat("{yyyy}-{MM}-{dd} ", 20)) + new string('x', 200);
        Assert.True(pattern.Length >= 300);
        var name = FileNamePattern.Render(pattern, new FileNameValues(DateTimeOffset.Now, 1, 1)).Name;
        Assert.True(name.Length <= FileNameSanitizer.DefaultMaxLength);
        Assert.False(name.EndsWith(' ') || name.EndsWith('.'));
    }

    [Theory]
    [InlineData("Écran d'accueil", "Écran d_accueil")]
    [InlineData("スクリーンショット", "スクリーンショット")]
    [InlineData("снимок экрана", "снимок экрана")]
    [InlineData("لقطة شاشة", "لقطة شاشة")]
    [InlineData("नमस्ते", "नमस्ते")]
    [InlineData("二〇二六", "二_二六")]
    public void Letters_of_every_script_are_kept(string raw, string expected) => Assert.Equal(expected, S(raw));

    [Fact]
    public void Decomposed_accents_are_composed_not_dropped() => Assert.Equal("é", S("e\u0301"));

    [Fact]
    public void Emoji_and_invisible_or_bidi_controls_are_replaced()
    {
        Assert.Equal("shot_", S("shot\U0001F4F8"));
        Assert.Equal("a_b", S("a\u200Bb"));          // zero-width space
        Assert.Equal("evil_gnp.exe", S("evil\u202Egnp.exe")); // right-to-left override would disguise the name
        Assert.Equal("a_b", S("a\u0000b"));
    }

    [Fact]
    public void Output_only_contains_whitelisted_characters()
    {
        var rng = new Random(1234);
        for (int i = 0; i < 2000; i++)
        {
            var chars = new char[rng.Next(1, 40)];
            for (int j = 0; j < chars.Length; j++) chars[j] = (char)rng.Next(0, 0x3000);
            var name = S(new string(chars));
            foreach (var rune in name.EnumerateRunes())
            {
                var cat = System.Text.Rune.GetUnicodeCategory(rune);
                bool ok = System.Text.Rune.IsLetterOrDigit(rune) || rune.Value is ' ' or '-' or '_' or '.' or '(' or ')'
                          || cat is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark;
                Assert.True(ok, $"U+{rune.Value:X4} in '{name}'");
            }
            Assert.False(name.StartsWith(' ') || name.StartsWith('.') || name.EndsWith(' ') || name.EndsWith('.'), name);
            Assert.False(FileNameSanitizer.IsReserved(name), name);
            Assert.Equal(-1, name.IndexOfAny(Path.GetInvalidFileNameChars()));
        }
    }
}

/// <summary>Collision naming at the target: <c>-1</c>, <c>-2</c>, never overwriting.</summary>
public sealed class MoveUniqueTests
{
    [Fact]
    public void Temp_file_is_renamed_to_the_first_free_name()
    {
        var fs = new FakeFileSystem();
        fs.Put(@"C:\t\a.png", "1");
        fs.Put(@"C:\t\a-1.png", "2");
        fs.Put(@"C:\t\.a.x.tmp", "new");
        var path = AtomicFile.MoveUnique(fs, @"C:\t\.a.x.tmp", @"C:\t", "a", ".png");
        Assert.Equal(@"C:\t\a-2.png", path);
        Assert.Equal("1", fs.Text(@"C:\t\a.png"));
        Assert.Equal("2", fs.Text(@"C:\t\a-1.png"));
        Assert.False(fs.FileExists(@"C:\t\.a.x.tmp"));
    }

    [Fact]
    public void No_free_name_deletes_the_temp_file()
    {
        var fs = new FakeFileSystem();
        fs.Put(@"C:\t\a.png", "1");
        fs.Put(@"C:\t\a-1.png", "2");
        fs.Put(@"C:\t\.a.x.tmp", "new");
        Assert.Throws<IOException>(() => AtomicFile.MoveUnique(fs, @"C:\t\.a.x.tmp", @"C:\t", "a", ".png", maxAttempts: 2));
        Assert.False(fs.FileExists(@"C:\t\.a.x.tmp"));
    }

    [Fact]
    public void Candidate_names() =>
        Assert.Equal(["x.png", "x-1.png", "x-2.png"], Enumerable.Range(0, 3).Select(i => AtomicFile.CandidateName("x", ".png", i)));
}

/// <summary>New settings fields and the shortcut recorder.</summary>
public sealed class Phase3SettingsTests
{
    [Fact]
    public void New_fields_round_trip()
    {
        var fs = new FakeFileSystem();
        var store = new SettingsStore(@"C:\s\settings.json", fs, new FakeClock(DateTimeOffset.Now));
        var s = new AppSettings
        {
            Capture = new CaptureSettings { Hotkey = new HotkeyChord(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x7B), OpenEditorAfterCapture = false },
            Output = new OutputSettings { SaveFolder = @"\\nas\shots\Ünïcode", FileNamePattern = "{counter} {monitor}", NextCounter = 42, FolderTimeoutSeconds = 5, CopyToClipboard = false },
            General = new GeneralSettings { LaunchAtSignIn = true, Theme = ThemePreference.Dark },
        };
        store.Save(s);
        var json = fs.Text(@"C:\s\settings.json");
        Assert.Contains("\"nextCounter\": 42", json, StringComparison.Ordinal);
        Assert.Contains(@"\\\\nas\\shots\\Ünïcode", json, StringComparison.Ordinal);
        var loaded = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, loaded.Status);
        Assert.Equal(s, loaded.Settings);
    }

    [Fact]
    public void Counter_below_one_is_repaired()
    {
        var fs = new FakeFileSystem();
        fs.Put(@"C:\s\settings.json", "{ \"output\": { \"nextCounter\": -5 } }");
        var loaded = new SettingsStore(@"C:\s\settings.json", fs, new FakeClock(DateTimeOffset.Now)).Load();
        Assert.Equal(1, loaded.Settings.Output.NextCounter);
        Assert.Contains(loaded.Issues, i => i.Contains("counter", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HotkeyModifiers.None, 0x41, false)]     // A alone
    [InlineData(HotkeyModifiers.None, 0x2C, true)]      // PrtScn alone
    [InlineData(HotkeyModifiers.None, 0x7B, true)]      // F12 alone
    [InlineData(HotkeyModifiers.None, 0x87, true)]      // F24 alone
    [InlineData(HotkeyModifiers.Shift, 0x41, true)]
    [InlineData(HotkeyModifiers.Windows, 0x53, true)]
    [InlineData(HotkeyModifiers.Control, 0xE5, false)]  // VK_PROCESSKEY: not a usable key
    [InlineData((HotkeyModifiers)16, 0x41, false)]
    public void Chord_validation_explains_the_problem(HotkeyModifiers mods, int vk, bool ok)
    {
        var c = new HotkeyChord(mods, vk);
        Assert.Equal(ok, c.IsValid);
        Assert.Equal(ok, c.Problem == null);
    }

    [Fact]
    public void Recorder_needs_a_modifier_except_for_prtscn_and_function_keys()
    {
        var r = new HotkeyRecorder();
        Assert.Equal(HotkeyRecordStatus.Ignored, r.KeyDown(0x41, HotkeyModifiers.None).Status); // not recording
        r.Start();
        Assert.Equal(HotkeyRecordStatus.Modifiers, r.KeyDown(0x11, HotkeyModifiers.Control).Status); // Ctrl down
        Assert.Equal(HotkeyModifiers.Control, r.Held);
        var rejected = r.KeyDown(0x41, HotkeyModifiers.None);
        Assert.Equal(HotkeyRecordStatus.Rejected, rejected.Status);
        Assert.Contains("Add Ctrl", rejected.Message, StringComparison.Ordinal);
        Assert.True(r.IsRecording);
        var captured = r.KeyDown(0x53, HotkeyModifiers.Control | HotkeyModifiers.Shift);
        Assert.Equal(HotkeyRecordStatus.Captured, captured.Status);
        Assert.Equal("Ctrl+Shift+S", captured.Chord.ToString());
        Assert.False(r.IsRecording);
    }

    [Fact]
    public void Recorder_takes_prtscn_from_its_key_up_and_f_keys_alone()
    {
        var r = new HotkeyRecorder();
        r.Start();
        Assert.Equal(HotkeyRecordStatus.Modifiers, r.KeyUp(0x11, HotkeyModifiers.Control).Status);
        var p = r.KeyUp(0x2C, HotkeyModifiers.Control); // Windows sends WM_KEYUP only for PrtScn
        Assert.Equal(HotkeyRecordStatus.Captured, p.Status);
        Assert.Equal(HotkeyChord.Default, p.Chord);
        r.Start();
        Assert.Equal("F9", r.KeyDown(0x78, HotkeyModifiers.None).Chord.ToString());
    }

    [Fact]
    public void Recorder_escape_cancels_but_ctrl_escape_is_a_chord()
    {
        var r = new HotkeyRecorder();
        r.Start();
        Assert.Equal(HotkeyRecordStatus.Captured, r.KeyDown(0x1B, HotkeyModifiers.Control | HotkeyModifiers.Alt).Status);
        r.Start();
        Assert.Equal(HotkeyRecordStatus.Cancelled, r.KeyDown(0x1B, HotkeyModifiers.None).Status);
        Assert.False(r.IsRecording);
    }

    [Fact]
    public void Chord_parts_for_key_caps() =>
        Assert.Equal(["Ctrl", "Alt", "Shift", "Win", "PrtScn"], new HotkeyChord(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Windows, 0x2C).Parts());
}

/// <summary>Launch at sign-in: the profile-file fake that every isolated run uses instead of the Run key.</summary>
public sealed class StartupRegistrationTests
{
    private const string Exe = @"C:\Apps\Shotgun\Shotgun.exe";

    [Fact]
    public void Fake_registers_and_unregisters_inside_the_profile()
    {
        var fs = new FakeFileSystem();
        var reg = new ProfileStartupRegistration(@"C:\profile\local\Shotgun\startup-run-value.txt", fs);
        Assert.False(reg.Query(Exe).Registered);
        reg.SetEnabled(true, Exe);
        var q = reg.Query(Exe);
        Assert.True(q.Registered && q.ForThisExe && q.Effective);
        Assert.Equal("\"" + Exe + "\"", q.Command);
        Assert.Equal(["startup-run-value.txt"], fs.Files.Where(f => !f.EndsWith(".tmp", StringComparison.Ordinal)).Select(Path.GetFileName));
        reg.SetEnabled(false, Exe);
        Assert.False(reg.Query(Exe).Registered);
        Assert.Contains("isolated profile", reg.Location, StringComparison.Ordinal);
    }

    [Fact]
    public void A_registration_for_another_copy_is_not_this_exe()
    {
        var fs = new FakeFileSystem();
        var reg = new ProfileStartupRegistration(@"C:\p\run.txt", fs);
        reg.SetEnabled(true, @"D:\Other\Shotgun.exe");
        var q = reg.Query(Exe);
        Assert.True(q.Registered);
        Assert.False(q.ForThisExe);
        Assert.False(q.Effective);
    }

    [Theory]
    [InlineData("\"C:\\Apps\\Shotgun\\Shotgun.exe\"", true)]
    [InlineData("\"c:\\apps\\shotgun\\SHOTGUN.EXE\" --minimized", true)]
    [InlineData("C:\\Apps\\Shotgun\\Shotgun.exe", true)]
    [InlineData("\"C:\\Apps\\Shotgun2\\Shotgun.exe\"", false)]
    [InlineData("", false)]
    public void Command_matching(string command, bool expected) => Assert.Equal(expected, IStartupRegistration.IsCommandFor(command, Exe));
}
