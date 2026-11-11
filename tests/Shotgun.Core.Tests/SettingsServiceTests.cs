using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.Core.Tests;

/// <summary>Unknown members, value equality, per-section repair and the enum converters (docs/SETTINGS.md 3.1).</summary>
public sealed class SettingsModelTests
{
    private const string File = @"C:\profile\roaming\Shotgun\settings.json";

    private const string WithUnknowns = """
        {
          "version": 2,
          "rootFuture": { "nested": [1, "two", { "three": 3 }] },
          "capture": { "hotkey": "Ctrl+Shift+F9", "captureFuture": true },
          "output": { "copyToClipboard": false, "outputFuture": "Ünïcode + ok" },
          "editor": { "defaultStroke": "Large", "editorFuture": null },
          "general": { "theme": "Dark", "generalFuture": 1.5 }
        }
        """;

    private static SettingsStore Store(FakeFileSystem fs) => new(File, fs, new FakeClock(DateTimeOffset.UnixEpoch));

    [Fact]
    public void Unknown_members_survive_a_load_and_save_at_every_level()
    {
        var fs = new FakeFileSystem();
        fs.Put(File, WithUnknowns);
        var store = Store(fs);
        var first = store.Load();
        Assert.Equal(SettingsLoadStatus.Loaded, first.Status);
        Assert.Empty(first.Issues);
        Assert.NotNull(first.Settings.Unknown);
        Assert.NotNull(first.Settings.Capture.Unknown);
        Assert.NotNull(first.Settings.Output.Unknown);
        Assert.NotNull(first.Settings.Editor.Unknown);
        Assert.NotNull(first.Settings.General.Unknown);

        store.Save(first.Settings with { General = first.Settings.General with { Theme = ThemePreference.Light } });
        var written = JsonNode.Parse(fs.Text(File))!;
        var original = JsonNode.Parse(WithUnknowns)!;
        foreach (var (section, member) in new[] { ("", "rootFuture"), ("capture", "captureFuture"), ("output", "outputFuture"), ("editor", "editorFuture"), ("general", "generalFuture") })
        {
            var from = section == "" ? original : original[section]!;
            var to = section == "" ? written : written[section]!;
            Assert.True(to.AsObject().ContainsKey(member), $"{section}.{member} lost");
            Assert.True(JsonNode.DeepEquals(from[member], to[member]), $"{section}.{member} changed: {to[member]?.ToJsonString()}");
        }
        Assert.Contains("Ünïcode + ok", fs.Text(File), StringComparison.Ordinal); // relaxed encoder (P1-12) for unknowns too

        var second = store.Load();
        Assert.Equal(ThemePreference.Light, second.Settings.General.Theme);
        Assert.Equal(first.Settings with { General = first.Settings.General with { Theme = ThemePreference.Light } }, second.Settings);
    }

