using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Shotgun.App.Output;
using Shotgun.App.Settings;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Output;
using Shotgun.Core.Output.Spool;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --selftest-settings: opens Settings (V1.md 1.6) and drives every control through the same handlers real input
/// uses, then checks the effect live and in settings.json (isolated profile): theme switch, the shortcut recorder
/// fed through its own key handler (modifier display, rejection, a probe chord registered live, a conflict shown
/// inline, Esc, PrtScn on key-up), the toggles, the folder field and the folder picker's start location, the file
/// name pattern preview (valid, invalid, reserved, token chips), launch at sign-in (the profile-file fake; the real
/// Run key is never written), the spool status and Retry now, the editor colour and stroke. With --shots-dir it saves
/// light and dark screenshots (Mica shows the desktop behind: keep them local).
/// </summary>
internal static class SettingsSelfTest
{
    // Probe chords nobody uses: Ctrl+Alt+Shift+F22 / F23 (never the user's real shortcuts).
    private static readonly HotkeyChord Probe = new(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x86);
    private static readonly HotkeyChord Taken = new(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x85);

    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        int exit = Program.ExitFailure;
        var shots = host.Options.ShotsDir;
        if (shots != null) Directory.CreateDirectory(shots);
        try
        {
            var w = host.ShowSettings(activate: false, onMonitor: host.ResolveMonitorOption());
            await Task.Delay(1500); // Mica settles
            r["transparency"] = w.ActualTransparencyLevel.ToString();
            Require(w.ActualTransparencyLevel == WindowTransparencyLevel.Mica, $"backdrop {w.ActualTransparencyLevel}, expected Mica");
            if (shots != null) Shot(w, Path.Combine(shots, "settings_initial.png"));

            await ThemeAsync(host, w, r, shots);
            await HotkeyAsync(host, w, r);
            await TogglesAsync(host, w, r);
            await FolderAsync(host, w, r);
            await PatternAsync(host, w, r);
            await StartupAsync(host, w, r);
            await SpoolAsync(host, w, r);
            await EditorStyleAsync(host, w, r);

            await WithTimeout(host.SettingsSaved, 5000, "settings write");
            var stored = host.SettingsStore.Load();
            Require(stored.Status == SettingsLoadStatus.Loaded && stored.Settings == host.Settings, "settings.json does not match the live settings");
            r["persisted"] = "settings.json == live settings";
            if (shots != null)
            {
                Shot(w, Path.Combine(shots, "settings_final.png"));
                w.ScrollTo(w.ScrollExtent / 2);
                await Task.Delay(300);
                Shot(w, Path.Combine(shots, "settings_middle.png"));
                w.ScrollTo(w.ScrollExtent);
                await Task.Delay(300);
                Shot(w, Path.Combine(shots, "settings_bottom.png"));
            }
            w.Close();
            r["ok"] = true;
            exit = Program.ExitOk;
            Log.Info("SETTINGS SELFTEST PASSED");
        }
        catch (Exception ex)
        {
            r["ok"] = false;
            r["error"] = ex.ToString();
            Log.Error("SETTINGS SELFTEST FAILED", ex);
        }
        finally
        {
            host.Hotkeys.Unregister(AppHost.ProbeHotkeyId);
            if (host.HotkeyStatus != null) host.UnregisterCaptureHotkey(); // leave no global hotkey behind
        }
        r.WriteTo(host.Options.ChildResult ?? Path.Combine(host.Profile.IsolatedRoot ?? ".", "settings-result.json"));
        host.Quit(exit);
    }

    private static async Task<AppSettings> Persisted(AppHost host)
    {
        await WithTimeout(host.SettingsSaved, 5000, "settings write");
        return host.SettingsStore.Load().Settings;
    }

    private static void Shot(SettingsWindow w, string path)
    {
        var frame = Dwm.GetFrameBounds(w.Hwnd);
        Grab(frame, path);
    }

    // ------------------------------------------------------------------ theme

    private static async Task ThemeAsync(AppHost host, SettingsWindow w, HarnessResult r, string? shots)
    {
        w.ThemeCombo.SelectedIndex = 2; // Dark
        await Task.Delay(400);
        Require(host.RequestedTheme == ThemeVariant.Dark && w.ActualThemeVariant == ThemeVariant.Dark, $"dark: requested {host.RequestedTheme}, window {w.ActualThemeVariant}");
        Require((await Persisted(host)).General.Theme == ThemePreference.Dark, "theme Dark not persisted");
        if (shots != null)
        {
            await Task.Delay(600);
            Shot(w, Path.Combine(shots, "settings_dark.png"));
        }
        w.ThemeCombo.SelectedIndex = 1; // Light
        await Task.Delay(400);
        Require(host.RequestedTheme == ThemeVariant.Light && w.ActualThemeVariant == ThemeVariant.Light, $"light: requested {host.RequestedTheme}, window {w.ActualThemeVariant}");
        if (shots != null)
        {
            await Task.Delay(600);
            Shot(w, Path.Combine(shots, "settings_light.png"));
        }
        w.ThemeCombo.SelectedIndex = 0; // Use system setting: follows Windows live
        await Task.Delay(200);
        Require(host.RequestedTheme == ThemeVariant.Default, $"system: requested {host.RequestedTheme}");
        Require((await Persisted(host)).General.Theme == ThemePreference.System, "theme System not persisted");
        r["theme"] = $"ok: Dark, Light, System (now {w.ActualThemeVariant}); in-app only, no system setting touched";
    }

    // ------------------------------------------------------------------ shortcut recorder

    private static async Task HotkeyAsync(AppHost host, SettingsWindow w, HarnessResult r)
    {
        // Recording: modifiers show live, a key without one is rejected inline, the probe chord registers live.
        w.StartRecording();
        Require(w.Recorder.IsRecording && w.RecorderText == "Press a shortcut", $"recording did not start: '{w.RecorderText}'");
        w.HandleRecorderKey(Key.LeftCtrl, KeyModifiers.None, isDown: true);
        Require(w.RecorderText == "Ctrl", $"held Ctrl shows '{w.RecorderText}'");
        w.HandleRecorderKey(Key.LeftCtrl, KeyModifiers.Control, isDown: false);
        var rejected = w.HandleRecorderKey(Key.A, KeyModifiers.None, isDown: true);
        Require(rejected.Status == HotkeyRecordStatus.Rejected && w.HotkeyCaptionIsError && w.HotkeyCaptionText.Contains("Add Ctrl", StringComparison.Ordinal) && w.Recorder.IsRecording,
            $"A alone: {rejected.Status}, caption '{w.HotkeyCaptionText}'");
        var mods = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift;
        var captured = w.HandleRecorderKey(Key.F23, mods, isDown: true);
        await WithTimeout(w.HotkeyApplied, 5000, "the probe chord through the hotkey gate");
        Require(captured.Status == HotkeyRecordStatus.Captured && captured.Chord == Probe, $"probe: {captured.Status} {captured.Chord}");
        Require(host.HotkeyStatus is { Success: true } hs && hs.Chord == Probe && host.Settings.Capture.Hotkey == Probe && !w.HotkeyCaptionIsError,
            $"probe not registered live: {host.HotkeyStatus?.Describe()}, settings {host.Settings.Capture.Hotkey}, caption '{w.HotkeyCaptionText}'");
        Require(w.RecorderText == "Ctrl+Alt+Shift+F23", $"recorder shows '{w.RecorderText}'");
        Require((await Persisted(host)).Capture.Hotkey == Probe, "probe chord not persisted");
        Require(host.TrayToolTip.StartsWith("Shotgun (Ctrl+Alt+Shift+F23)", StringComparison.Ordinal), $"tray tooltip '{host.TrayToolTip}'");

        // A conflict: another registration owns F22; it is reported next to the field and the old shortcut stays.
        var other = host.Hotkeys.Register(AppHost.ProbeHotkeyId, Taken);
        Require(other.Success, "could not take the conflict chord: " + other.Describe());
        w.StartRecording();
        var conflict = w.HandleRecorderKey(Key.F22, mods, isDown: true);
        await WithTimeout(w.HotkeyApplied, 5000, "the conflicting chord through the hotkey gate");
        Require(conflict.Status == HotkeyRecordStatus.Captured, $"F22: {conflict.Status}");
        Require(w.HotkeyCaptionIsError && w.HotkeyCaptionText.Contains("already used by another application", StringComparison.Ordinal),
            $"conflict caption '{w.HotkeyCaptionText}'");
        Require(host.Settings.Capture.Hotkey == Probe && host.HotkeyStatus is { Success: true } again && again.Chord == Probe,
            $"after the conflict: settings {host.Settings.Capture.Hotkey}, registered {host.HotkeyStatus?.Describe()}");
        host.Hotkeys.Unregister(AppHost.ProbeHotkeyId);

        // Esc cancels without a change; PrtScn arrives as key-up only (checked against the recorder, not registered:
        // Ctrl+PrtScn may be the user's real Shotgun shortcut).
        w.StartRecording();
        Require(host.HotkeyStatus is { Success: true }, "status lost while recording");
        var esc = w.HandleRecorderKey(Key.Escape, KeyModifiers.None, isDown: true);
        Require(esc.Status == HotkeyRecordStatus.Cancelled && !w.Recorder.IsRecording && host.Settings.Capture.Hotkey == Probe, $"Esc: {esc.Status}");
        var dry = new HotkeyRecorder();
        dry.Start();
        var prt = dry.KeyUp(KeyMap.ToVirtualKey(Key.PrintScreen), KeyMap.Held(Key.PrintScreen, KeyModifiers.Control, isDown: false));
        Require(prt.Status == HotkeyRecordStatus.Captured && prt.Chord == HotkeyChord.Default, $"Ctrl+PrtScn key-up: {prt.Status} {prt.Chord}");
        r["hotkey"] = $"ok: live modifiers, 'A' rejected inline, {Probe} registered live + persisted + tray, {Taken} conflict shown inline (old kept), Esc cancels, PrtScn via key-up";
    }

    // ------------------------------------------------------------------ toggles

    private static async Task TogglesAsync(AppHost host, SettingsWindow w, HarnessResult r)
    {
        foreach (var (sw, read, name) in new (ToggleSwitch, Func<AppSettings, bool>, string)[]
        {
            (w.CopySwitch, s => s.Output.CopyToClipboard, "copy"),
            (w.SaveSwitch, s => s.Output.SaveToFolder, "save"),
        })
        {
            bool before = read(host.Settings);
            sw.IsChecked = !before;
            Require(read(host.Settings) == !before && read(await Persisted(host)) == !before, $"{name}: toggling did not apply");
            sw.IsChecked = before;
            Require(read(host.Settings) == before && read(await Persisted(host)) == before, $"{name}: toggling back did not apply");
        }
        r["toggles"] = "ok: copy, save (each off and on, applied and persisted)";

        // Annotate: the three-way choice (V1.md 1.4.1), each applied at once and persisted, then back.
        var original = host.Settings.Capture.Annotate;
        var seen = new List<string>();
        foreach (int index in new[] { 1, 2, 0, 1 })
        {
            var mode = SettingsWindow.AnnotateModeAt(index);
            w.AnnotateCombo.SelectedIndex = index;
            Require(host.Settings.Capture.Annotate == mode && (await Persisted(host)).Capture.Annotate == mode, $"annotate {mode}: not applied ({host.Settings.Capture.Annotate})");
            Require(w.AnnotateCaptionText.Length > 0, $"annotate {mode}: no caption");
            seen.Add($"{mode} ('{w.AnnotateCaptionText}')");
        }
        var json = await File.ReadAllTextAsync(host.SettingsStore.Path);
        Require(json.Contains("\"annotate\": \"OnScreen\"", StringComparison.Ordinal) && !json.Contains("openEditorAfterCapture", StringComparison.Ordinal), "settings.json does not hold the annotate mode in its new form");
        w.AnnotateCombo.SelectedIndex = original switch { AnnotateMode.OnScreen => 1, AnnotateMode.Off => 2, _ => 0 };
        Require(host.Settings.Capture.Annotate == original, "annotate: not restored");
        r["annotate"] = "ok: " + string.Join(", ", seen) + "; applied and persisted, settings.json has \"annotate\" only";
    }

    // ------------------------------------------------------------------ folder

    private static async Task FolderAsync(AppHost host, SettingsWindow w, HarnessResult r)
    {
        var folder = Path.Combine(host.Profile.IsolatedRoot!, "targets", "settings-test");
        Directory.CreateDirectory(folder);
        w.FolderTextBox.Text = folder;
        w.CommitFolder();
        await WithTimeout(w.FolderChecked, 8000, "folder check");
        Require(host.Settings.Output.SaveFolder == folder && host.SaveFolder == folder, $"folder: {host.Settings.Output.SaveFolder}");
        Require(w.FolderCaptionText.StartsWith("Images are saved here", StringComparison.Ordinal), $"folder caption '{w.FolderCaptionText}'");

        w.FolderTextBox.Text = "relative\\path";
        w.CommitFolder();
        Require(host.Settings.Output.SaveFolder == folder && w.FolderCaptionText.StartsWith("Enter a full path", StringComparison.Ordinal), $"relative path accepted: '{w.FolderCaptionText}'");

        var missing = Path.Combine(folder, "new-sub");
        w.ApplyPickedFolder(missing); // what Browse does with the picked folder
        await WithTimeout(w.FolderChecked, 8000, "folder check");
        Require(host.Settings.Output.SaveFolder == missing && w.FolderCaptionText.Contains("created at the first save", StringComparison.Ordinal), $"missing folder caption '{w.FolderCaptionText}'");

        // The picker's start location: a local folder is used; a share is never touched (resolved without I/O).
        var local = await SettingsWindow.SafePickerStartAsync(folder);
        long t0 = Timing.Now;
        var unc = await SettingsWindow.SafePickerStartAsync(@"\\shotgun-test.invalid\share\x");
        double uncMs = Timing.Ms(t0, Timing.Now);
        Require(local == folder && unc == null && uncMs < 5, $"picker start: local '{local}', UNC '{unc}' in {uncMs:F2} ms");

        w.FolderTextBox.Text = "";
        w.CommitFolder();
        await WithTimeout(w.FolderChecked, 8000, "folder check");
        Require(host.Settings.Output.SaveFolder == null && host.SaveFolder == host.DefaultSaveFolder && w.FolderCaptionText.StartsWith("Default folder", StringComparison.Ordinal),
            $"default: {host.Settings.Output.SaveFolder}, caption '{w.FolderCaptionText}'");
        r["folder"] = $"ok: set, relative path rejected, picked folder applied (created later), cleared to the default; picker start local='{local}', UNC=null in {uncMs:F2} ms without I/O";
    }

    // ------------------------------------------------------------------ file name pattern

    private static async Task PatternAsync(AppHost host, SettingsWindow w, HarnessResult r)
    {
        w.PatternTextBox.Text = "{yyyy}-{MM}-{dd} shot {counter}";
        var expect = FileNamePattern.Render("{yyyy}-{MM}-{dd} shot {counter}", new FileNameValues(DateTimeOffset.Now, host.Settings.Output.NextCounter, 1)).Name + ".png";
        Require(w.PreviewText == expect && w.PatternNoteText.Length == 0, $"preview '{w.PreviewText}', expected '{expect}', note '{w.PatternNoteText}'");
        Require(host.Settings.Output.FileNamePattern == "{yyyy}-{MM}-{dd} shot {counter}" && (await Persisted(host)).Output.FileNamePattern == host.Settings.Output.FileNamePattern, "valid pattern not saved");

        w.PatternTextBox.Text = "{window} title";
        Require(w.PatternNoteIsError && w.PatternNoteText.Contains("Unknown token {window}", StringComparison.Ordinal), $"unknown token note '{w.PatternNoteText}'");
        Require(host.Settings.Output.FileNamePattern == "{yyyy}-{MM}-{dd} shot {counter}", "an invalid pattern replaced the saved one");

        w.PatternTextBox.Text = "CON";
        Require(w.PreviewText == "_CON.png" && w.PatternNoteText.Contains("reserved device name", StringComparison.Ordinal), $"CON: preview '{w.PreviewText}', note '{w.PatternNoteText}'");

        w.PatternTextBox.Text = new string('x', 300);
        Require(w.PreviewText.Length == FileNameSanitizer.DefaultMaxLength + 4 && w.PatternNoteText.Contains("shortened", StringComparison.OrdinalIgnoreCase), $"long: {w.PreviewText.Length} chars");

        w.PatternTextBox.Text = "a:b?c";
        Require(w.PreviewText == "a_b_c.png" && !w.PatternNoteIsError, $"bad chars: '{w.PreviewText}'");

        w.PatternTextBox.Text = "shot ";
        w.PatternTextBox.CaretIndex = 5;
        w.InsertToken("{monitor}");
        Require(w.PatternTextBox.Text == "shot {monitor}" && w.PreviewText == "shot 1.png", $"token chip: '{w.PatternTextBox.Text}' -> '{w.PreviewText}'");
        w.PatternTextBox.Text = FileNamePattern.Default;
        Require((await Persisted(host)).Output.FileNamePattern == FileNamePattern.Default, "default pattern not saved");
        r["pattern"] = $"ok: live preview '{expect}', unknown token rejected inline (saved pattern kept), CON -> _CON.png, 300 chars capped, a:b?c -> a_b_c.png, token chip inserted";
    }

    // ------------------------------------------------------------------ launch at sign-in

    private static async Task StartupAsync(AppHost host, SettingsWindow w, HarnessResult r)
    {
        var runKeyBefore = RunKeyStartupRegistration.ReadValue();
        Require(host.StartupRegistration is ProfileStartupRegistration, $"an isolated run uses {host.StartupRegistration.GetType().Name}, not the profile fake");
        var fakeFile = ((ProfileStartupRegistration)host.StartupRegistration).File;
        RequireInsideProfile(host, fakeFile);
        w.StartupSwitch.IsChecked = true;
        await WithTimeout(w.StartupUpdated, 5000, "launch at sign-in on");
        Require(File.Exists(fakeFile) && (await File.ReadAllTextAsync(fakeFile)).Trim() == "\"" + Environment.ProcessPath + "\"", "the fake Run value is not the quoted exe path");
        Require(w.StartupIsOn && w.StartupCaptionText.StartsWith("Shotgun starts in the tray", StringComparison.Ordinal) && host.Settings.General.LaunchAtSignIn,
            $"on: toggle {w.StartupIsOn}, caption '{w.StartupCaptionText}'");
        w.StartupSwitch.IsChecked = false;
        await WithTimeout(w.StartupUpdated, 5000, "launch at sign-in off");
        Require(!File.Exists(fakeFile) && !w.StartupIsOn && !host.Settings.General.LaunchAtSignIn, "off: the fake value is still there");
        Require(RunKeyStartupRegistration.ReadValue() == runKeyBefore, "THE REAL RUN KEY CHANGED");
        r["launch_at_sign_in"] = $"ok: on writes \"{Path.GetFileName(Environment.ProcessPath)}\" to {Path.GetFileName(fakeFile)} in the profile, off removes it; real Run key {(runKeyBefore == null ? "has no Shotgun value" : "unchanged")}";
    }

    // ------------------------------------------------------------------ spool status and Retry now

    private static async Task SpoolAsync(AppHost host, SettingsWindow w, HarnessResult r)
    {
        Require(w.SpoolTitleText == "Everything is saved" && !w.RetryNowEnabled, $"empty spool shows '{w.SpoolTitleText}', retry enabled {w.RetryNowEnabled}");
        var fake = host.FakeTarget ?? throw new HarnessException("no fake target");
        host.Spool.Options = host.Spool.Options with { Backoff = [TimeSpan.FromMinutes(10)] };
        fake.Mode = FakeTargetMode.Failing;
        var bytes = PngBytes();
        var ticket = await host.Spool.EnqueueAsync(bytes, Path.Combine(host.Profile.IsolatedRoot!, "targets", "spool-test"), "retry-me", ".png");
        var first = await WithTimeout(ticket.FirstAttempt, 5000, "failing attempt");
        Require(first.Outcome == SpoolOutcome.Pending, "the failing target delivered");
        await Task.Delay(150);
        Require(w.SpoolTitleText == "1 image is waiting to be saved" && w.RetryNowEnabled && w.SpoolCaptionText.Contains("Next try in", StringComparison.Ordinal),
            $"pending: '{w.SpoolTitleText}' / '{w.SpoolCaptionText}', retry enabled {w.RetryNowEnabled}");
        if (host.Options.ShotsDir is { } shots)
        {
            w.ShowSpoolCard();
            await Task.Delay(300);
            Shot(w, Path.Combine(shots, "settings_spool_pending.png"));
        }
        fake.Mode = FakeTargetMode.Ok;
        var results = await WithTimeout(w.RetryNowAsync(), 10000, "Retry now");
        Require(results.Count == 1 && results[0].Outcome == SpoolOutcome.Delivered, "Retry now did not deliver");
        await Task.Delay(150);
        Require(w.SpoolTitleText == "Everything is saved" && !w.RetryNowEnabled, $"after retry: '{w.SpoolTitleText}'");
        r["spool"] = $"ok: '1 image is waiting to be saved' with the next try, Retry now delivered {Path.GetFileName(results[0].FinalPath)}, back to 'Everything is saved'";
    }

    private static byte[] PngBytes()
    {
        using var px = Core.Imaging.TestPattern.Create(new Core.Geometry.PxRect(0, 0, 64, 48));
        return Rendering.PngEncoder.EncodeBytes(px, Rendering.PngEncoder.DefaultOptions);
    }

    // ------------------------------------------------------------------ editor defaults

    private static async Task EditorStyleAsync(AppHost host, SettingsWindow w, HarnessResult r)
    {
        var key = EditorPalette.Keys[3];
        w.PickColor(key);
        await Task.Delay(50);
        Require(host.Settings.Editor.DefaultColor == key && w.IsSwatchSelected(key), $"colour {host.Settings.Editor.DefaultColor}");
        w.PickStroke(StrokeSize.Large);
        Require(host.Settings.Editor.DefaultStroke == StrokeSize.Large && w.IsStrokeSelected(StrokeSize.Large) && !w.IsStrokeSelected(StrokeSize.Medium), "stroke not applied");
        var p = await Persisted(host);
        Require(p.Editor.DefaultColor == key && p.Editor.DefaultStroke == StrokeSize.Large, "editor style not persisted");
        w.PickColor(EditorPalette.AccentKey);
        w.PickStroke(StrokeSize.Medium);
        r["editor_style"] = $"ok: colour {key} and Thick applied and persisted, then reset";
    }
}
