using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Shotgun.App.Capture;
using Shotgun.App.Editor;
using Shotgun.App.Output;
using Shotgun.App.Settings;
using Shotgun.App.Settings.Controls;
using Shotgun.App.Settings.Editors;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Settings.Rendering;
using Shotgun.App.Shell;
using Shotgun.App.Theme;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Output;
using Shotgun.Core.Output.Spool;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;
using Shotgun.Platform.Windows;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --selftest-settings (docs/SETTINGS.md 9): the main window, driven through its own handlers in-process
/// (no synthetic input; window messages only to our own window; key events raised on our own controls), with an
/// isolated profile. Checks: no screen factory ran before the window opened; the window is cloaked until its first
/// frame and opaque (no backdrop); the top bar's WM_NCHITTEST answers; for every row of every page, each value set
/// through the row's control, checked live and in settings.json, undone and redone (the shortcut through the hotkey
/// gate, on probe chords only); the app theme applied live; the number row's slider drag as one undo entry, its box's
/// snapping and clamping, reset to default; typing as one undo entry and validation keeping the last valid value;
/// EnabledWhen; a gated change pending, a refused undo, an undo through a gate; the shortcut field: recording, live
/// modifiers, refusals, a conflict with the old chord kept, Esc, focus loss and another screen cancelling, PrtScn on
/// key-up, Clear, Alt+digit and Ctrl+Z taken while recording, undo and redo re-registering, a refused undo, a failed
/// registration's attention, the retry, and the hotkey never left paused; the folder field: reachable, will be created,
/// unreachable (attention), invalid entries kept, the picker's result and start location, the default folder; the file
/// name field: preview, unknown token, reserved name, length, characters, chips at the caret; the spool row and Retry
/// now with the fake target (attention); Ctrl+Z / Ctrl+Y at window level and not inside a text box; Alt+digit; deep
/// links (and unknown ones); the "On this page" anchors; one Tab stop per list; launch at sign-in through the profile
/// fake (the real Run key unchanged); the Status screen; the attention dots; state.json, a window closed while it
/// records, and reopening on the last screen; then every way of opening Settings: the tray menu's Settings item (its
/// own click path), a second launch (the single-instance signal of this profile's scope) and the "Shortcut
/// unavailable" toast's Open Settings button (to the shortcut row), each opening the window, and while it is open
/// bringing it forward and following the link. With --shots-dir it writes every screen in both themes, rendered from
/// the window itself (synthetic content).
/// </summary>
internal static class SettingsSelfTest
{
    private const int HtClient = 1, HtCaption = 2, HtMinButton = 8, HtMaxButton = 9, HtLeft = 10, HtTop = 12, HtBottomRight = 17, HtClose = 20;