    [Fact]
    public void Two_loads_of_the_same_file_are_equal()
    {
        var fs = new FakeFileSystem();
        fs.Put(File, WithUnknowns);
        var a = Store(fs).Load().Settings;
        var b = Store(fs).Load().Settings;
        Assert.NotSame(a.Unknown, b.Unknown);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, b with { Output = b.Output with { Unknown = null } });
    }

    [Fact]
    public void Unknown_members_compare_by_content()
    {
        static UnknownJsonMembers M(string json) =>
            JsonSerializer.Deserialize(json, SettingsJsonContext.File.AppSettings)!.Unknown!;
        Assert.Equal(M("""{ "a": { "x": [1, 2] }, "b": "s" }"""), M("""{ "b": "s", "a": { "x": [1, 2] } }"""));
        Assert.NotEqual(M("""{ "a": { "x": [1, 2] } }"""), M("""{ "a": { "x": [2, 1] } }"""));
        Assert.NotEqual(M("""{ "a": 1 }"""), M("""{ "a": 1, "b": 1 }"""));
        Assert.Null(UnknownJsonMembers.NullIfEmpty(new UnknownJsonMembers()));
    }

    [Fact]
    public void An_update_that_changes_nothing_is_no_change_even_with_unknown_members()
    {
        var fs = new FakeFileSystem();
        fs.Put(File, WithUnknowns);
        using var service = new SettingsService(Store(fs));
        service.Load();
        int changes = 0;
        service.Changed += _ => changes++;
        var before = service.Current;
        // A copy of every section with the same values: equal by value, so nothing is raised or written.
        var result = service.Update(s => s with
        {
            Capture = s.Capture with { },
            Output = s.Output with { CopyToClipboard = s.Output.CopyToClipboard },
            Editor = s.Editor with { },
            General = s.General with { },
        }, "nothing", ChangeOrigin.Harness);
        Assert.True(result.Applied);
        Assert.Equal(0, changes);
        Assert.Same(before, service.Current);
        Assert.Empty(fs.Operations);
        Assert.True(service.Saved.IsCompleted);
    }

    [Fact]
    public void Each_section_repairs_its_own_values()
    {
        var issues = new List<string>();
        var capture = new CaptureSettings { Hotkey = default, Annotate = (AnnotateMode)9 }.Normalize(issues);
        Assert.Equal(new CaptureSettings(), capture);
        var output = new OutputSettings { FileNamePattern = " ", SaveFolder = " ", NextCounter = 0, FolderTimeoutSeconds = 0 }.Normalize(issues);
        Assert.Equal(new OutputSettings { FolderTimeoutSeconds = OutputSettings.MinTimeoutSeconds }, output);
        var editor = new EditorSettings { DefaultColor = "#12345", DefaultStroke = UnknownEnumValue.Of<StrokeSize>() }.Normalize(issues);
        Assert.Equal(new EditorSettings(), editor);
        var general = new GeneralSettings { Theme = (ThemePreference)(-1) }.Normalize(issues);
        Assert.Equal(new GeneralSettings(), general);
        Assert.Equal(7, issues.Count); // hotkey, annotate, pattern, counter, timeout, colour, theme; the unknown word was reported by its converter
        Assert.Contains(issues, i => i.Contains("annotate mode 9", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Contains("theme -1", StringComparison.Ordinal));

        var whole = new AppSettings { Capture = null!, Version = 1, General = new GeneralSettings { Theme = (ThemePreference)5 } }.Normalize(out var all);
        Assert.Equal(new AppSettings(), whole);
        Assert.Contains(all, i => i.Contains("capture section missing", StringComparison.Ordinal));
        Assert.Contains(all, i => i.Contains("theme 5", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\"capture\": { \"annotate\": \"Lasso\" }", "AnnotateMode")]
    [InlineData("\"editor\": { \"defaultStroke\": \"Huge\" }", "StrokeSize")]
    [InlineData("\"general\": { \"theme\": \"3\" }", "ThemePreference")]
    [InlineData("\"general\": { \"theme\": \"Light, Dark\" }", "ThemePreference")]
    [InlineData("\"general\": { \"theme\": { \"x\": 1 } }", "ThemePreference")]
    public void An_unknown_enum_value_becomes_the_default_with_an_issue(string member, string type)
    {
        var fs = new FakeFileSystem();
        fs.Put(File, "{ \"version\": 2, " + member + " }");
        var r = Store(fs).Load();
        Assert.Equal(SettingsLoadStatus.Loaded, r.Status);
        Assert.Equal(new AppSettings(), r.Settings);
        Assert.Single(r.Issues);
        Assert.Contains(type, r.Issues[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Enum_words_are_read_in_any_case_and_written_as_their_names()
    {
        var fs = new FakeFileSystem();
        fs.Put(File, """{ "version": 2, "capture": { "annotate": "onscreen" }, "editor": { "defaultStroke": "LARGE" }, "general": { "theme": "light" } }""");
        var store = Store(fs);
        var s = store.Load().Settings;
        Assert.Equal(AnnotateMode.OnScreen, s.Capture.Annotate);
        Assert.Equal(StrokeSize.Large, s.Editor.DefaultStroke);
        Assert.Equal(ThemePreference.Light, s.General.Theme);
        var json = SettingsStore.Serialize(s);
        Assert.Contains("\"annotate\": \"OnScreen\"", json, StringComparison.Ordinal);
        Assert.Contains("\"defaultStroke\": \"Large\"", json, StringComparison.Ordinal);
        Assert.Contains("\"theme\": \"Light\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_enum_in_the_model_has_a_lenient_converter()
    {
        var converters = SettingsJsonContext.Default.Options.Converters.Select(c => c.GetType()).ToHashSet();
        var enums = SettingsLeaves.All().Select(l => l.Type).Where(t => t.IsEnum).Distinct().ToList();
        Assert.NotEmpty(enums);
        foreach (var e in enums) Assert.Contains(typeof(LenientEnumConverter<>).MakeGenericType(e), converters);
    }
}

/// <summary>The leaves of <see cref="AppSettings"/> by reflection (tests only): <c>section.member</c> in the JSON's camel case.</summary>
internal static class SettingsLeaves
{
    public sealed record Leaf(SettingKey Key, Type Type, PropertyInfo Section, PropertyInfo Member);

    public static IReadOnlyList<Leaf> All()
    {
        var leaves = new List<Leaf>();
        foreach (var section in typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!section.PropertyType.IsClass || section.PropertyType == typeof(string) || IsExtension(section)) continue;
            foreach (var member in section.PropertyType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (IsExtension(member)) continue;
                leaves.Add(new Leaf(new SettingKey(Camel(section.Name) + "." + Camel(member.Name)), member.PropertyType, section, member));
            }
        }
        return leaves;
    }

    private static bool IsExtension(PropertyInfo p) => p.GetCustomAttribute<System.Text.Json.Serialization.JsonExtensionDataAttribute>() != null;

    private static string Camel(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);
}

/// <summary>SettingsService (docs/SETTINGS.md 3.2, 3.3): updates, reactors, gates, the save loop, flush.</summary>
public sealed class SettingsServiceTests
{
    private const string File = @"C:\profile\roaming\Shotgun\settings.json";

    private static (SettingsService Service, FakeFileSystem Fs) Make()
    {
        var fs = new FakeFileSystem();
        var service = new SettingsService(new SettingsStore(File, fs, new FakeClock(DateTimeOffset.UnixEpoch)));
        service.Load();
        return (service, fs);
    }

    private static AppSettings OnDisk(FakeFileSystem fs) => JsonSerializer.Deserialize(fs.Text(File), SettingsJsonContext.File.AppSettings)!;

    private static Func<AppSettings, AppSettings> Hotkey(string chord) =>
        s => s with { Capture = s.Capture with { Hotkey = HotkeyChord.TryParse(chord, out var c) ? c : throw new ArgumentException(chord) } };

    private static Func<AppSettings, AppSettings> Counter(int n) => s => s with { Output = s.Output with { NextCounter = n } };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Update_applies_raises_changed_with_before_and_after_and_saves()
    {
        var (service, fs) = Make();
        using var _ = service;
        var seen = new List<SettingsChange>();
        service.Changed += seen.Add; // a reactor
        var start = service.Current;
        var r = service.Update(s => s with { Output = s.Output with { FolderTimeoutSeconds = 30 } }, "timeout 30", ChangeOrigin.Ui);
        Assert.True(r.Applied);
        var change = Assert.Single(seen);
        Assert.Same(start, change.Before);
        Assert.Same(service.Current, change.After);
        Assert.Equal(10, change.Before.Output.FolderTimeoutSeconds);
        Assert.Equal(30, change.After.Output.FolderTimeoutSeconds);
        Assert.Equal("timeout 30", change.What);
        Assert.Equal(ChangeOrigin.Ui, change.Origin);
        await service.Saved.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(30, OnDisk(fs).Output.FolderTimeoutSeconds);
    }

    [Fact]
    public async Task A_gate_veto_leaves_current_and_the_file_untouched()
    {
        var (service, fs) = Make();
        using var _ = service;
        var gate = FakeGate.Returning(_ => CommitResult.Refused("Ctrl+Shift+F9 is taken"));
        service.AddGate(gate);
        int changes = 0;
        service.Changed += _ => changes++;
        var before = service.Current;
        var r = await service.UpdateAsync(Hotkey("Ctrl+Shift+F9"), "hotkey", ChangeOrigin.Ui);
        Assert.False(r.Applied);
        Assert.Equal("Ctrl+Shift+F9 is taken", r.Error);
        Assert.Same(before, service.Current);
        Assert.Equal(0, changes);
        Assert.Equal(1, gate.Calls);
        await service.Saved.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(fs.FileExists(File));
        Assert.Empty(fs.Operations);
    }

    [Fact]
    public async Task A_gate_that_awaits_reapplies_the_change_to_the_then_current_settings()
    {
        var (service, fs) = Make();
        using var _ = service;
        var release = new TaskCompletionSource<CommitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new FakeGate(_ => release.Task);
        service.AddGate(gate);
        var pending = service.UpdateAsync(Hotkey("Ctrl+Shift+F9"), "hotkey", ChangeOrigin.Ui).AsTask();
        Assert.False(pending.IsCompleted);
        // Meanwhile the pipeline takes a counter (no gate applies to it).
        Assert.True(service.Update(Counter(42), "counter", ChangeOrigin.Pipeline).Applied);
        release.SetResult(CommitResult.Ok);
        var r = await pending.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(r.Applied);
        Assert.Equal("Ctrl+Shift+F9", service.Current.Capture.Hotkey.ToString());
        Assert.Equal(42, service.Current.Output.NextCounter);
        await service.Saved.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        var disk = OnDisk(fs);
        Assert.Equal(42, disk.Output.NextCounter);
        Assert.Equal("Ctrl+Shift+F9", disk.Capture.Hotkey.ToString());
    }

    [Fact]
    public async Task A_pending_gate_is_announced_until_it_answers()
    {
        var (service, _) = Make();
        using var __ = service;
        var release = new TaskCompletionSource<CommitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.AddGate(new FakeGate(_ => release.Task));
        var seen = new List<bool>();
        service.GatePendingChanged += () => seen.Add(service.IsGatePending);
        Assert.False(service.IsGatePending);
        // An update no gate applies to is not "pending".
        service.Update(Counter(7), "counter", ChangeOrigin.Pipeline);
        await service.UpdateAsync(Counter(8), "counter", ChangeOrigin.Pipeline);
        Assert.Empty(seen);
        var pending = service.UpdateAsync(Hotkey("Ctrl+Shift+F9"), "hotkey", ChangeOrigin.Ui).AsTask();
        Assert.True(service.IsGatePending);
        Assert.Equal([true], seen);
        release.SetResult(CommitResult.Refused("taken"));
        var r = await pending.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(r.Applied);
        Assert.False(service.IsGatePending);
        Assert.Equal([true, false], seen);
    }

    [Fact]
    public async Task Gated_updates_run_one_at_a_time()
    {
        var (service, _) = Make();
        using var __ = service;
        var first = new TaskCompletionSource<CommitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int inside = 0, most = 0;
        var gate = new FakeGate(async _ =>
        {
            most = Math.Max(most, Interlocked.Increment(ref inside));
            var r = await first.Task;
            Interlocked.Decrement(ref inside);
            return r;
        });
        service.AddGate(gate);
        var a = service.UpdateAsync(Hotkey("Ctrl+Shift+F9"), "a", ChangeOrigin.Ui).AsTask();
        var b = service.UpdateAsync(Hotkey("Ctrl+Shift+F10"), "b", ChangeOrigin.Ui).AsTask();
        first.SetResult(CommitResult.Ok);
        await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(1, most);
        Assert.Equal("Ctrl+Shift+F10", service.Current.Capture.Hotkey.ToString());
    }

    [Fact]
    public async Task A_refusal_undoes_the_gates_that_had_applied()
    {
        var (service, _) = Make();
        using var __ = service;
        var log = new List<string>();
        service.AddGate(FakeGate.Returning(c => { log.Add($"first {c.Before.Capture.Hotkey} -> {c.After.Capture.Hotkey}"); return CommitResult.Ok; }));
        service.AddGate(FakeGate.Returning(_ => { log.Add("second"); return CommitResult.Refused("no"); }));
        var r = await service.UpdateAsync(Hotkey("F9"), "hotkey", ChangeOrigin.Ui);
        Assert.False(r.Applied);
        Assert.Equal(["first Ctrl+PrtScn -> F9", "second", "first F9 -> Ctrl+PrtScn"], log);
        Assert.Equal(HotkeyChord.Default, service.Current.Capture.Hotkey);
    }

    [Fact]
    public async Task A_gate_that_throws_refuses()
    {
        var (service, _) = Make();
        using var __ = service;
        service.AddGate(new FakeGate(_ => throw new InvalidOperationException("boom")));
        var r = await service.UpdateAsync(Hotkey("F9"), "hotkey", ChangeOrigin.Ui);
        Assert.False(r.Applied);
        Assert.Equal("boom", r.Error);
        Assert.Equal(HotkeyChord.Default, service.Current.Capture.Hotkey);
    }

    [Fact]
    public async Task Gates_cannot_be_skipped_and_do_not_run_for_changes_they_do_not_apply_to()
    {
        var (service, _) = Make();
        using var __ = service;
        var gate = FakeGate.Returning(_ => CommitResult.Ok);
        service.AddGate(gate);
        Assert.Throws<InvalidOperationException>(() => service.Update(Hotkey("F9"), "hotkey", ChangeOrigin.Ui));
        Assert.Equal(HotkeyChord.Default, service.Current.Capture.Hotkey);
        Assert.True((await service.UpdateAsync(Counter(5), "counter", ChangeOrigin.Ui)).Applied);
        Assert.True(service.Update(Counter(6), "counter", ChangeOrigin.Ui).Applied);
        Assert.Equal(0, gate.Calls);
    }

    [Fact]
    public async Task A_burst_of_updates_writes_the_last_state_once()
    {
        var (service, fs) = Make();
        using var _ = service;
        using var firstWrite = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        int writes = 0;
        fs.Hook = (op, path) =>
        {
            if (op != "write" || !path.EndsWith(".tmp", StringComparison.Ordinal)) return;
            if (Interlocked.Increment(ref writes) == 1)
            {
                entered.Set();
                firstWrite.Wait(TimeSpan.FromSeconds(10), Ct);
            }
        };
        service.Update(Counter(2), "counter 2", ChangeOrigin.Pipeline);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Ct));
        for (int n = 3; n <= 50; n++) service.Update(Counter(n), $"counter {n}", ChangeOrigin.Pipeline);
        firstWrite.Set();
        await service.Saved.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(2, writes); // the one in progress, then the latest state once
        Assert.Equal(50, OnDisk(fs).Output.NextCounter);
    }

    [Fact]
    public async Task Flush_waits_for_the_write_in_progress_at_most_the_given_time()
    {
        var (service, fs) = Make();
        using var _ = service;
        service.InjectedWriteDelay = TimeSpan.FromMilliseconds(400);
        service.Update(Counter(4242), "counter", ChangeOrigin.Harness);
        Assert.False(service.Flush(TimeSpan.FromMilliseconds(10)));
        Assert.True(service.Flush(TimeSpan.FromSeconds(5)));
        Assert.Equal(4242, OnDisk(fs).Output.NextCounter);
        Assert.True(service.Flush(TimeSpan.Zero));
        await service.Saved;
    }

    [Fact]
    public async Task A_failed_write_is_logged_and_the_next_change_is_written()
    {
        var (service, fs) = Make();
        using var _ = service;
        fs.FailMove = new IOException("disk full");
        service.Update(Counter(7), "counter", ChangeOrigin.Harness);
        await service.Saved.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(fs.FileExists(File));
        fs.FailMove = null;
        service.Update(Counter(8), "counter", ChangeOrigin.Harness);
        await service.Saved.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(8, OnDisk(fs).Output.NextCounter);
    }

    [Fact]
    public void Load_raises_changed_with_origin_load_when_the_file_differs()
    {
        var fs = new FakeFileSystem();
        fs.Put(File, """{ "version": 2, "general": { "theme": "Light" } }""");
        using var service = new SettingsService(new SettingsStore(File, fs, new FakeClock(DateTimeOffset.UnixEpoch)));
        var seen = new List<SettingsChange>();
        service.Changed += seen.Add;
        service.Load();
        var c = Assert.Single(seen);
        Assert.Equal(ChangeOrigin.Load, c.Origin);
        Assert.Equal(ThemePreference.Light, c.After.General.Theme);
        service.Load();
        Assert.Single(seen); // the same file again: no change
    }

    [Fact]
    public async Task The_value_source_reads_writes_through_the_gates_and_reports_only_its_own_changes()
    {
        var (service, _) = Make();
        using var __ = service;
        var lens = new Lens<HotkeyChord>(s => s.Capture.Hotkey, (s, v) => s with { Capture = s.Capture with { Hotkey = v } });
        var source = new SettingValueSource<HotkeyChord>(service, new SettingKey("capture.hotkey"), lens);
        int changed = 0;
        Action onChanged = () => changed++;
        source.Changed += onChanged;
        service.Update(Counter(9), "counter", ChangeOrigin.Pipeline);
        Assert.Equal(0, changed);
        var gate = FakeGate.Returning(c => c.After.Capture.Hotkey.ToString() == "F10" ? CommitResult.Refused("taken") : CommitResult.Ok);
        service.AddGate(gate);
        Assert.True((await source.CommitAsync(new HotkeyChord(HotkeyModifiers.None, 0x78), ChangeOrigin.Ui)).Applied); // F9
        Assert.Equal("F9", source.Current.ToString());
        Assert.Equal(1, changed);
        var refused = await source.CommitAsync(new HotkeyChord(HotkeyModifiers.None, 0x79), ChangeOrigin.Ui); // F10
        Assert.False(refused.Applied);
        Assert.Equal("F9", source.Current.ToString());
        Assert.Equal(1, changed);
        source.Changed -= onChanged;
        service.Update(s => s with { Capture = s.Capture with { Annotate = AnnotateMode.Off } }, "annotate", ChangeOrigin.Ui);
        await service.UpdateAsync(s => lens.Set(s, HotkeyChord.Default), "back", ChangeOrigin.Ui);
        Assert.Equal(1, changed); // unsubscribed
    }

    /// <summary>A gate for the capture hotkey whose outcome the test decides.</summary>
    internal sealed class FakeGate(Func<SettingsChange, Task<CommitResult>> decide) : ISettingGate
    {
        public static FakeGate Returning(Func<SettingsChange, CommitResult> decide) => new(c => Task.FromResult(decide(c)));

        public int Calls { get; private set; }

        public bool Applies(AppSettings before, AppSettings after) => before.Capture.Hotkey != after.Capture.Hotkey;

        public ValueTask<CommitResult> TryApplyAsync(AppSettings before, AppSettings after)
        {
            Calls++;
            return new ValueTask<CommitResult>(decide(new SettingsChange(before, after, "gate", ChangeOrigin.Ui)));
        }
    }
}