    // Probe chords nobody uses (Ctrl+Alt+Shift+F21 to F23): the only chords an automated run registers (CaptureHotkey.IsHarnessProbe).
    private const HotkeyModifiers ProbeMods = HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift;
    private static readonly HotkeyChord Probe = new(ProbeMods, 0x86);   // F23
    private static readonly HotkeyChord Probe2 = new(ProbeMods, 0x84);  // F21
    private static readonly HotkeyChord Taken = new(ProbeMods, 0x85);   // F22

    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        var checks = new List<string>();
        int exit = Program.ExitFailure;
        string? shots = host.Options.ShotsDir;
        if (shots != null) Directory.CreateDirectory(shots);
        var gate = new LabGate();
        var app = Application.Current!;
        var initialVariant = app.RequestedThemeVariant;
        MainWindow? w = null;
        try
        {
            // ---- nothing built before the window opens
            Require(host.Screens.FactoryCalls == 0, $"{host.Screens.FactoryCalls} screen factories ran before the window opened");
            host.Screens.Add(new ScreenRegistration(HarnessLabPage.Id, 90, AtBottom: false, () => new SettingsPageScreen(HarnessLabPage.Build(), host.Attention)));
            host.SettingsService.AddGate(gate);
            Require(host.Screens.FactoryCalls == 0, "registering a screen ran its factory");
            checks.Add("screen factories: 0 calls before the window opens (registering one runs nothing)");

            w = await OpenAsync(host);
            int screens = w.ScreenList.Count;
            Require(host.Screens.FactoryCalls == screens, $"{host.Screens.FactoryCalls} factory calls for {screens} screens");
            Require(w.WasCloakedWhenOpened, "the window was not cloaked when it opened (it must be hidden until its first frame)");
            Require(Dwm.GetCloaked(w.Hwnd) == 0, "the window is still cloaked after its first frame");
            Require(w.CurrentScreen?.Id == CaptureSettingsPage.Id, $"a fresh profile opened '{w.CurrentScreen?.Id}', not the first screen");
            Require(string.Join(",", w.ScreenList.Select(s => s.Id)) == "capture,output,editor,general,lab,status", $"rail order {string.Join(",", w.ScreenList.Select(s => s.Id))}");
            r["open_ms"] = Timing.Ms(w.OpenRequestedAt, w.FirstFramePresentedAt);
            checks.Add($"opened on the first screen ({string.Join(", ", w.ScreenList.Select(s => s.Id))}); cloaked until the first frame, then shown {Timing.Ms(w.OpenRequestedAt, w.FirstFramePresentedAt):F0} ms after the request; {screens} factory calls");
            Require(Math.Abs(w.Width - MainWindow.DefaultWidth) < 1 || w.Width < MainWindow.DefaultWidth, $"width {w.Width}");
            Require(w.MinWidth <= MainWindow.MinimumWidth && w.MinHeight <= MainWindow.MinimumHeight, $"min {w.MinWidth} x {w.MinHeight}");
            // No backdrop at all (no Mica, acrylic or blur), an opaque background (docs/SETTINGS.md 5).
            Require(w.TransparencyLevelHint.Count == 0 && w.Background is ISolidColorBrush { Color.A: 255 }, $"backdrop hint [{string.Join(", ", w.TransparencyLevelHint)}], background {w.Background}");
            checks.Add($"size {w.Width:F0} x {w.Height:F0} DIP (default {MainWindow.DefaultWidth} x {MainWindow.DefaultHeight}, fitted to the work area), minimum {w.MinWidth:F0} x {w.MinHeight:F0}; no backdrop, opaque background");

            await TitleBarAsync(w, checks);
            await AltDigitAsync(w, checks);
            await SchemaWalkAsync(host, w, checks);
            await ThemeAppliesAsync(host, w, checks);
            await NumberRowAsync(host, w, checks);
            await LabTextAsync(w, checks);
            await EnabledWhenAsync(host, w, checks);
            await AnnotateJsonAsync(host, w, checks);
            await GatesAsync(host, w, gate, checks);
            await HotkeyAsync(host, w, checks);
            await FolderAsync(host, w, checks);
            await PatternAsync(host, w, checks);
            await KeysAsync(w, checks);
            await DeepLinksAsync(w, checks);
            await AnchorsAsync(w, checks);
            await TabStopsAsync(w, checks);
            await LaunchAtSignInAsync(host, w, checks);
            await StatusAsync(host, w, checks);
            await AttentionAsync(host, w, checks);
            if (shots != null) await ScreenshotsAsync(host, w, shots, checks);

            await WithTimeout(host.SettingsSaved, 5000, "settings write");
            var stored = host.SettingsStore.Load();
            Require(stored.Status == SettingsLoadStatus.Loaded && stored.Settings == host.Settings, "settings.json does not match the live settings");
            checks.Add("settings.json == live settings");

            await StateAndReopenAsync(host, w, checks);
            w = null;
            await EntryPointsAsync(host, checks);
            r["ok"] = true;
            exit = Program.ExitOk;
            Log.Info($"SETTINGS SELFTEST PASSED ({checks.Count} checks)");
        }
        catch (Exception ex)
        {
            r["ok"] = false;
            r["error"] = ex.ToString();
            Log.Error("SETTINGS SELFTEST FAILED", ex);
        }
        finally
        {
            gate.Release();
            app.RequestedThemeVariant = initialVariant;
            w?.Close();
            host.CloseSettings();
            // Leave no global hotkey behind (probe chords only were ever registered).
            host.Hotkeys.Unregister(AppHost.ProbeHotkeyId);
            if (host.HotkeyStatus != null) host.UnregisterCaptureHotkey();
        }
        r["checks"] = checks;
        foreach (var c in checks) Log.Info("check: " + c);
        r.WriteTo(host.Options.ChildResult ?? Path.Combine(host.Profile.IsolatedRoot ?? ".", "settings-result.json"));
        host.Quit(exit);
    }

    private static async Task<MainWindow> OpenAsync(AppHost host, string? link = null)
    {
        var w = await OpenSettingsAsync(host, link);
        await SettleAsync(w);
        return w;
    }

    private static async Task SettleAsync(MainWindow w, int ms = 60)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        await Task.Delay(ms);
        w.UpdateLayout();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static async Task<AppSettings> PersistedAsync(AppHost host)
    {
        await WithTimeout(host.SettingsSaved, 5000, "settings write");
        return host.SettingsStore.Load().Settings;
    }

    private static PageView Page(MainWindow w, string id)
    {
        if (w.ViewOf(id) == null) w.Navigate(id);
        return w.ViewOf(id) as PageView ?? throw new HarnessException($"no page view for '{id}'");
    }

    private static SettingRowView<T> Row<T>(MainWindow w, string page, SettingDescriptor<T> d) =>
        Page(w, page).Rows.TryGetValue(d.Key.Path, out var row) && row is SettingRowView<T> typed ? typed : throw new HarnessException($"no row {d.Key} on '{page}'");

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>A key event raised on our own control: it runs the window's tunnel handler and the control's own, as a
    /// real key press would (in-process, never synthetic global input).</summary>
    private static void RaiseKey(Control target, Key key, PhysicalKey physical, KeyModifiers modifiers, bool down = true) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = down ? InputElement.KeyDownEvent : InputElement.KeyUpEvent, Key = key, PhysicalKey = physical, KeyModifiers = modifiers, Source = target });

    private static async Task WaitForAsync(Func<bool> condition)
    {
        while (!condition()) await Task.Delay(20);
    }

    // ------------------------------------------------------------------ title bar (spec 2.2)

    private static int HitTest(MainWindow w, int x, int y)
    {
        // CLAUDE.md rule 3: OwnWindowMessages refuses a null handle and any window not owned by this process.
        nint lp = (nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF));
        return (int)OwnWindowMessages.Send(w.Hwnd, 0x0084 /* WM_NCHITTEST */, 0, lp);
    }

    private static (int X, int Y) ScreenPoint(MainWindow w, Visual v, double fx = 0.5, double fy = 0.5)
    {
        var client = Dwm.GetClientScreenRect(w.Hwnd);
        var p = v.TranslatePoint(new Point(v.Bounds.Width * fx, v.Bounds.Height * fy), w) ?? throw new HarnessException("not in the window");
        return (client.X + (int)Math.Round(p.X * w.RenderScaling), client.Y + (int)Math.Round(p.Y * w.RenderScaling));
    }

    private static async Task TitleBarAsync(MainWindow w, List<string> checks)
    {
        uint style = Dwm.GetStyle(w.Hwnd);
        Require((style & Dwm.StyleCaption) == Dwm.StyleCaption && (style & Dwm.StyleThickFrame) != 0 && (style & Dwm.StyleMaximizeBox) != 0 && (style & Dwm.StyleMinimizeBox) != 0,
            $"window style 0x{style:X8} lacks WS_CAPTION, WS_THICKFRAME, WS_MINIMIZEBOX or WS_MAXIMIZEBOX (Windows' snap, Win+Arrow and maximise need them)");
        Require(w.IsExtendedIntoWindowDecorations, "the client area is not extended into the frame");

        var results = new List<string>();
        void Expect(string what, (int X, int Y) p, int want)
        {
            int got = HitTest(w, p.X, p.Y);
            Require(got == want, $"WM_NCHITTEST {what} at ({p.X}, {p.Y}) = {got}, expected {want}");
            results.Add($"{what} {got}");
        }
        void ExpectAll(string tag)
        {
            Expect(tag + " drag area", ScreenPoint(w, w.DragArea, 0.45, 0.5), HtCaption);
            Expect(tag + " undo", ScreenPoint(w, w.UndoButton), HtClient);
            Expect(tag + " minimise", ScreenPoint(w, w.MinimizeButton), HtMinButton);
            Expect(tag + " maximise", ScreenPoint(w, w.MaximizeButton), HtMaxButton);
            Expect(tag + " close", ScreenPoint(w, w.CloseButton), HtClose);
            Expect(tag + " content", ScreenPoint(w, w.Rail, 0.5, 0.5), HtClient);
        }
        ExpectAll("normal");
        var client = Dwm.GetClientScreenRect(w.Hwnd);
        Expect("normal left border", (client.X - 3, client.Y + client.Height / 2), HtLeft);
        Expect("normal bottom-right corner", (client.X + client.Width + 3, client.Y + client.Height + 3), HtBottomRight);
        Expect("normal top edge", (client.X + client.Width / 3, client.Y + 1), HtTop);

        // Maximised (cloaked, so the user's screen is not covered): the client area is the work area, the top bar starts
        // at its top (nothing in the off-screen margin), and the top edge is caption, not a resize border.
        var m = Core.Geometry.MonitorLayout.FromPoint(App.Host.CurrentMonitors, new Core.Geometry.PxPoint(client.X + client.Width / 2, client.Y + client.Height / 2)) ?? Core.Geometry.MonitorLayout.Primary(App.Host.CurrentMonitors);
        Dwm.Cloak(w.Hwnd, true);
        try
        {
            Click(w.MaximizeButton);
            await SettleAsync(w, 400);
            Require(w.WindowState == WindowState.Maximized, $"the maximise button left the window {w.WindowState}");
            var mc = Dwm.GetClientScreenRect(w.Hwnd);
            var wa = m.WorkArea;
            Require(Math.Abs(mc.X - wa.X) <= 1 && Math.Abs(mc.Y - wa.Y) <= 1 && Math.Abs(mc.Width - wa.Width) <= 2 && Math.Abs(mc.Height - wa.Height) <= 2,
                $"maximised client {mc} is not the work area {wa}");
            var barTop = w.TopBar.TranslatePoint(default, w) ?? default;
            Require(barTop.Y >= w.OffScreenMargin.Top - 0.5, $"top bar at {barTop.Y}, off-screen margin {w.OffScreenMargin}");
            ExpectAll("maximised");
            Expect("maximised top edge", (mc.X + mc.Width / 3, mc.Y), HtCaption);
            checks.Add($"maximised: client {mc} = work area {wa}, off-screen margin {w.OffScreenMargin}, top bar at y {barTop.Y}");
            Click(w.MaximizeButton);
            await SettleAsync(w, 400);
            Require(w.WindowState == WindowState.Normal, $"restore left the window {w.WindowState}");
        }
        finally
        {
            Dwm.Cloak(w.Hwnd, false);
        }
        checks.Add($"title bar: style 0x{style:X8} (caption, thick frame, min and max boxes); WM_NCHITTEST {string.Join(", ", results)} (1 client, 2 caption, 8 min, 9 max, 10 left, 12 top, 17 bottom-right, 20 close)");
    }

    // ------------------------------------------------------------------ Alt+digit

    private static async Task AltDigitAsync(MainWindow w, List<string> checks)
    {
        var seen = new List<string>();
        for (int i = 0; i < w.ScreenList.Count; i++)
        {
            var physical = Enum.Parse<PhysicalKey>("Digit" + (i + 1));
            Require(w.HandleShortcut(Key.D1 + i, physical, KeyModifiers.Alt), $"Alt+{i + 1} not handled");
            Require(w.CurrentScreen?.Id == w.ScreenList[i].Id, $"Alt+{i + 1} opened '{w.CurrentScreen?.Id}'");
            seen.Add($"Alt+{i + 1} {w.CurrentScreen!.Id}");
            await SettleAsync(w, 10);
        }
        Require(!w.HandleShortcut(Key.D9, PhysicalKey.Digit9, KeyModifiers.Alt), "Alt+9 handled with fewer than nine screens");
        Require(w.RailToolTip(GeneralSettingsPage.Id)?.Contains("(Alt+", StringComparison.Ordinal) == true, $"rail tooltip '{w.RailToolTip(GeneralSettingsPage.Id)}'");
        w.Navigate(0);
        checks.Add($"Alt+digit (physical keys): {string.Join(", ", seen)}; Alt+9 not handled; rail tooltips name the shortcut ('{w.RailToolTip(GeneralSettingsPage.Id)}')");
    }

    // ------------------------------------------------------------------ the schema walk (spec 9)

    private static async Task SchemaWalkAsync(AppHost host, MainWindow w, List<string> checks)
    {
        var walked = new List<string>();
        foreach (var screen in w.ScreenList.OfType<SettingsPageScreen>())
        {
            var view = Page(w, screen.Id);
            w.Navigate(screen.Id);
            foreach (var row in view.Rows.Values.Where(r => r.Row is SettingRow))
            {
                var walker = WalkerOf(row) ?? throw new HarnessException($"{screen.Id}/{row.Row.Id}: no walker for this row's type (add it to WalkerOf)");
                var n = await walker.WalkAsync(host, w);
                Require(n > 0, $"{screen.Id}/{walker.Key}: no value walked");
                walked.Add($"{screen.Id}/{walker.Key} ({n} values)");
            }
        }
        Require(walked.Count >= 12, $"only {walked.Count} rows walked");
        Require(host.CaptureHotkey.Suspensions == 0 && !host.CaptureHotkey.IsSuspended && host.HotkeyStatus == null, $"after the walk the hotkey is paused ({host.CaptureHotkey.Suspensions}) or registered ({host.HotkeyStatus?.Describe()})");
        checks.Add($"schema walk: every value of every row set through its control (the shortcut through the hotkey gate, on probe chords), checked live and in settings.json, undone and redone: {string.Join(", ", walked)}");
    }

    /// <summary>The walk of one row (implemented for each T by <see cref="WalkerFor{T}"/>).</summary>
    private interface IWalkableRow
    {
        string Key { get; }

        Task<int> WalkAsync(AppHost host, MainWindow w);
    }

    // ------------------------------------------------------------------ the app theme applies live

    private static async Task ThemeAppliesAsync(AppHost host, MainWindow w, List<string> checks)
    {
        var row = Row(w, GeneralSettingsPage.Id, GeneralSettingsPage.Theme);
        w.Navigate(GeneralSettingsPage.Id);
        var original = row.Value;
        foreach (var (pref, variant) in new[] { (ThemePreference.Light, ThemeVariant.Light), (ThemePreference.Dark, ThemeVariant.Dark), (ThemePreference.System, ThemeVariant.Default) })
        {
            row.TypedEditor!.Drive(pref);
            await row.Pending;
            await SettleAsync(w, 100);
            Require(host.RequestedTheme == variant && (pref == ThemePreference.System || w.ActualThemeVariant == variant), $"{pref}: requested {host.RequestedTheme}, window {w.ActualThemeVariant}");
        }
        row.TypedEditor!.Drive(original);
        await row.Pending;
        w.History.Clear();
        checks.Add($"app theme: Light, Dark and Follow Windows apply at once (in-app only, no system setting), back to {original}");
    }

    // ------------------------------------------------------------------ the number row: slider, box, reset (Output, Give up after)

    private static async Task NumberRowAsync(AppHost host, MainWindow w, List<string> checks)
    {
        w.Navigate(OutputSettingsPage.Id);
        var timeout = Row(w, OutputSettingsPage.Id, OutputSettingsPage.FolderTimeoutSeconds);
        var slider = (SliderWithBox<int>)timeout.Editor;
        int start = timeout.Value;

        // One undo entry per slider drag: the thumb's routed drag events open and close the group.
        w.History.Clear();
        slider.Slider.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragStartedEvent, Vector = default });
        Require(slider.DragGroup != null, "no history group opened by the drag start");
        foreach (var v in new[] { 20, 35, 50 })
        {
            slider.Slider.Value = v;
            await timeout.Pending;
        }
        slider.Slider.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragCompletedEvent, Vector = default });
        Require(timeout.Value == 50 && host.Settings.Output.FolderTimeoutSeconds == 50 && w.History.UndoCount == 1, $"drag: value {timeout.Value}, {w.History.UndoCount} undo entries");
        Require(slider.Box.Text == "50", $"box shows '{slider.Box.Text}' while the slider is at 50");
        Require(host.Spool.Options.MoveTimeout == TimeSpan.FromSeconds(50), $"the spool's move timeout is {host.Spool.Options.MoveTimeout} (the reactor)");
        var undo = await w.UndoAsync();
        Require(undo.Applied && timeout.Value == start, $"undoing the drag gave {timeout.Value}, expected {start}");
        checks.Add($"Give up after: slider drag {start} -> 20 -> 35 -> 50 is one undo entry and reaches the spool's move timeout; undo returns to {start}");

        // The number box: Enter / losing focus commit; clamped values say so for 2 s; junk restores the value.
        slider.Box.Text = "500";
        await slider.CommitBoxAsync();
        Require(timeout.Value == 120 && slider.Box.Text == "120" && slider.IsKeptWithinShown, $"500 -> {timeout.Value} (box '{slider.Box.Text}', hint {slider.IsKeptWithinShown})");
        Require(slider.KeptWithinText == "Kept within 1 to 120", $"hint '{slider.KeptWithinText}'");
        slider.Box.Text = "abc";
        await slider.CommitBoxAsync();
        Require(timeout.Value == 120 && slider.Box.Text == "120", $"'abc' -> {timeout.Value}, box '{slider.Box.Text}'");
        slider.Box.Text = "";
        await slider.CommitBoxAsync();
        Require(slider.Box.Text == "120", $"empty box shows '{slider.Box.Text}'");
        slider.Box.Text = "12.4";
        await slider.CommitBoxAsync();
        Require(timeout.Value == 12, $"12.4 -> {timeout.Value} (step 1)");
        await Task.Delay(SliderWithBox<int>.KeptWithinShownFor + TimeSpan.FromMilliseconds(300));
        Require(!slider.IsKeptWithinShown, "the 'Kept within' hint is still shown after 2 s");
        checks.Add("number box: 500 -> 120 with 'Kept within 1 to 120' for 2 s, 'abc' and empty restore 120, 12.4 snaps to 12");

        // Reset to default: shown only when the value differs, hidden without changing the layout.
        Require(timeout.ResetShown && ToolTip.GetTip(timeout.ResetButton) as string == "Reset to default (10 s)", $"reset shown {timeout.ResetShown}, tip '{ToolTip.GetTip(timeout.ResetButton)}'");
        double width = timeout.ResetButton.Bounds.Width;
        Click(timeout.ResetButton);
        await timeout.Pending;
        Require(timeout.Value == 10 && !timeout.ResetShown && timeout.ResetButton.Bounds.Width == width && timeout.ResetButton.IsVisible, $"after reset: {timeout.Value}, shown {timeout.ResetShown}");
        Require((await PersistedAsync(host)).Output.FolderTimeoutSeconds == 10, "reset not persisted");
        var folderReset = Row(w, OutputSettingsPage.Id, OutputSettingsPage.SaveFolder).ResetButton;
        Require(ToolTip.GetTip(folderReset) as string == "Reset to default (the default folder)", $"the folder's reset tooltip '{ToolTip.GetTip(folderReset)}'");
        w.History.Clear();
        checks.Add("reset to default: tooltip 'Reset to default (10 s)' (the folder's: 'the default folder'), resets and persists, then hidden (opacity 0, no input) with the layout unchanged");
    }

    // ------------------------------------------------------------------ the generic text editor (lab: no real page uses it)

    private static async Task LabTextAsync(MainWindow w, List<string> checks)
    {
        w.Navigate(HarnessLabPage.Id);
        var row = Row(w, HarnessLabPage.Id, HarnessLabPage.Text);
        var text = (TextEditor)row.Editor;
        string original = row.Value;
        w.History.Clear();
        Require(text.Box.Focus(), "the lab text box did not take the focus");
        foreach (var t in new[] { "s", "sh", "shot {counter}" })
        {
            text.Drive(t);
            await row.Pending;
        }
        Require(row.Value == "shot {counter}" && w.History.UndoCount == 1, $"typing: '{row.Value}', {w.History.UndoCount} entries");
        Require(!w.HandleShortcut(Key.Z, PhysicalKey.Z, KeyModifiers.Control), "Ctrl+Z inside a text box was taken by the window");
        text.Drive("{window} x");
        await row.Pending;
        Require(row.Value == "shot {counter}" && row.MessageSeverity == Severity.Error && row.MessageText?.Contains("{window}", StringComparison.Ordinal) == true,
            $"invalid: kept '{row.Value}', message '{row.MessageText}'");
        Require(text.Box.Text == "{window} x", "the invalid entry did not stay in the box");
        w.UndoButton.Focus();
        var u = await w.UndoAsync();
        Require(u.Applied && row.Value == original && text.Box.Text == original && row.MessageText == null,
            $"undo of the typing: '{row.Value}', box '{text.Box.Text}', message '{row.MessageText}'");
        Require(w.FocusManager?.GetFocusedElement() == text.Box, "after the undo the text box does not have the focus");
        w.History.Clear();
        checks.Add($"text (lab, a value in memory): typing 's', 'sh', 'shot {{counter}}' while focused is one entry; Ctrl+Z inside the box is the box's; '{{window}} x' shows its error and keeps the valid value; undo restores '{original}' and focuses the box");
    }

    // ------------------------------------------------------------------ EnabledWhen and the section check (Output)

    private static async Task EnabledWhenAsync(AppHost host, MainWindow w, List<string> checks)
    {
        w.Navigate(OutputSettingsPage.Id);
        var page = Page(w, OutputSettingsPage.Id);
        var save = Row(w, OutputSettingsPage.Id, OutputSettingsPage.SaveToFolder);
        var copy = Row(w, OutputSettingsPage.Id, OutputSettingsPage.CopyToClipboard);
        var dependent = new RowView[]
        {
            Row(w, OutputSettingsPage.Id, OutputSettingsPage.SaveFolder),
            Row(w, OutputSettingsPage.Id, OutputSettingsPage.FileNamePattern),
            Row(w, OutputSettingsPage.Id, OutputSettingsPage.FolderTimeoutSeconds),
        };
        var spool = page.Rows[OutputSettingsPage.SpoolRowId];
        save.TypedEditor!.Drive(false);
        await save.Pending;
        await SettleAsync(w);
        foreach (var d in dependent)
            Require(!d.View.IsEnabled && Math.Abs(d.View.Opacity - 0.45) < 0.01, $"{d.Row.Id}: enabled {d.View.IsEnabled}, opacity {d.View.Opacity} with saving off");
        Require(spool.View.IsEnabled && copy.View.IsEnabled && page.SectionMessage("folder") == null, "saving off disabled a row it should not, or warned with the clipboard on");
        copy.TypedEditor!.Drive(false);
        await copy.Pending;
        await SettleAsync(w);
        Require(page.SectionMessage("folder")?.Contains("not kept anywhere", StringComparison.Ordinal) == true, $"both off: section message '{page.SectionMessage("folder")}'");
        copy.TypedEditor!.Drive(true);
        await copy.Pending;
        save.TypedEditor!.Drive(true);
        await save.Pending;
        await SettleAsync(w);
        foreach (var d in dependent) Require(d.View.IsEnabled && d.View.Opacity == 1, $"{d.Row.Id} still disabled with saving on");
        Require(page.SectionMessage("folder") == null, "the warning stayed");
        Require(host.Settings.Output.SaveToFolder && host.Settings.Output.CopyToClipboard, "the switches did not come back");
        w.History.Clear();
        checks.Add("EnabledWhen: Folder, File name and Give up after are at 45 % and take no input while Save to a folder is off (the clipboard and spool rows are not), and back when on; both off warns under the Folder card that a capture is not kept anywhere");
    }

    // ------------------------------------------------------------------ annotate: its current form in settings.json

    private static async Task AnnotateJsonAsync(AppHost host, MainWindow w, List<string> checks)
    {
        w.Navigate(CaptureSettingsPage.Id);
        var row = Row(w, CaptureSettingsPage.Id, CaptureSettingsPage.Annotate);
        var cards = (ChoiceCards<AnnotateMode>)row.Editor;
        var original = row.Value;
        Require(cards.Choices.Count == 3 && cards.Choices.All(c => !string.IsNullOrEmpty(c.Description)) && row.Editor.BelowText, "the annotate row is not three choice cards with descriptions");
        row.TypedEditor!.Drive(AnnotateMode.OnScreen);
        await row.Pending;
        await PersistedAsync(host);
        var json = await File.ReadAllTextAsync(host.SettingsStore.Path);
        Require(json.Contains("\"annotate\": \"OnScreen\"", StringComparison.Ordinal) && !json.Contains("openEditorAfterCapture", StringComparison.Ordinal), "settings.json does not hold the annotate mode in its new form");
        row.TypedEditor!.Drive(original);
        await row.Pending;
        w.History.Clear();
        checks.Add("annotate: three choice cards with one-line descriptions; settings.json has \"annotate\": \"OnScreen\" and no openEditorAfterCapture");
    }

    // ------------------------------------------------------------------ gates (spec 3.3, 4.4)

    /// <summary>A harness gate on the folder timeout: it holds a change until released, or refuses, while armed.</summary>
    private sealed class LabGate : ISettingGate
    {
        private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? Mode { get; set; }

        public bool Applies(AppSettings before, AppSettings after) => Mode != null && before.Output.FolderTimeoutSeconds != after.Output.FolderTimeoutSeconds;

        public async ValueTask<CommitResult> TryApplyAsync(AppSettings before, AppSettings after)
        {
            if (Mode == "hold") await _release.Task;
            if (Mode == "refuse") return CommitResult.Refused("Harness gate: refused");
            return CommitResult.Ok;
        }

        public void Hold() => _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _release.TrySetResult();
    }

    private static async Task GatesAsync(AppHost host, MainWindow w, LabGate gate, List<string> checks)
    {
        w.Navigate(OutputSettingsPage.Id);
        var timeout = Row(w, OutputSettingsPage.Id, OutputSettingsPage.FolderTimeoutSeconds);
        var slider = (SliderWithBox<int>)timeout.Editor;
        w.History.Clear();
        slider.Drive(30);
        await timeout.Pending;
        await Task.Delay(SettingsHistory.CoalesceWindow + TimeSpan.FromMilliseconds(100));
        try
        {
            // Pending: Undo, Redo and the row that started it are disabled until the gate answers.
            gate.Mode = "hold";
            gate.Hold();
            slider.Drive(77);
            await SettleAsync(w);
            Require(host.SettingsService.IsGatePending, "no gate pending");
            Require(!w.UndoButton.IsEnabled && !w.RedoButton.IsEnabled && !timeout.IsRowEnabled && !timeout.View.IsEnabled,
                $"while pending: undo {w.UndoButton.IsEnabled}, redo {w.RedoButton.IsEnabled}, row {timeout.View.IsEnabled}");
            Require(host.Settings.Output.FolderTimeoutSeconds == 30, "the held change is already committed");
            gate.Release();
            await WithTimeout(timeout.Pending, 5000, "the held change");
            await SettleAsync(w);
            Require(!host.SettingsService.IsGatePending && timeout.View.IsEnabled && w.UndoButton.IsEnabled && host.Settings.Output.FolderTimeoutSeconds == 77,
                $"after release: pending {host.SettingsService.IsGatePending}, row {timeout.View.IsEnabled}, value {host.Settings.Output.FolderTimeoutSeconds}");
            checks.Add("gate pending: IsGatePending set, Undo, Redo and the row disabled, nothing committed until the gate answered; then 77 applied and all enabled again");

            // A refused undo: the history stays where it was and the row shows why.
            gate.Mode = "refuse";
            int before = w.History.UndoCount;
            w.Navigate(GeneralSettingsPage.Id);
            var refused = await w.UndoAsync();
            Require(!refused.Applied && refused.Error == "Harness gate: refused" && w.History.UndoCount == before && host.Settings.Output.FolderTimeoutSeconds == 77,
                $"refused undo: applied {refused.Applied}, error '{refused.Error}', {w.History.UndoCount} entries, value {host.Settings.Output.FolderTimeoutSeconds}");
            Require(w.CurrentScreen?.Id == OutputSettingsPage.Id && timeout.MessageText == "Harness gate: refused" && slider.Box.Text == "77",
                $"after the refusal: screen {w.CurrentScreen?.Id}, message '{timeout.MessageText}', box '{slider.Box.Text}'");
            checks.Add("refused undo: the history did not move, the row's screen was shown and the reason is under the row");

            // An undo through a gate that lets it pass.
            gate.Mode = "pass";
            var passed = await w.UndoAsync();
            Require(passed.Applied && host.Settings.Output.FolderTimeoutSeconds == 30, $"undo through the gate: {passed.Applied}, value {host.Settings.Output.FolderTimeoutSeconds}");
            var redo = await w.RedoAsync();
            Require(redo.Applied && host.Settings.Output.FolderTimeoutSeconds == 77, $"redo through the gate: {host.Settings.Output.FolderTimeoutSeconds}");
            checks.Add("undo and redo through a gate: 77 -> 30 -> 77, each through the gate");
        }
        finally
        {
            gate.Mode = null;
            gate.Release();
        }
        Click(timeout.ResetButton);
        await timeout.Pending;
        w.History.Clear();
    }

    // ------------------------------------------------------------------ the shortcut field and the hotkey gate (spec 3.3, 6)

    private static async Task HotkeyAsync(AppHost host, MainWindow w, List<string> checks)
    {
        w.Navigate(CaptureSettingsPage.Id);
        await SettleAsync(w);
        var page = Page(w, CaptureSettingsPage.Id);
        var row = Row(w, CaptureSettingsPage.Id, CaptureSettingsPage.Hotkey);
        var field = (HotkeyField)row.Editor;
        var hk = host.CaptureHotkey;
        void RequireNoPause(string when) =>
            Require(hk.Suspensions == 0 && !hk.IsSuspended && !field.HoldsPause && !field.IsRecordingKeys, $"{when}: {hk.Suspensions} pauses, released {hk.IsSuspended}, field holds one {field.HoldsPause}, recording {field.IsRecordingKeys}");
        Require(host.HotkeyStatus == null && row.Value == HotkeyChord.Default && field.Text == "Ctrl+PrtScn", $"start: status {host.HotkeyStatus?.Describe()}, value {row.Value}, field '{field.Text}'");
        Require(row.MessageText?.StartsWith("Not registered: test runs", StringComparison.Ordinal) == true && !field.ClearButton.IsEnabled, $"start: message '{row.MessageText}', Clear enabled {field.ClearButton.IsEnabled}");
        w.History.Clear();

        // ---- recording: the prompt, live modifiers, a refused key
        Click(field.RecordButton);
        Require(field.IsRecordingKeys && field.Text == HotkeyField.PromptText && field.RecordButton.Content as string == HotkeyField.ListeningText && field.Field.Classes.Contains("recording"),
            $"Record: recording {field.IsRecordingKeys}, field '{field.Text}', button '{field.RecordButton.Content}'");
        Require(w.FocusManager?.GetFocusedElement() == field.Field && hk.Suspensions == 1 && field.HoldsPause, $"Record: focus {w.FocusManager?.GetFocusedElement()?.GetType().Name}, pauses {hk.Suspensions}");
        field.HandleKey(Key.LeftCtrl, KeyModifiers.None, isDown: true);
        Require(field.Text == "Ctrl", $"held Ctrl shows '{field.Text}'");
        field.HandleKey(Key.LeftShift, KeyModifiers.Control, isDown: true);
        Require(field.Text == "Ctrl+Shift", $"held Ctrl+Shift shows '{field.Text}'");
        field.HandleKey(Key.LeftShift, KeyModifiers.Control | KeyModifiers.Shift, isDown: false);
        field.HandleKey(Key.LeftCtrl, KeyModifiers.Control, isDown: false);
        Require(field.Text == HotkeyField.PromptText, $"all released shows '{field.Text}'");
        var rejected = field.HandleKey(Key.A, KeyModifiers.None, isDown: true);
        Require(rejected.Status == HotkeyRecordStatus.Rejected && row.MessageSeverity == Severity.Error && row.MessageText?.Contains("Add Ctrl", StringComparison.Ordinal) == true && field.IsRecordingKeys,
            $"A alone: {rejected.Status}, message '{row.MessageText}', recording {field.IsRecordingKeys}");

        // ---- a probe chord, registered live through the gate, persisted, in the tray
        var captured = field.HandleKey(Key.F23, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift, isDown: true);
        await WithTimeout(field.Pending, 5000, "the probe chord");
        Require(captured.Status == HotkeyRecordStatus.Captured && captured.Chord == Probe, $"probe: {captured.Status} {captured.Chord}");
        Require(host.HotkeyStatus is { Success: true } hs && hs.Chord == Probe && host.Settings.Capture.Hotkey == Probe && row.MessageText == null && field.Text == "Ctrl+Alt+Shift+F23",
            $"probe not registered live: {host.HotkeyStatus?.Describe()}, settings {host.Settings.Capture.Hotkey}, message '{row.MessageText}', field '{field.Text}'");
        RequireNoPause("after the probe");
        Require((await PersistedAsync(host)).Capture.Hotkey == Probe, "probe chord not persisted");
        Require(host.TrayToolTip.StartsWith("Shotgun (Ctrl+Alt+Shift+F23)", StringComparison.Ordinal), $"tray tooltip '{host.TrayToolTip}'");
        Require(w.History.UndoCount == 1 && field.ClearButton.IsEnabled, $"{w.History.UndoCount} undo entries after the probe");
        checks.Add($"shortcut field: Record shows '{HotkeyField.PromptText}' and '{HotkeyField.ListeningText}', the hotkey paused; held modifiers live (Ctrl, Ctrl+Shift); 'A' alone refused under the row while recording goes on; {Probe} registered live through the gate, persisted, in the tray tooltip, the pause ended");

        // ---- a conflict: another registration owns F22; the reason is under the row and the old chord stays registered
        var other = host.Hotkeys.Register(AppHost.ProbeHotkeyId, Taken);
        Require(other.Success, "could not take the conflict chord: " + other.Describe());
        field.StartRecording();
        Require(hk.IsSuspended && host.HotkeyStatus is { Success: true }, $"recording did not release {Probe}");
        var conflict = field.HandleKey(Key.F22, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift, isDown: true);
        await WithTimeout(field.Pending, 5000, "the conflicting chord");
        Require(conflict.Status == HotkeyRecordStatus.Captured, $"F22: {conflict.Status}");
        Require(row.MessageSeverity == Severity.Error && row.MessageText?.Contains("already used by another application", StringComparison.Ordinal) == true && row.MessageText.Contains($"{Probe} still works", StringComparison.Ordinal),
            $"conflict message '{row.MessageText}'");
        Require(host.Settings.Capture.Hotkey == Probe && host.HotkeyStatus is { Success: true } again && again.Chord == Probe && field.Text == "Ctrl+Alt+Shift+F23" && w.History.UndoCount == 1,
            $"after the conflict: settings {host.Settings.Capture.Hotkey}, registered {host.HotkeyStatus?.Describe()}, field '{field.Text}', {w.History.UndoCount} entries");
        RequireNoPause("after the conflict");
        host.Hotkeys.Unregister(AppHost.ProbeHotkeyId);
        checks.Add($"conflict: {Taken} owned elsewhere is refused through the gate with '{row.MessageText}'; {Probe} stays registered and in the field, nothing recorded for undo, the pause ended");

        // ---- cancelling: Esc, a click elsewhere (focus loss), another screen; each resumes the hotkey
        field.StartRecording();
        var esc = field.HandleKey(Key.Escape, KeyModifiers.None, isDown: true);
        Require(esc.Status == HotkeyRecordStatus.Cancelled && host.Settings.Capture.Hotkey == Probe && host.HotkeyStatus is { Success: true, Chord: var c1 } && c1 == Probe, $"Esc: {esc.Status}, {host.HotkeyStatus?.Describe()}");
        RequireNoPause("after Esc");
        field.StartRecording();
        Require(field.ClearButton.Focus(), "the Clear button did not take the focus");
        RequireNoPause("after a click elsewhere");
        field.StartRecording();
        w.Navigate(OutputSettingsPage.Id);
        RequireNoPause("after another screen");
        w.Navigate(CaptureSettingsPage.Id);
        Require(host.HotkeyStatus is { Success: true, Chord: var c2 } && c2 == Probe && field.Text == "Ctrl+Alt+Shift+F23", $"after the cancels: {host.HotkeyStatus?.Describe()}, field '{field.Text}'");
        checks.Add("cancel: Esc, the focus leaving the field and another screen each end the recording without a change, the hotkey registered again");

        // ---- while it records, the field takes Alt+digit and Ctrl+Z before the window (key events raised on the field)
        w.History.Clear();
        field.StartRecording();
        Require(!w.HandleShortcut(Key.D2, PhysicalKey.Digit2, KeyModifiers.Alt), "the window took Alt+2 while the field records");
        RaiseKey(field.Field, Key.D2, PhysicalKey.Digit2, KeyModifiers.Alt);
        await WithTimeout(field.Pending, 5000, "Alt+2");
        var altTwo = new HotkeyChord(HotkeyModifiers.Alt, 0x32);
        Require(w.CurrentScreen?.Id == CaptureSettingsPage.Id && host.Settings.Capture.Hotkey == altTwo, $"Alt+2 while recording: screen '{w.CurrentScreen?.Id}', setting {host.Settings.Capture.Hotkey}");
        // Not a probe chord: an automated run accepts it without taking it from Windows.
        Require(host.HotkeyStatus == null && w.History.UndoCount == 1, $"Alt+2 was registered in a test run: {host.HotkeyStatus?.Describe()}, {w.History.UndoCount} entries");
        // Out of the coalescing window, so that an undo by the window would show: it would leave one entry, not two.
        await Task.Delay(SettingsHistory.CoalesceWindow + TimeSpan.FromMilliseconds(100));
        field.StartRecording();
        Require(!w.HandleShortcut(Key.Z, PhysicalKey.Z, KeyModifiers.Control), "the window took Ctrl+Z while the field records");
        RaiseKey(field.Field, Key.Z, PhysicalKey.Z, KeyModifiers.Control);
        await WithTimeout(field.Pending, 5000, "Ctrl+Z");
        var ctrlZ = new HotkeyChord(HotkeyModifiers.Control, 0x5A);
        Require(host.Settings.Capture.Hotkey == ctrlZ && w.History.UndoCount == 2 && w.History.RedoCount == 0, $"Ctrl+Z while recording: setting {host.Settings.Capture.Hotkey}, {w.History.UndoCount} undo / {w.History.RedoCount} redo entries (an undo by the window would have left 1)");
        RaiseKey(field.Field, Key.Z, PhysicalKey.Z, KeyModifiers.Control, down: false);
        RequireNoPause("after Alt+2 and Ctrl+Z");
        checks.Add("while recording the field takes Alt+2 and Ctrl+Z through the window's tunnel handler (no screen change, no undo): they become the chord, accepted without a registration in a test run");

        // ---- undo and redo through the gate re-register the probe chords
        field.Drive(Probe);
        await WithTimeout(row.Pending, 5000, "back to the probe");
        await Task.Delay(SettingsHistory.CoalesceWindow + TimeSpan.FromMilliseconds(100));
        w.History.Clear();
        field.Drive(Probe2);
        await WithTimeout(row.Pending, 5000, "the second probe");
        Require(host.HotkeyStatus is { Success: true, Chord: var c3 } && c3 == Probe2 && w.History.UndoCount == 1, $"second probe: {host.HotkeyStatus?.Describe()}, {w.History.UndoCount} entries");
        w.Navigate(GeneralSettingsPage.Id);
        var undo = await w.UndoAsync();
        Require(undo.Applied && host.Settings.Capture.Hotkey == Probe && host.HotkeyStatus is { Success: true, Chord: var c4 } && c4 == Probe, $"undo: {undo.Applied}, setting {host.Settings.Capture.Hotkey}, {host.HotkeyStatus?.Describe()}");
        Require(w.CurrentScreen?.Id == CaptureSettingsPage.Id && w.FocusManager?.GetFocusedElement() == field.Field, $"after the undo: screen '{w.CurrentScreen?.Id}', focus {w.FocusManager?.GetFocusedElement()?.GetType().Name}");
        var redo = await w.RedoAsync();
        Require(redo.Applied && host.HotkeyStatus is { Success: true, Chord: var c5 } && c5 == Probe2 && field.Text == "Ctrl+Alt+Shift+F21", $"redo: {host.HotkeyStatus?.Describe()}, field '{field.Text}'");

        // ---- an undo the gate refuses: the old chord is taken now; the history stays and the row says why
        var thief = host.Hotkeys.Register(AppHost.ProbeHotkeyId, Probe);
        Require(thief.Success, "could not take the first probe: " + thief.Describe());
        int entries = w.History.UndoCount;
        var refused = await w.UndoAsync();
        Require(!refused.Applied && refused.Error?.Contains("already used by another application", StringComparison.Ordinal) == true && w.History.UndoCount == entries,
            $"refused undo: applied {refused.Applied}, error '{refused.Error}', {w.History.UndoCount} entries (was {entries})");
        Require(host.Settings.Capture.Hotkey == Probe2 && host.HotkeyStatus is { Success: true, Chord: var c6 } && c6 == Probe2 && row.MessageText == refused.Error && w.CurrentScreen?.Id == CaptureSettingsPage.Id,
            $"after the refused undo: setting {host.Settings.Capture.Hotkey}, {host.HotkeyStatus?.Describe()}, message '{row.MessageText}'");
        host.Hotkeys.Unregister(AppHost.ProbeHotkeyId);
        var undo2 = await w.UndoAsync();
        Require(undo2.Applied && host.HotkeyStatus is { Success: true, Chord: var c7 } && c7 == Probe, $"undo once the chord is free: {host.HotkeyStatus?.Describe()}");
        checks.Add($"undo and redo of the shortcut through the gate: {Probe2} -> {Probe} -> {Probe2}, each registered, the field focused; an undo refused because {Probe} was taken: the history stayed, '{refused.Error}' under the row, {Probe2} kept; once free, the undo passed");

        // ---- a registration that fails: taken while the field records, so it cannot come back; attention, then the retry
        w.History.Clear();
        field.StartRecording();
        var thief2 = host.Hotkeys.Register(AppHost.ProbeHotkeyId, Probe);
        Require(thief2.Success, "could not take the probe while it was paused: " + thief2.Describe());
        field.HandleKey(Key.Escape, KeyModifiers.None, isDown: true);
        await SettleAsync(w);
        Require(host.HotkeyStatus is { Success: false, IsConflict: true } failed && failed.Chord == Probe, $"the lost registration: {host.HotkeyStatus?.Describe()}");
        Require(host.Attention.Get(CaptureSettingsPage.Id).Level == AttentionLevel.Error && w.IsRailDotShown(CaptureSettingsPage.Id) && page.DotShown("shortcut"),
            $"no red dot: hub {host.Attention.Get(CaptureSettingsPage.Id).Level}, rail {w.IsRailDotShown(CaptureSettingsPage.Id)}, section {page.DotShown("shortcut")}");
        Require(w.RailToolTip(CaptureSettingsPage.Id)?.Contains("could not be registered", StringComparison.Ordinal) == true, $"rail tooltip '{w.RailToolTip(CaptureSettingsPage.Id)}'");
        Require(row.MessageSeverity == Severity.Error && row.MessageText?.Contains("another application already uses it", StringComparison.Ordinal) == true, $"row message '{row.MessageText}'");
        string failedMessage = row.MessageText!;
        host.Hotkeys.Unregister(AppHost.ProbeHotkeyId);
        field.Drive(Probe); // the same chord again: a retry, no settings change
        await WithTimeout(row.Pending, 5000, "the retry");
        await SettleAsync(w);
        Require(host.HotkeyStatus is { Success: true, Chord: var c8 } && c8 == Probe && !w.IsRailDotShown(CaptureSettingsPage.Id) && !page.DotShown("shortcut") && row.MessageText == null && w.History.UndoCount == 0,
            $"after the retry: {host.HotkeyStatus?.Describe()}, rail dot {w.IsRailDotShown(CaptureSettingsPage.Id)}, message '{row.MessageText}', {w.History.UndoCount} entries");
        RequireNoPause("after the retry");
        checks.Add($"a lost registration (taken while the field recorded): red dot on the rail (tooltip with the reason) and on Shortcut, '{failedMessage}' under the row; recording the same chord again retries it and clears all of it");

        // ---- PrtScn arrives as key-up only; Clear goes back to the default (neither registered in a test run)
        field.StartRecording();
        var prt = field.HandleKey(Key.PrintScreen, KeyModifiers.Control, isDown: false);
        await WithTimeout(field.Pending, 5000, "Ctrl+PrtScn");
        Require(prt.Status == HotkeyRecordStatus.Captured && prt.Chord == HotkeyChord.Default && host.Settings.Capture.Hotkey == HotkeyChord.Default && host.HotkeyStatus == null,
            $"Ctrl+PrtScn key-up: {prt.Status} {prt.Chord}, setting {host.Settings.Capture.Hotkey}, {host.HotkeyStatus?.Describe()}");
        field.Drive(Probe2);
        await WithTimeout(row.Pending, 5000, "a probe before Clear");
        Require(field.ClearButton.IsEnabled && ToolTip.GetTip(field.ClearButton) as string == "Back to Ctrl+PrtScn", $"Clear: enabled {field.ClearButton.IsEnabled}, tip '{ToolTip.GetTip(field.ClearButton)}'");
        Click(field.ClearButton);
        await WithTimeout(field.Pending, 5000, "Clear");
        Require(host.Settings.Capture.Hotkey == HotkeyChord.Default && host.HotkeyStatus == null && field.Text == "Ctrl+PrtScn" && !field.ClearButton.IsEnabled && (await PersistedAsync(host)).Capture.Hotkey == HotkeyChord.Default,
            $"after Clear: setting {host.Settings.Capture.Hotkey}, {host.HotkeyStatus?.Describe()}, field '{field.Text}'");
        RequireNoPause("at the end");
        w.History.Clear();
        checks.Add("PrtScn on key-up records Ctrl+PrtScn; Clear goes back to Ctrl+PrtScn (disabled there); in a test run neither is registered, and the probe chord is released by the gate");
    }

    // ------------------------------------------------------------------ the folder field (spec 6)

    private static async Task FolderAsync(AppHost host, MainWindow w, List<string> checks)
    {
        w.Navigate(OutputSettingsPage.Id);
        var page = Page(w, OutputSettingsPage.Id);
        var row = Row(w, OutputSettingsPage.Id, OutputSettingsPage.SaveFolder);
        var field = (FolderField)row.Editor;
        var reach = (FolderReachability)row.Status!;
        await WithTimeout(reach.Checked, 8000, "the first folder check");
        Require(row.Value == null && field.Box.Text == "" && field.Box.PlaceholderText == "Default folder: " + host.DefaultSaveFolder && row.MessageText?.StartsWith("Default folder.", StringComparison.Ordinal) == true,
            $"default: value '{row.Value}', box '{field.Box.Text}', placeholder '{field.Box.PlaceholderText}', message '{row.MessageText}'");
        Require(field.BelowText && Math.Abs(field.View.Margin.Right - RowView.ResetColumnWidth) < 0.5, "the folder field is not under the row's text, ending at the control column");
        w.History.Clear();

        // Reachable.
        var folder = Path.Combine(host.Profile.IsolatedRoot!, "targets", "settings");
        Directory.CreateDirectory(folder);
        field.Drive(folder);
        await WithTimeout(field.Pending, 5000, "the folder commit");
        await WithTimeout(reach.Checked, 8000, "the folder check");
        Require(host.Settings.Output.SaveFolder == folder && host.SaveFolder == folder && reach.Status == FolderStatus.Reachable && row.MessageText == "Images are saved here." && (await PersistedAsync(host)).Output.SaveFolder == folder,
            $"reachable: setting '{host.Settings.Output.SaveFolder}', status {reach.Status}, message '{row.MessageText}'");

        // Entries that are not a usable full path stay in the box with their message; the setting keeps its value.
        foreach (var bad in new[] { @"relative\path", @"D:\shots\*", @"C:\a:b" })
        {
            field.Box.Text = bad;
            await field.CommitTextAsync();
            Require(host.Settings.Output.SaveFolder == folder && field.Box.Text == bad && row.MessageSeverity == Severity.Error && row.MessageText?.StartsWith("Enter a full path", StringComparison.Ordinal) == true,
                $"'{bad}': setting '{host.Settings.Output.SaveFolder}', box '{field.Box.Text}', message '{row.MessageText}'");
        }
        RaiseKey(field.Box, Key.Escape, PhysicalKey.Escape, KeyModifiers.None);
        Require(field.Box.Text == folder && row.MessageText == "Images are saved here.", $"Esc: box '{field.Box.Text}', message '{row.MessageText}'");

        // Will be created: what Browse does with the picked folder (the dialog itself needs a person).
        var missing = Path.Combine(folder, "new-sub");
        await field.ApplyPickedAsync(missing);
        await WithTimeout(reach.Checked, 8000, "the folder check");
        Require(host.Settings.Output.SaveFolder == missing && reach.Status == FolderStatus.WillBeCreated && row.MessageText?.Contains("created at the first save", StringComparison.Ordinal) == true,
            $"picked missing folder: setting '{host.Settings.Output.SaveFolder}', status {reach.Status}, message '{row.MessageText}'");

        // Unreachable: a drive letter this PC does not have (no network involved). Amber on the rail and on Folder.
        var drives = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        char letter = "QRSTUVWXYZJKLMNOP".First(ch => !drives.Contains(ch));
        var unreachable = $@"{letter}:\Screenshots";
        field.Drive(unreachable);
        await WithTimeout(field.Pending, 5000, "the unreachable commit");
        await WithTimeout(reach.Checked, 8000, "the unreachable check");
        await SettleAsync(w);
        Require(reach.Status == FolderStatus.Unreachable && row.MessageSeverity == Severity.Warning && row.MessageText?.StartsWith("Not reachable right now", StringComparison.Ordinal) == true,
            $"unreachable: status {reach.Status}, message '{row.MessageText}'");
        Require(host.Attention.Get("output#folder").Level == AttentionLevel.Warning && w.IsRailDotShown(OutputSettingsPage.Id) && page.DotShown("folder"),
            $"no amber dot: hub {host.Attention.Get("output#folder").Level}, rail {w.IsRailDotShown(OutputSettingsPage.Id)}, section {page.DotShown("folder")}");

        // The picker's start location: a local folder is used; a share is never touched (resolved without I/O).
        var local = await SaveFolderEntry.SafePickerStartAsync(folder);
        long t0 = Timing.Now;
        var unc = await SaveFolderEntry.SafePickerStartAsync(@"\\shotgun-test.invalid\share\x");
        double uncMs = Timing.Ms(t0, Timing.Now);
        Require(local == folder && unc == null && uncMs < 5, $"picker start: local '{local}', UNC '{unc}' in {uncMs:F2} ms");

        // Empty is the default folder; the undo history holds each change.
        Require(w.History.UndoCount >= 1, "no undo entry for the folder");
        field.Drive(null);
        await WithTimeout(field.Pending, 5000, "back to the default");
        await WithTimeout(reach.Checked, 8000, "the default folder check");
        await SettleAsync(w);
        Require(host.Settings.Output.SaveFolder == null && host.SaveFolder == host.DefaultSaveFolder && row.MessageText?.StartsWith("Default folder.", StringComparison.Ordinal) == true && !page.DotShown("folder") && !w.IsRailDotShown(OutputSettingsPage.Id),
            $"default: setting '{host.Settings.Output.SaveFolder}', message '{row.MessageText}', dot {page.DotShown("folder")}");
        w.History.Clear();
        checks.Add($"folder field: reachable ('Images are saved here.'), three unusable entries kept in the box with their message (setting unchanged), Esc restores; a picked missing folder 'will be created'; {letter}:\\Screenshots unreachable with an amber dot on the rail and on Folder; picker start local='{local}', UNC=null in {uncMs:F2} ms without I/O; empty -> the default folder, dots gone");
    }

    // ------------------------------------------------------------------ the file name field (spec 6)

    private static async Task PatternAsync(AppHost host, MainWindow w, List<string> checks)
    {
        w.Navigate(OutputSettingsPage.Id);
        var row = Row(w, OutputSettingsPage.Id, OutputSettingsPage.FileNamePattern);
        var field = (PatternField)row.Editor;
        string original = row.Value;
        w.History.Clear();
        Require(field.Box.Focus(), "the pattern box did not take the focus");

        const string valid = "{yyyy}-{MM}-{dd} shot {counter}";
        field.Drive(valid);
        await field.Pending;
        var expect = FileNamePattern.Render(valid, new FileNameValues(DateTimeOffset.Now, host.Settings.Output.NextCounter, 1)).Name + ".png";
        Require(field.PreviewText == expect && field.NoteText.Length == 0 && host.Settings.Output.FileNamePattern == valid && (await PersistedAsync(host)).Output.FileNamePattern == valid,
            $"preview '{field.PreviewText}', expected '{expect}', note '{field.NoteText}', setting '{host.Settings.Output.FileNamePattern}'");

        field.Drive("{window} title");
        await field.Pending;
        Require(row.MessageSeverity == Severity.Error && row.MessageText?.Contains("Unknown token {window}", StringComparison.Ordinal) == true && host.Settings.Output.FileNamePattern == valid && field.PreviewDimmed && field.Box.Text == "{window} title",
            $"unknown token: message '{row.MessageText}', setting '{host.Settings.Output.FileNamePattern}', dimmed {field.PreviewDimmed}");

        field.Drive("CON");
        await field.Pending;
        Require(field.PreviewText == "_CON.png" && field.NoteText.Contains("reserved device name", StringComparison.Ordinal) && row.MessageText == null, $"CON: preview '{field.PreviewText}', note '{field.NoteText}'");

        field.Drive(new string('x', 300));
        await field.Pending;
        Require(field.PreviewText.Length == FileNameSanitizer.DefaultMaxLength + 4 && field.NoteText.Contains("shortened", StringComparison.OrdinalIgnoreCase), $"long: {field.PreviewText.Length} chars, note '{field.NoteText}'");

        field.Drive("a:b?c");
        await field.Pending;
        Require(field.PreviewText == "a_b_c.png" && row.MessageText == null && !field.PreviewDimmed, $"bad chars: '{field.PreviewText}'");

        // Token chips insert at the caret (they never take the focus).
        field.Drive("shot -x");
        await field.Pending;
        field.Box.CaretIndex = 5;
        var chip = field.Chips.Children.OfType<Button>().First(b => b.Content as string == "{counter}");
        Require(!chip.Focusable && field.Chips.Children.Count == FileNamePattern.Tokens.Count, "chips: focusable, or not one per token");
        Click(chip);
        await field.Pending;
        Require(field.Box.Text == "shot {counter}-x" && host.Settings.Output.FileNamePattern == "shot {counter}-x", $"chip at the caret: '{field.Box.Text}'");
        field.Drive("shot ");
        await field.Pending;
        field.Box.CaretIndex = 5;
        Click(field.Chips.Children.OfType<Button>().First(b => b.Content as string == "{monitor}"));
        await field.Pending;
        Require(field.Box.Text == "shot {monitor}" && field.PreviewText == "shot 1.png", $"token chip: '{field.Box.Text}' -> '{field.PreviewText}'");

        // All of it while the focus stayed in the box: one undo entry, back to the pattern in use before.
        Require(w.History.UndoCount == 1, $"{w.History.UndoCount} undo entries for one stay in the box");
        w.UndoButton.Focus();
        var u = await w.UndoAsync();
        Require(u.Applied && host.Settings.Output.FileNamePattern == original && field.Box.Text == original && w.FocusManager?.GetFocusedElement() == field.Box,
            $"undo: '{host.Settings.Output.FileNamePattern}', box '{field.Box.Text}'");
        Require((await PersistedAsync(host)).Output.FileNamePattern == original, "the undone pattern was not saved");
        w.History.Clear();
        checks.Add($"file name field: live preview '{expect}', unknown token refused under the row (pattern kept, preview dimmed), CON -> _CON.png with a note, 300 chars capped, a:b?c -> a_b_c.png, chips {{counter}} and {{monitor}} inserted at the caret; one undo entry for the stay in the box, undone to '{original}'");
    }

    // ------------------------------------------------------------------ window-level keys

    private static async Task KeysAsync(MainWindow w, List<string> checks)
    {
        var stroke = Row(w, EditorSettingsPage.Id, EditorSettingsPage.DefaultStroke);
        w.Navigate(StatusScreen.Id);
        await SettleAsync(w);
        w.History.Clear();
        var start = stroke.Value;
        stroke.TypedEditor!.Drive(StrokeSize.Large);
        await stroke.Pending;
        stroke.TypedEditor!.Drive(StrokeSize.Small);
        await stroke.Pending;
        Require(w.History.UndoCount == 1, $"two quick changes of one setting made {w.History.UndoCount} entries (they coalesce within 1 s)");
        w.Navigate(StatusScreen.Id);
        w.Rail.Focus();
        Require(w.HandleShortcut(Key.Z, PhysicalKey.Z, KeyModifiers.Control), "Ctrl+Z not handled");
        await WithTimeout(WaitForAsync(() => stroke.Value == start), 3000, "Ctrl+Z");
        Require(w.CurrentScreen?.Id == EditorSettingsPage.Id, $"after Ctrl+Z the screen is '{w.CurrentScreen?.Id}'");
        var focused = w.FocusManager?.GetFocusedElement() as Visual;
        Require(focused != null && (focused == stroke.Editor.FocusTarget || focused.GetVisualAncestors().Contains(stroke.Editor.FocusTarget)), $"after Ctrl+Z the focus is on {focused?.GetType().Name}");
        Require(w.HandleShortcut(Key.Y, PhysicalKey.Y, KeyModifiers.Control), "Ctrl+Y not handled");
        await WithTimeout(WaitForAsync(() => stroke.Value == StrokeSize.Small), 3000, "Ctrl+Y");
        Require(w.HandleShortcut(Key.Z, PhysicalKey.Z, KeyModifiers.Control), "Ctrl+Z not handled");
        await WithTimeout(WaitForAsync(() => stroke.Value == start), 3000, "Ctrl+Z again");
        Require(w.HandleShortcut(Key.Z, PhysicalKey.Z, KeyModifiers.Control | KeyModifiers.Shift), "Ctrl+Shift+Z not handled");
        await WithTimeout(WaitForAsync(() => stroke.Value == StrokeSize.Small), 3000, "Ctrl+Shift+Z");
        Require(!w.HandleShortcut(Key.Escape, PhysicalKey.Escape, KeyModifiers.None) && w.IsVisible, "Esc did something at window level");
        stroke.TypedEditor!.Drive(start);
        await stroke.Pending;
        w.History.Clear();
        checks.Add("keys: two quick stroke changes coalesce into one entry; Ctrl+Z from another screen shows the Editor page and focuses the row's control; Ctrl+Y and Ctrl+Shift+Z redo; Esc does not close the window");
    }

    // ------------------------------------------------------------------ deep links (spec 2.4)

    private static async Task DeepLinksAsync(MainWindow w, List<string> checks)
    {
        w.Navigate(StatusScreen.Id);
        Require(w.OpenLink("general#general.launchAtSignIn"), "the deep link was not followed");
        await SettleAsync(w, 30);
        var page = Page(w, GeneralSettingsPage.Id);
        Require(w.CurrentScreen?.Id == GeneralSettingsPage.Id, $"deep link opened '{w.CurrentScreen?.Id}'");
        double flash = page.FlashOpacityOf("startup");
        Require(flash > 0.2, $"the card did not flash (opacity {flash:F2})");
        var row = Row(w, GeneralSettingsPage.Id, GeneralSettingsPage.LaunchAtSignIn);
        Require(w.FocusManager?.GetFocusedElement() == row.Editor.FocusTarget, "the deep link did not focus the switch");
        Require(page.IsPinned && page.Anchors.SelectedIndex == page.SectionIds.ToList().IndexOf("startup"), $"anchor {page.Anchors.SelectedIndex}, pinned {page.IsPinned}");
        await Task.Delay(TimeSpan.FromSeconds(PageView.FlashSeconds + 0.3));
        Require(page.FlashOpacityOf("startup") < 0.05, $"the flash did not fade ({page.FlashOpacityOf("startup"):F2})");

        // The capture shortcut: the field takes the focus (and does not start recording).
        w.Navigate(StatusScreen.Id);
        Require(w.OpenLink("capture#capture.hotkey"), "capture#capture.hotkey was not followed");
        await SettleAsync(w, 30);
        var capture = Page(w, CaptureSettingsPage.Id);
        var hotkey = (HotkeyField)Row(w, CaptureSettingsPage.Id, CaptureSettingsPage.Hotkey).Editor;
        Require(w.CurrentScreen?.Id == CaptureSettingsPage.Id && w.FocusManager?.GetFocusedElement() == hotkey.Field && capture.FlashOpacityOf("shortcut") > 0.2 && !hotkey.IsRecordingKeys,
            $"capture#capture.hotkey: screen '{w.CurrentScreen?.Id}', focus {w.FocusManager?.GetFocusedElement()?.GetType().Name}, flash {capture.FlashOpacityOf("shortcut"):F2}, recording {hotkey.IsRecordingKeys}");
        Require(w.OpenLink("output#spool") && w.CurrentScreen?.Id == OutputSettingsPage.Id, "output#spool (a row that is not a setting) was not followed");

        Require(!w.OpenLink("nope#x") && w.CurrentScreen?.Id == w.ScreenList[0].Id, $"an unknown screen opened '{w.CurrentScreen?.Id}'");
        Require(!w.OpenLink("general#general.nope") && w.CurrentScreen?.Id == w.ScreenList[0].Id, $"an unknown key opened '{w.CurrentScreen?.Id}'");
        Require(w.OpenLink("general#about") && w.CurrentScreen?.Id == GeneralSettingsPage.Id, "a section link was not followed");
        checks.Add($"deep links: general#general.launchAtSignIn shows General, flashes the Start-up card (opacity {flash:F2}, faded after {PageView.FlashSeconds} s), focuses the switch and pins its anchor; capture#capture.hotkey focuses the shortcut field (not recording) and flashes Shortcut; output#spool reaches the spool row; unknown screen or key opens the first screen (warning logged); general#about follows a section");
    }

    // ------------------------------------------------------------------ "On this page" (spec 2.4)

    private static async Task AnchorsAsync(MainWindow w, List<string> checks)
    {
        var page = Page(w, HarnessLabPage.Id);
        w.Navigate(HarnessLabPage.Id);
        await SettleAsync(w, 300);
        var sv = page.Scroller;
        Require(sv.Extent.Height > sv.Viewport.Height + 50, $"the lab page does not scroll (extent {sv.Extent.Height}, viewport {sv.Viewport.Height})");
        page.Unpin();
        sv.Offset = new Vector(0, 0);
        await SettleAsync(w);
        Require(page.Anchors.SelectedIndex == 0, $"at the top the highlight is {page.Anchors.SelectedIndex}");

        // A click on an entry: its card 20 px below the top, flashed, the highlight pinned.
        page.Anchors.SelectedIndex = 2;
        await SettleAsync(w, 30);
        var tops = page.SectionTops();
        double want = AnchorSelection.RevealOffset(tops[2], sv.Viewport.Height, sv.Extent.Height);
        Require(Math.Abs(sv.Offset.Y - want) < 1 && Math.Abs(tops[2] - sv.Offset.Y - AnchorSelection.RevealGap) < 1, $"entry 2: offset {sv.Offset.Y}, card at {tops[2]}");
        Require(page.IsPinned && page.FlashOpacityOf(page.SectionIds[2]) > 0.2 && page.Anchors.SelectedIndex == 2, "entry 2 not pinned or not flashed");
        sv.Offset = new Vector(0, 0); // not the user: the highlight stays pinned
        await SettleAsync(w);
        Require(page.Anchors.SelectedIndex == 2, $"a programmatic scroll moved the pinned highlight to {page.Anchors.SelectedIndex}");

        // The user scrolls (wheel, keys, scroll bar): the highlight tracks the position again.
        page.Unpin();
        await SettleAsync(w);
        Require(!page.IsPinned && page.Anchors.SelectedIndex == 0, $"after the user scrolled: pinned {page.IsPinned}, highlight {page.Anchors.SelectedIndex}");
        sv.Offset = new Vector(0, tops[1] - 50);
        await SettleAsync(w);
        Require(page.Anchors.SelectedIndex == 1, $"section 1 within 90 px of the top: highlight {page.Anchors.SelectedIndex}");
        sv.Offset = new Vector(0, sv.Extent.Height - sv.Viewport.Height);
        await SettleAsync(w);
        Require(page.Anchors.SelectedIndex == page.SectionIds.Count - 1, $"at the end the highlight is {page.Anchors.SelectedIndex}");
        sv.Offset = new Vector(0, 0);
        await SettleAsync(w);

        // Widths: 196 px, 132 below 1180, hidden below 900 (spec 2.1).
        page.ApplyWindowWidth(1200);
        Require(page.AnchorsVisible && page.AnchorsWidth == 196, $"1200: {page.AnchorsWidth}");
        page.ApplyWindowWidth(1000);
        Require(page.AnchorsVisible && page.AnchorsWidth == 132, $"1000: {page.AnchorsWidth}");
        page.ApplyWindowWidth(850);
        Require(!page.AnchorsVisible, "850: still shown");
        page.ApplyWindowWidth(w.ClientSize.Width);
        checks.Add($"anchors: click puts the card {AnchorSelection.RevealGap} px below the top, flashes it and pins the highlight (a programmatic scroll keeps it); after a user scroll it tracks: top -> 0, section 1 within {AnchorSelection.Lead} px -> 1, end -> last; column 196 / 132 / hidden at 1200 / 1000 / 850");
    }

    // ------------------------------------------------------------------ one Tab stop per list (spec 2.4)

    private static async Task TabStopsAsync(MainWindow w, List<string> checks)
    {
        var results = new List<string>();
        foreach (var id in new[] { CaptureSettingsPage.Id, OutputSettingsPage.Id, GeneralSettingsPage.Id, EditorSettingsPage.Id })
        {
            w.Navigate(id);
            await SettleAsync(w, 250);
            var page = Page(w, id);
            var lists = new List<(string Name, ListBox List)> { ("rail", w.Rail), ("on this page", page.Anchors) };
            lists.AddRange(page.GetVisualDescendants().OfType<ListBox>().Where(l => l != page.Anchors).Select(l => ($"{l.Classes.FirstOrDefault()} ({Avalonia.Automation.AutomationProperties.GetName(l)})", l)));
            var stops = new List<IInputElement>();
            var visited = new List<IInputElement>();
            IInputElement? cur = w.Rail.ContainerFromIndex(Math.Max(0, w.Rail.SelectedIndex)) as IInputElement;
            Require(cur != null, "no rail item");
            // Focus each stop, as Tab does (a list whose TabNavigation is Once re-enters on the element that last had
            // the focus), until the walk is back in the rail. FindNextElement also returns disabled controls, which Tab
            // cannot focus (FRICTION P11-4): only an element that takes the focus is a stop.
            for (int i = 0; i < 200 && cur != null; i++)
            {
                if (visited.Contains(cur) || (i > 0 && cur is Visual cv && cv.GetVisualAncestors().Contains(w.Rail))) break;
                visited.Add(cur);
                if ((cur as InputElement)?.Focus(NavigationMethod.Tab) == true) stops.Add(cur);
                // KeyboardNavigationHandler is internal in Avalonia 12 (FRICTION P10-4): the focus manager's own Tab search.
                cur = w.FocusManager?.FindNextElement(NavigationDirection.Next, new FindNextElementOptions { FocusedElement = cur as InputElement, SearchRoot = w });
            }
            foreach (var (name, list) in lists)
            {
                int n = stops.Count(s => s is Visual v && (v == list || v.GetVisualAncestors().Contains(list)));
                Require(n == 1, $"{id}: the {name} list has {n} Tab stops, expected 1 ({list.ItemCount} items); the Tab order: {string.Join(" > ", stops.Select(Describe))}");
                results.Add($"{id}/{name} 1 of {list.ItemCount}");
            }
            if (id == CaptureSettingsPage.Id)
            {
                var field = (HotkeyField)Row(w, id, CaptureSettingsPage.Hotkey).Editor;
                Require(stops.Contains(field.Field) && !stops.Contains(field.RecordButton) && stops.Contains(field.ClearButton) == field.ClearButton.IsEffectivelyEnabled,
                    $"capture: the shortcut field's Tab stops (field {stops.Contains(field.Field)}, Record {stops.Contains(field.RecordButton)}, Clear {stops.Contains(field.ClearButton)} enabled {field.ClearButton.IsEnabled} / {field.ClearButton.IsEffectivelyEnabled}, value {Row(w, id, CaptureSettingsPage.Hotkey).Value}): {string.Join(" > ", stops.Select(Describe))}");
                Require(!field.IsRecordingKeys, "a Tab stop started a recording");
                results.Add($"capture/the shortcut field{(field.ClearButton.IsEnabled ? " and Clear" : " (Clear disabled at the default)")}, Record is not a stop");
            }
            if (id == OutputSettingsPage.Id)
            {
                var pattern = (PatternField)Row(w, id, OutputSettingsPage.FileNamePattern).Editor;
                Require(!stops.Any(s => s is Visual v && v.GetVisualAncestors().Contains(pattern.Chips)), "a token chip is a Tab stop");
                results.Add("output/no chip is a stop");
            }
        }
        checks.Add($"one Tab stop per list (FocusManager.FindNextElement through the running window): {string.Join(", ", results)}");
    }

    private static string Describe(IInputElement e) => e switch
    {
        ListBoxItem i => $"item '{Avalonia.Automation.AutomationProperties.GetName(i)}' of {(i.FindAncestorOfType<ListBox>()?.Classes.FirstOrDefault() ?? "?")}",
        Control c => $"{c.GetType().Name} '{Avalonia.Automation.AutomationProperties.GetName(c)}'",
        _ => e.GetType().Name,
    };

    // ------------------------------------------------------------------ launch at sign-in

    private static async Task LaunchAtSignInAsync(AppHost host, MainWindow w, List<string> checks)
    {
        var runKeyBefore = RunKeyStartupRegistration.ReadValue();
        Require(host.StartupRegistration is ProfileStartupRegistration, $"an isolated run uses {host.StartupRegistration.GetType().Name}, not the profile fake");
        var fakeFile = ((ProfileStartupRegistration)host.StartupRegistration).File;
        RequireInsideProfile(host, fakeFile);
        var row = Row(w, GeneralSettingsPage.Id, GeneralSettingsPage.LaunchAtSignIn);
        w.Navigate(GeneralSettingsPage.Id);
        w.History.Clear();
        row.TypedEditor!.Drive(true);
        await WithTimeout(row.Pending, 5000, "launch at sign-in on");
        Require(File.Exists(fakeFile) && (await File.ReadAllTextAsync(fakeFile)).Trim() == "\"" + Environment.ProcessPath + "\"", "the fake Run value is not the quoted exe path");
        Require(row.Value && host.Settings.General.LaunchAtSignIn && (await PersistedAsync(host)).General.LaunchAtSignIn, "on: not applied");
        var undo = await w.UndoAsync();
        Require(undo.Applied && !File.Exists(fakeFile) && !row.Value && !host.Settings.General.LaunchAtSignIn, "undo did not remove the fake value");
        // A stale cache: the registration was turned on outside Shotgun. A refresh shows it and syncs the stored flag
        // without writing; turning the switch off then removes it.
        host.StartupRegistration.SetEnabled(true, Environment.ProcessPath!);
        var source = (LaunchAtSignInSource)row.Source;
        await source.RefreshAsync();
        await SettleAsync(w);
        Require(row.Value && host.Settings.General.LaunchAtSignIn && ((ToggleEditor)row.Editor).Switch.IsChecked == true, "the outside registration was not picked up");
        row.TypedEditor!.Drive(false);
        await WithTimeout(row.Pending, 5000, "launch at sign-in off");
        Require(!File.Exists(fakeFile) && !row.Value && !host.Settings.General.LaunchAtSignIn, "off did not remove the outside registration");
        // Registered for another copy of Shotgun: the row's status provider warns under the row and on the section's dot.
        host.StartupRegistration.SetEnabled(true, Path.Combine(host.Profile.IsolatedRoot!, "other-copy", "Shotgun.exe"));
        await source.RefreshAsync();
        await SettleAsync(w);
        var page = Page(w, GeneralSettingsPage.Id);
        Require(!row.Value && row.MessageSeverity == Severity.Warning && row.MessageText?.StartsWith("Registered for another copy", StringComparison.Ordinal) == true && page.DotShown("startup"),
            $"another copy: value {row.Value}, message '{row.MessageText}', dot {page.DotShown("startup")}");
        host.StartupRegistration.SetEnabled(false, Environment.ProcessPath!);
        await source.RefreshAsync();
        await SettleAsync(w);
        Require(row.MessageText == null && !page.DotShown("startup"), "the warning stayed after the registration went");
        Require(RunKeyStartupRegistration.ReadValue() == runKeyBefore, "THE REAL RUN KEY CHANGED");
        w.History.Clear();
        checks.Add($"launch at sign-in through the StartupGate and the profile fake: on writes the quoted exe path to {Path.GetFileName(fakeFile)}, undo removes it; a registration made outside is picked up by a refresh (flag synced, nothing written) and removed by off; one for another copy warns under the row and on the Start-up dot; the real Run key is {(runKeyBefore == null ? "without a Shotgun value" : "unchanged")}");
    }

    // ------------------------------------------------------------------ Status (spec 2.3) and the Output page's spool row

    private static async Task StatusAsync(AppHost host, MainWindow w, List<string> checks)
    {
        w.Navigate(StatusScreen.Id);
        var status = (StatusScreen)w.CurrentScreen!;
        await WithTimeout(status.FolderChecked, 8000, "the folder check");
        Require(status.HotkeyCard.Value == host.Settings.Capture.Hotkey.ToString() && status.HotkeyCard.Detail.StartsWith("Not registered: test runs", StringComparison.Ordinal),
            $"hotkey card {status.HotkeyCard}");
        Require(status.FolderCard.Value is "Reachable" or "Will be created" && status.FolderCard.Detail.Contains(host.SaveFolder, StringComparison.Ordinal), $"folder card {status.FolderCard}");
        Require(status.AppCard.Value == $"Shotgun {new AppServices(host).Version}" && status.AppCard.Detail.Contains(host.CaptureBackend.Name, StringComparison.Ordinal), $"app card {status.AppCard}");
        Require(status.SpoolCard.Value == "0 waiting" && !status.RetryEnabled, $"spool card {status.SpoolCard}, retry {status.RetryEnabled}");

        var output = Page(w, OutputSettingsPage.Id);
        var spoolView = (InfoRowView)output.Rows[OutputSettingsPage.SpoolRowId];
        var spool = (SpoolStatusRow)spoolView.Control;
        Require(spool.PendingCount == 0 && !spool.RetryButton.IsEnabled && !spool.OpenButton.IsEnabled && spoolView.MessageText == null, "the spool row is not empty at the start");

        var fake = host.FakeTarget ?? throw new HarnessException("no fake target");
        host.Spool.Options = host.Spool.Options with { Backoff = [TimeSpan.FromMinutes(10)] };
        var target = Path.Combine(host.Profile.IsolatedRoot!, "targets", "status-test");
        var rounds = new List<string>();
        foreach (var via in new[] { "the Output page's Retry now", "the Status screen's Retry now" })
        {
            w.Navigate(StatusScreen.Id);
            fake.Mode = FakeTargetMode.Failing;
            var ticket = await host.Spool.EnqueueAsync(PngBytes(), target, "status-wait", ".png");
            var first = await WithTimeout(ticket.FirstAttempt, 5000, "the failing attempt");
            Require(first.Outcome == SpoolOutcome.Pending, "the failing target delivered");
            await Task.Delay(200);
            await SettleAsync(w);
            Require(status.SpoolCard.Value == "1 waiting" && status.SpoolCard.Detail.Contains("Last error", StringComparison.Ordinal) && status.RetryEnabled, $"pending: {status.SpoolCard}, retry {status.RetryEnabled}");
            Require(host.Attention.Get("output#spool").Level == AttentionLevel.Warning, "no attention for the waiting image");
            Require(spool.PendingCount == 1 && spool.RetryButton.IsEnabled && spool.OpenButton.IsEnabled && spoolView.MessageSeverity == Severity.Warning
                && spoolView.MessageText?.StartsWith("1 image is waiting to be moved to " + target, StringComparison.Ordinal) == true && spoolView.MessageText.Contains("Next try at", StringComparison.Ordinal),
                $"spool row: {spool.PendingCount} pending, retry {spool.RetryButton.IsEnabled}, message '{spoolView.MessageText}'");
            Require(w.IsRailDotShown(OutputSettingsPage.Id) && output.DotShown("folder") && w.RailToolTip(OutputSettingsPage.Id)?.Contains("waiting", StringComparison.Ordinal) == true,
                $"no amber dot for the waiting image: rail {w.IsRailDotShown(OutputSettingsPage.Id)} ('{w.RailToolTip(OutputSettingsPage.Id)}'), section {output.DotShown("folder")}");
            fake.Mode = FakeTargetMode.Ok;
            if (via.StartsWith("the Output", StringComparison.Ordinal))
            {
                w.Navigate(OutputSettingsPage.Id);
                var results = await WithTimeout(spool.RetryNowAsync(), 10000, "Retry now on the Output page");
                Require(results.Count == 1 && results[0].Outcome == SpoolOutcome.Delivered, "the Output page's Retry now did not deliver");
                w.Navigate(StatusScreen.Id);
            }
            else
            {
                await WithTimeout(status.RetryNowAsync(), 10000, "Retry now on the Status screen");
            }
            await Task.Delay(200);
            await SettleAsync(w);
            Require(status.SpoolCard.Value == "0 waiting" && !status.RetryEnabled && host.Attention.Get("output#spool").IsNone, $"after retry: {status.SpoolCard}");
            Require(spool.PendingCount == 0 && !spool.RetryButton.IsEnabled && spoolView.MessageText == null && !output.DotShown("folder") && !w.IsRailDotShown(OutputSettingsPage.Id), "the spool row or its dots stayed after the retry");
            rounds.Add(via);
        }

        // Only while visible: a spool event while another screen is shown refreshes nothing.
        w.Navigate(GeneralSettingsPage.Id);
        int refreshes = status.Refreshes;
        var ok = await host.Spool.EnqueueAsync(PngBytes(), target, "status-ok", ".png");
        await WithTimeout(ok.FirstAttempt, 5000, "a delivering attempt");
        await Task.Delay(200);
        Require(status.Refreshes == refreshes && !status.IsActive, $"the hidden Status screen refreshed ({status.Refreshes - refreshes} times)");
        w.Navigate(StatusScreen.Id);
        Require(status.Refreshes > refreshes && status.IsActive, "the Status screen did not refresh when shown again");
        checks.Add($"Status: shortcut '{status.HotkeyCard.Value}' ({status.HotkeyCard.Detail}), folder '{status.FolderCard.Value}', app '{status.AppCard.Value}'; twice a failing move -> 1 waiting on the Status card and the Output page's spool row (warning under the row, Open spool folder and Retry now enabled, amber dots on the rail and on Folder), delivered by {string.Join(" and by ", rounds)}, all back to 0; no refresh while hidden, one when shown again");
    }

    private static byte[] PngBytes()
    {
        using var px = Core.Imaging.TestPattern.Create(new Core.Geometry.PxRect(0, 0, 64, 48));
        return Rendering.PngEncoder.EncodeBytes(px, Rendering.PngEncoder.DefaultOptions);
    }

    // ------------------------------------------------------------------ attention (spec 2.5)

    private static async Task AttentionAsync(AppHost host, MainWindow w, List<string> checks)
    {
        var page = Page(w, GeneralSettingsPage.Id);
        Require(!w.IsRailDotShown(GeneralSettingsPage.Id) && !page.DotShown("startup"), "a dot shows without attention");
        host.Attention.Set("general#startup", Shell.Attention.Error("Harness: something is broken"));
        await SettleAsync(w);
        Require(w.IsRailDotShown(GeneralSettingsPage.Id) && page.DotShown("startup"), "no dot for an error on General / Start-up");
        Require(w.RailToolTip(GeneralSettingsPage.Id)?.Contains("Harness: something is broken", StringComparison.Ordinal) == true, $"rail tooltip '{w.RailToolTip(GeneralSettingsPage.Id)}'");
        Require(!w.IsRailDotShown(EditorSettingsPage.Id), "the Editor rail item shows General's dot");
        host.Attention.Set("general#startup", Shell.Attention.None);
        await SettleAsync(w);
        Require(!w.IsRailDotShown(GeneralSettingsPage.Id) && !page.DotShown("startup"), "the dot stayed after the attention cleared");
        checks.Add("attention: a hub entry for general#startup shows the rail dot (tooltip with the reason) and the 'On this page' dot, nowhere else; clearing it hides both");
    }

    // ------------------------------------------------------------------ screenshots (rendered from our own window)

    private static async Task ScreenshotsAsync(AppHost host, MainWindow w, string shots, List<string> checks)
    {
        var app = Application.Current!;
        var written = new List<string>();
        foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            string tag = variant == ThemeVariant.Dark ? "dark" : "light";
            app.RequestedThemeVariant = variant;
            await SettleAsync(w, 200);
            foreach (var screen in w.ScreenList)
            {
                w.Navigate(screen.Id);
                if (w.ViewOf(screen.Id) is PageView pv)
                {
                    pv.Unpin();
                    pv.Scroller.Offset = default;
                }
                await SettleAsync(w, 450);
                written.Add(Save(w, Path.Combine(shots, $"{screen.Id}_{tag}.png")));
            }

            // The keyboard focus ring on a control at the edge of the scroll area: drawn whole, over the edge.
            w.Navigate(GeneralSettingsPage.Id);
            var theme = Row(w, GeneralSettingsPage.Id, GeneralSettingsPage.Theme);
            var cards = (ChoiceCards<ThemePreference>)theme.Editor;
            cards.ItemFor(cards.Choices[0].Value).Focus(NavigationMethod.Tab);
            await SettleAsync(w, 300);
            var bitmap = SampleSheetWindow.Snapshot(w, w.RenderScaling);
            var item = cards.ItemFor(cards.Choices[0].Value);
            var p = item.TranslatePoint(new Point(-3, item.Bounds.Height / 2), w) ?? default;
            var px = PixelAt(bitmap, (int)(p.X * w.RenderScaling), (int)(p.Y * w.RenderScaling));
            var accent = App.Theme.For(variant).Accent;
            Require(Math.Abs(px.R - accent.R) < 40 && Math.Abs(px.G - accent.G) < 40 && Math.Abs(px.B - accent.B) < 40, $"{tag}: the focus ring pixel left of the focused card is {Palette.Hex(px)}, expected near {Palette.Hex(accent)}");
            string ring = Path.GetFullPath(Path.Combine(shots, $"focus_ring_{tag}.png"));
            bitmap.Save(ring, PngBitmapEncoderOptions.Default);
            bitmap.Dispose();
            written.Add(ring);

            // The rail and anchors with a dot, and the lab page scrolled.
            App.Host.Attention.Set("general#startup", Shell.Attention.Warning("Harness: needs attention"));
            await SettleAsync(w, 200);
            written.Add(Save(w, Path.Combine(shots, $"attention_{tag}.png")));
            App.Host.Attention.Set("general#startup", Shell.Attention.None);
            w.Navigate(HarnessLabPage.Id);
            Page(w, HarnessLabPage.Id).Scroller.Offset = new Vector(0, 120);
            await SettleAsync(w, 450);
            written.Add(Save(w, Path.Combine(shots, $"lab_scrolled_{tag}.png")));

            // The shortcut field while it records, with Ctrl and Shift held.
            w.Navigate(CaptureSettingsPage.Id);
            var hotkey = (HotkeyField)Row(w, CaptureSettingsPage.Id, CaptureSettingsPage.Hotkey).Editor;
            hotkey.StartRecording();
            hotkey.HandleKey(Key.LeftCtrl, KeyModifiers.None, isDown: true);
            hotkey.HandleKey(Key.LeftShift, KeyModifiers.Control, isDown: true);
            await SettleAsync(w, 300);
            written.Add(Save(w, Path.Combine(shots, $"capture_recording_{tag}.png")));
            hotkey.HandleKey(Key.Escape, KeyModifiers.None, isDown: true);
            // A four-key chord: the field keeps to the control column (Record and Clear go to a second line if needed).
            hotkey.Drive(Probe);
            await WithTimeout(hotkey.Pending, 5000, "the long chord");
            await SettleAsync(w, 300);
            Require(hotkey.Bounds.Width <= 300.5, $"the shortcut field is {hotkey.Bounds.Width:F0} px wide, past the 300 px control column");
            written.Add(Save(w, Path.Combine(shots, $"capture_long_chord_{tag}.png")));
            hotkey.Drive(HotkeyChord.Default);
            await WithTimeout(hotkey.Pending, 5000, "back to the default chord");
            w.History.Clear();

            // Output with long values and every state at once: a long unreachable folder, a long file name pattern, an
            // image waiting; then with saving off (the disabled rows).
            written.AddRange(await OutputStatesAsync(host, w, shots, tag));
        }
        checks.Add($"screenshots ({written.Count}) rendered from the window itself, both themes; focus ring pixel at the scroll area's edge is the accent");
        foreach (var f in written) Log.Info("screenshot " + f);
    }

    private static async Task<List<string>> OutputStatesAsync(AppHost host, MainWindow w, string shots, string tag)
    {
        var written = new List<string>();
        w.Navigate(OutputSettingsPage.Id);
        var page = Page(w, OutputSettingsPage.Id);
        var folderRow = Row(w, OutputSettingsPage.Id, OutputSettingsPage.SaveFolder);
        var folder = (FolderField)folderRow.Editor;
        var pattern = (PatternField)Row(w, OutputSettingsPage.Id, OutputSettingsPage.FileNamePattern).Editor;
        var save = Row(w, OutputSettingsPage.Id, OutputSettingsPage.SaveToFolder);
        var drives = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        char letter = "QRSTUVWXYZJKLMNOP".First(ch => !drives.Contains(ch));
        var longFolder = $@"{letter}:\Team captures\2026\November\Quarterly planning board, second floor meeting room\Screenshots for the review";
        folder.Drive(longFolder);
        await folder.Pending;
        await WithTimeout(((FolderReachability)folderRow.Status!).Checked, 8000, "the long folder's check");
        pattern.Drive("{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss} quarterly planning board, second monitor, capture number {counter} for the review");
        await pattern.Pending;
        var fake = host.FakeTarget!;
        fake.Mode = FakeTargetMode.Failing;
        var ticket = await host.Spool.EnqueueAsync(PngBytes(), Path.Combine(host.Profile.IsolatedRoot!, "targets", "shots"), "shot-wait", ".png");
        await WithTimeout(ticket.FirstAttempt, 5000, "the waiting image for the screenshot");
        await SettleAsync(w, 200);
        page.Unpin();
        page.Scroller.Offset = default;
        await SettleAsync(w, 450);
        written.Add(Save(w, Path.Combine(shots, $"output_states_{tag}.png")));
        page.Reveal("folder", focus: false, flash: false);
        page.Scroller.Offset = new Vector(0, page.Scroller.Extent.Height - page.Scroller.Viewport.Height);
        await SettleAsync(w, 450);
        written.Add(Save(w, Path.Combine(shots, $"output_states_bottom_{tag}.png")));
        save.TypedEditor!.Drive(false);
        await save.Pending;
        page.Scroller.Offset = default;
        await SettleAsync(w, 450);
        written.Add(Save(w, Path.Combine(shots, $"output_saving_off_{tag}.png")));

        // Back as it was.
        save.TypedEditor!.Drive(true);
        await save.Pending;
        fake.Mode = FakeTargetMode.Ok;
        await host.Spool.RetryNowAsync();
        folder.Drive(null);
        await folder.Pending;
        pattern.Drive(FileNamePattern.Default);
        await pattern.Pending;
        await WithTimeout(((FolderReachability)folderRow.Status!).Checked, 8000, "the default folder's check");
        await SettleAsync(w, 200);
        w.History.Clear();
        return written;
    }

    private static string Save(MainWindow w, string path)
    {
        var full = Path.GetFullPath(path);
        using var b = SampleSheetWindow.Snapshot(w, w.RenderScaling);
        b.Save(full, PngBitmapEncoderOptions.Default);
        return full;
    }

    private static unsafe Color PixelAt(Bitmap bitmap, int x, int y)
    {
        uint v = 0;
        bitmap.CopyPixels(new PixelRect(x, y, 1, 1), (nint)(&v), 4, 4);
        byte a = (byte)(v >> 24);
        if (a == 0) return Color.FromArgb(0, 0, 0, 0);
        return Color.FromRgb((byte)Math.Min(255, ((v >> 16) & 0xFF) * 255 / a), (byte)Math.Min(255, ((v >> 8) & 0xFF) * 255 / a), (byte)Math.Min(255, (v & 0xFF) * 255 / a));
    }

    // ------------------------------------------------------------------ state.json, closing mid-recording, reopening (spec 3.5)

    private static async Task StateAndReopenAsync(AppHost host, MainWindow w, List<string> checks)
    {
        // A window closed while its shortcut field records must not leave the hotkey paused.
        w.Navigate(CaptureSettingsPage.Id);
        var field = (HotkeyField)Row(w, CaptureSettingsPage.Id, CaptureSettingsPage.Hotkey).Editor;
        field.Drive(Probe);
        await WithTimeout(field.Pending, 5000, "the probe before closing");
        field.StartRecording();
        Require(host.CaptureHotkey.IsSuspended && host.CaptureHotkey.Suspensions == 1, "the recording did not pause the hotkey");
        var size = w.NormalSize;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Closed += (_, _) => closed.TrySetResult();
        w.Close();
        await WithTimeout(closed.Task, 5000, "the window to close");
        Require(w.ScreenList.Count == 0 && w.History.UndoCount == 0 && w.Context.WindowClosed.IsCancellationRequested, "closing did not dispose the screens, drop the history and cancel WindowClosed");
        Require(host.OpenMainWindow == null, "the host still holds the closed window");
        Require(host.CaptureHotkey.Suspensions == 0 && !host.CaptureHotkey.IsSuspended && host.HotkeyStatus is { Success: true, Chord: var c } && c == Probe,
            $"closed while recording: {host.CaptureHotkey.Suspensions} pauses, released {host.CaptureHotkey.IsSuspended}, {host.HotkeyStatus?.Describe()}");
        var state = new MainWindowStateStore(host.Profile.StateFile, Core.IO.PhysicalFileSystem.Instance).Load();
        RequireInsideProfile(host, host.Profile.StateFile);
        Require(state.LastScreen == CaptureSettingsPage.Id && Math.Abs(state.Width - size.Width) < 1 && Math.Abs(state.Height - size.Height) < 1, $"state.json: {state}");
        var w2 = await OpenAsync(host);
        try
        {
            Require(w2.CurrentScreen?.Id == CaptureSettingsPage.Id, $"reopened on '{w2.CurrentScreen?.Id}', not the last screen");
            Require(Math.Abs(w2.Width - size.Width) < 1, $"reopened {w2.Width} wide, not {size.Width}");
        }
        finally
        {
            w2.Close();
        }
        // A harness writer goes through the same gate: back to the default, which a test run does not register.
        var back = await host.SettingsService.UpdateAsync(s => s with { Capture = s.Capture with { Hotkey = HotkeyChord.Default } }, "harness: hotkey back to the default", ChangeOrigin.Harness);
        Require(back.Applied && host.HotkeyStatus == null, $"back to the default: {back.Applied}, {host.HotkeyStatus?.Describe()}");
        checks.Add($"close while the shortcut field records: the pause ends and {Probe} is registered again; screens disposed, history dropped, WindowClosed cancelled; state.json (in the profile) has '{state.LastScreen}' and {state.Width:F0} x {state.Height:F0}; reopening shows Capture at that size; a harness write of the shortcut goes through the gate");
    }

    // ------------------------------------------------------------------ every way of opening Settings

    /// <summary>
    /// The tray menu's Settings item (through the native menu's own click path), a second launch (the single-instance
    /// signal of this profile's scope, as a second process sends it) and the "Shortcut unavailable" toast's Open
    /// Settings button (its own click handler) each open the main window; while it is open each brings the same window
    /// forward, and the toast's deep link takes it to the shortcut row. No synthetic input: every call is the app's own.
    /// </summary>
    private static async Task EntryPointsAsync(AppHost host, List<string> checks)
    {
        Require(host.OpenMainWindow == null && host.Screens.FactoryCalls > 0, "Settings is still open before the entry-point checks");
        var lastScreen = new MainWindowStateStore(host.Profile.StateFile, Core.IO.PhysicalFileSystem.Instance).Load().LastScreen;
        var shown = new List<MainWindow>();
        void OnShown(MainWindow mw) => shown.Add(mw);
        host.SettingsShown += OnShown;
        var results = new List<string>();
        try
        {
            // ---- the tray menu's Settings item: opens the window on the last screen; again while open: the same window
            var tray = (INativeMenuItemExporterEventsImplBridge)host.TraySettingsItem;
            tray.RaiseClicked();
            var w = host.OpenMainWindow ?? throw new HarnessException("the tray's Settings item opened no window");
            await FirstFrameAsync(w);
            await SettleAsync(w);
            Require(shown.Count == 1 && ReferenceEquals(shown[0], w) && w.CurrentScreen?.Id == lastScreen, $"tray: {shown.Count} opens, screen '{w.CurrentScreen?.Id}', last screen '{lastScreen}'");
            w.Navigate(GeneralSettingsPage.Id);
            tray.RaiseClicked();
            Require(shown.Count == 2 && ReferenceEquals(shown[1], w) && ReferenceEquals(host.OpenMainWindow, w) && w.CurrentScreen?.Id == GeneralSettingsPage.Id,
                $"tray while open: {shown.Count} calls, same window {ReferenceEquals(host.OpenMainWindow, w)}, screen '{w.CurrentScreen?.Id}'");
            results.Add($"tray Settings opens the window on '{lastScreen}' (state.json) and, while open, brings the same one forward");

            // ---- the toast while the window is open: the same window goes to the shortcut row
            await ClickShortcutToastAsync(host);
            await SettleAsync(w, 30);
            Require(shown.Count == 3 && ReferenceEquals(host.OpenMainWindow, w), $"toast while open: {shown.Count} calls, same window {ReferenceEquals(host.OpenMainWindow, w)}");
            RequireAtShortcutRow(w, "toast while open");
            results.Add($"the toast's Open Settings while the window is open: same window, '{CaptureSettingsPage.ShortcutLink}' (focus on the shortcut field, card flashed)");
            await CloseSettingsAsync(w);

            // ---- a second launch: the single-instance signal of this profile's scope (what a second process sends)
            var scope = SingleInstance.ScopeFor(host.Profile.IsolatedRoot);
            w = await SecondLaunchAsync(host, scope);
            Require(w.CurrentScreen?.Id == CaptureSettingsPage.Id, $"second launch opened '{w.CurrentScreen?.Id}', not the last screen ({CaptureSettingsPage.Id})");
            w.Navigate(OutputSettingsPage.Id);
            var again = await SecondLaunchAsync(host, scope);
            Require(ReferenceEquals(again, w) && w.CurrentScreen?.Id == OutputSettingsPage.Id, $"second launch while open: same window {ReferenceEquals(again, w)}, screen '{w.CurrentScreen?.Id}'");
            results.Add("a second launch opens the window on the last screen and, while open, brings the same one forward (screen kept)");
            await CloseSettingsAsync(w);

            // ---- the toast with the window closed: opens it at the shortcut row
            await ClickShortcutToastAsync(host);
            w = host.OpenMainWindow ?? throw new HarnessException("the toast's Open Settings opened no window");
            await FirstFrameAsync(w);
            await SettleAsync(w, 30);
            RequireAtShortcutRow(w, "toast");
            results.Add($"the toast's Open Settings with the window closed opens it at '{CaptureSettingsPage.ShortcutLink}'");
            await CloseSettingsAsync(w);
        }
        finally
        {
            host.SettingsShown -= OnShown;
        }
        Require(host.OpenMainWindow == null, "a window is left open after the entry-point checks");
        checks.Add("entry points: " + string.Join("; ", results));
    }

    /// <summary>Shows "Shortcut unavailable" through the host's own path and clicks its Open Settings button.</summary>
    private static async Task ClickShortcutToastAsync(AppHost host)
    {
        var presented = new TaskCompletionSource<ToastContent>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPresented(ToastContent c)
        {
            if (c.Title == "Shortcut unavailable") presented.TrySetResult(c);
        }
        host.Toasts.Presented += OnPresented;
        try
        {
            // An automated run never registers the real shortcut, so the failure is given (a conflict on a probe chord).
            host.ShowShortcutUnavailable(new HotkeyRegistration(Taken, false, HotkeyRegistration.ErrorHotkeyAlreadyRegistered));
            await WithTimeout(presented.Task, 5000, "the Shortcut unavailable toast");
            var button = host.Toasts.Window.ActionButtons.SingleOrDefault(b => b.Content as string == "Open Settings")
                ?? throw new HarnessException("the Shortcut unavailable toast has no Open Settings button");
            Click(button);
            Require(host.Toasts.Window.Current == null, "the toast stayed on screen after its action");
        }
        finally
        {
            host.Toasts.Presented -= OnPresented;
        }
    }

    /// <summary>Signals this profile's running instance as a second launch does, and waits for Settings.</summary>
    private static async Task<MainWindow> SecondLaunchAsync(AppHost host, string scope)
    {
        var opened = new TaskCompletionSource<MainWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnShown(MainWindow mw) => opened.TrySetResult(mw);
        host.SettingsShown += OnShown;
        try
        {
            Require(SingleInstance.SignalRunningInstance(scope), "no running instance listens on this profile's scope");
            var w = await WithTimeout(opened.Task, 5000, "Settings opened by the second launch's signal");
            await FirstFrameAsync(w);
            await SettleAsync(w);
            Require(ReferenceEquals(host.OpenMainWindow, w), "the second launch's window is not the open one");
            return w;
        }
        finally
        {
            host.SettingsShown -= OnShown;
        }
    }

    private static void RequireAtShortcutRow(MainWindow w, string what)
    {
        var page = Page(w, CaptureSettingsPage.Id);
        var field = (HotkeyField)Row(w, CaptureSettingsPage.Id, CaptureSettingsPage.Hotkey).Editor;
        Require(w.CurrentScreen?.Id == CaptureSettingsPage.Id && w.FocusManager?.GetFocusedElement() == field.Field && page.FlashOpacityOf("shortcut") > 0.2 && !field.IsRecordingKeys,
            $"{what}: screen '{w.CurrentScreen?.Id}', focus {w.FocusManager?.GetFocusedElement()?.GetType().Name}, flash {page.FlashOpacityOf("shortcut"):F2}, recording {field.IsRecordingKeys}");
    }

    // ------------------------------------------------------------------ the generic walk of one row

    /// <summary>
    /// Values to walk for a row (its choices, the ends of its range and a middle value, both bools, texts, folders and
    /// probe chords by key), each set through the row's control and checked live and in settings.json, then undone and
    /// redone; the row ends on its value from before.
    /// </summary>
    private sealed class WalkerFor<T>(SettingRowView<T> row) : IWalkableRow
    {
        public string Key => row.Descriptor.Key.Path;

        public async Task<int> WalkAsync(AppHost host, MainWindow w)
        {
            var editor = row.TypedEditor ?? throw new HarnessException($"{Key}: no typed editor to drive");
            var d = row.Descriptor;
            var original = row.Value;
            var values = Candidates(d, original, host).Distinct().ToList();
            bool inFile = row.Source is not LabTextSource;
            int n = 0;
            foreach (var v in values)
            {
                var before = row.Value;
                if (EqualityComparer<T>.Default.Equals(before, v)) continue;
                w.History.Clear();
                editor.Drive(v);
                await WithTimeout(row.Pending, 5000, $"{Key} = {v}");
                Require(EqualityComparer<T>.Default.Equals(row.Value, v), $"{Key}: set {v} through the control, the source holds {row.Value} (message '{row.MessageText}')");
                if (inFile)
                {
                    var stored = d.Lens.Get(await PersistedAsync(host));
                    Require(EqualityComparer<T>.Default.Equals(stored, v), $"{Key}: settings.json holds {stored}, expected {v}");
                }
                Require(w.History.CanUndo, $"{Key}: nothing to undo after setting {v}");
                var u = await w.UndoAsync();
                Require(u.Applied && EqualityComparer<T>.Default.Equals(row.Value, before), $"{Key}: undo of {v} gave {row.Value}, expected {before} ({u.Error})");
                if (inFile) Require(EqualityComparer<T>.Default.Equals(d.Lens.Get(await PersistedAsync(host)), before), $"{Key}: undo not persisted");
                var re = await w.RedoAsync();
                Require(re.Applied && EqualityComparer<T>.Default.Equals(row.Value, v), $"{Key}: redo of {v} gave {row.Value} ({re.Error})");
                // Through the gate: a probe chord is registered; any other chord is accepted unregistered in a test run.
                if (v is HotkeyChord chord)
                {
                    Require(CaptureHotkey.IsHarnessProbe(chord) ? host.HotkeyStatus is { Success: true } st && st.Chord == chord : host.HotkeyStatus == null,
                        $"{Key}: after the redo of {chord} the registration is '{host.HotkeyStatus?.Describe()}'");
                }
                n++;
            }
            if (!EqualityComparer<T>.Default.Equals(row.Value, original))
            {
                editor.Drive(original);
                await WithTimeout(row.Pending, 5000, $"{Key} back to {original}");
            }
            Require(EqualityComparer<T>.Default.Equals(row.Value, original), $"{Key}: not back at {original}");
            w.History.Clear();
            return n;
        }

        private static IEnumerable<T> Candidates(SettingDescriptor<T> d, T original, AppHost host)
        {
            if (d.Choices != null) foreach (var c in d.Choices) yield return c.Value;
            if (typeof(T) == typeof(bool))
            {
                yield return (T)(object)!(bool)(object)original!;
                yield return original;
            }
            if (d.Range is { } r && typeof(T) == typeof(int))
            {
                yield return (T)(object)(int)r.Min;
                yield return (T)(object)(int)r.Max;
                yield return (T)(object)(int)((r.Min + r.Max) / 2);
            }
            switch (d.Key.Path)
            {
                case "editor.defaultColor":
                    foreach (var k in EditorPalette.Keys) yield return (T)(object)k;
                    break;
                case "output.fileNamePattern":
                case "lab.text":
                    yield return (T)(object)"walk {counter}";
                    break;
                case "output.saveFolder":
                    var folder = Path.Combine(host.Profile.IsolatedRoot!, "targets", "walk");
                    Directory.CreateDirectory(folder);
                    yield return (T)(object)folder;
                    yield return default!;
                    break;
                case "capture.hotkey":
                    yield return (T)(object)Probe;
                    yield return (T)(object)Probe2;
                    break;
            }
            yield return original;
        }
    }

    private static IWalkableRow? WalkerOf(RowView row) => row switch
    {
        SettingRowView<bool> b => new WalkerFor<bool>(b),
        SettingRowView<int> i => new WalkerFor<int>(i),
        SettingRowView<string> s => new WalkerFor<string>(s),
        SettingRowView<HotkeyChord> h => new WalkerFor<HotkeyChord>(h),
        SettingRowView<ThemePreference> t => new WalkerFor<ThemePreference>(t),
        SettingRowView<StrokeSize> st => new WalkerFor<StrokeSize>(st),
        SettingRowView<AnnotateMode> a => new WalkerFor<AnnotateMode>(a),
        _ => null,
    };
}
