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
using Shotgun.Core.Output.Spool;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;
using Shotgun.Platform.Windows;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// --selftest-settings-next (docs/SETTINGS.md 9): the new main window, driven through its own handlers in-process
/// (no synthetic input; window messages only to our own window), with an isolated profile. Checks: no screen factory
/// ran before the window opened; the window is cloaked until its first frame; the top bar's WM_NCHITTEST answers
/// (caption, client, minimise, maximise, close, the native resize borders) normal and maximised, and its frame styles;
/// for every generic row of every page, each value set through the row's control, checked live and in settings.json,
/// undone and redone; slider drags and typing as one undo entry each; the number box's snapping and clamping; validation
/// keeping the last valid value; a row disabled by EnabledWhen; reset to default; a gated change pending (Undo, Redo
/// and the row disabled), a refused undo, an undo through a gate; Ctrl+Z / Ctrl+Y at window level and not inside a text
/// box; Alt+digit; deep links (and unknown ones); the "On this page" anchors, pinning and tracking; one Tab stop per
/// list; launch at sign-in through the profile fake (the real Run key unchanged); the Status screen against the host's
/// state, refreshing only while visible; the attention dots; state.json and reopening on the last screen. With
/// --shots-dir it writes every screen in both themes, rendered from the window itself (synthetic content).
/// </summary>
internal static class SettingsNextSelfTest
{
    private const int HtClient = 1, HtCaption = 2, HtMinButton = 8, HtMaxButton = 9, HtLeft = 10, HtTop = 12, HtBottomRight = 17, HtClose = 20;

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
            Require(w.CurrentScreen?.Id == EditorSettingsPage.Id, $"a fresh profile opened '{w.CurrentScreen?.Id}', not the first screen");
            r["open_ms"] = Timing.Ms(w.OpenRequestedAt, w.FirstFramePresentedAt);
            checks.Add($"opened on the first screen ({string.Join(", ", w.ScreenList.Select(s => s.Id))}); cloaked until the first frame, then shown {Timing.Ms(w.OpenRequestedAt, w.FirstFramePresentedAt):F0} ms after the request; {screens} factory calls");
            Require(Math.Abs(w.Width - MainWindow.DefaultWidth) < 1 || w.Width < MainWindow.DefaultWidth, $"width {w.Width}");
            Require(w.MinWidth <= MainWindow.MinimumWidth && w.MinHeight <= MainWindow.MinimumHeight, $"min {w.MinWidth} x {w.MinHeight}");
            checks.Add($"size {w.Width:F0} x {w.Height:F0} DIP (default {MainWindow.DefaultWidth} x {MainWindow.DefaultHeight}, fitted to the work area), minimum {w.MinWidth:F0} x {w.MinHeight:F0}");

            await TitleBarAsync(w, checks);
            await AltDigitAsync(w, checks);
            await SchemaWalkAsync(host, w, checks);
            await LabEditorsAsync(host, w, checks);
            await GatesAsync(host, w, gate, checks);
            await KeysAsync(w, checks);
            await DeepLinksAsync(w, checks);
            await AnchorsAsync(w, checks);
            await TabStopsAsync(w, checks);
            await LaunchAtSignInAsync(host, w, checks);
            await StatusAsync(host, w, checks);
            await AttentionAsync(host, w, checks);
            if (shots != null) await ScreenshotsAsync(w, shots, checks);

            await WithTimeout(host.SettingsSaved, 5000, "settings write");
            var stored = host.SettingsStore.Load();
            Require(stored.Status == SettingsLoadStatus.Loaded && stored.Settings == host.Settings, "settings.json does not match the live settings");
            checks.Add("settings.json == live settings");

            await StateAndReopenAsync(host, w, checks);
            w = null;
            r["ok"] = true;
            exit = Program.ExitOk;
            Log.Info($"SETTINGS NEXT SELFTEST PASSED ({checks.Count} checks)");
        }
        catch (Exception ex)
        {
            r["ok"] = false;
            r["error"] = ex.ToString();
            Log.Error("SETTINGS NEXT SELFTEST FAILED", ex);
        }
        finally
        {
            gate.Release();
            app.RequestedThemeVariant = initialVariant;
            w?.Close();
        }
        r["checks"] = checks;
        foreach (var c in checks) Log.Info("check: " + c);
        r.WriteTo(host.Options.ChildResult ?? Path.Combine(host.Profile.IsolatedRoot ?? ".", "settings-next-result.json"));
        host.Quit(exit);
    }

    private static async Task<MainWindow> OpenAsync(AppHost host, string? link = null)
    {
        var w = host.ShowSettingsNext(link, activate: false, onMonitor: host.ResolveMonitorOption());
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (w.FirstFramePresentedAt != 0) shown.TrySetResult();
        w.FirstFramePresented += () => shown.TrySetResult();
        await WithTimeout(shown.Task, 10000, "the main window's first frame");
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
        Require(walked.Count >= 8, $"only {walked.Count} rows walked");
        checks.Add($"schema walk: every value of every generic row set through its control, checked live and in settings.json, undone and redone: {string.Join(", ", walked)}");
    }

    /// <summary>The walk of one row (implemented for each T by <see cref="WalkerFor{T}"/>).</summary>
    private interface IWalkableRow
    {
        string Key { get; }

        Task<int> WalkAsync(AppHost host, MainWindow w);
    }

    // ------------------------------------------------------------------ lab page: slider, box, text, EnabledWhen, reset

    private static async Task LabEditorsAsync(AppHost host, MainWindow w, List<string> checks)
    {
        w.Navigate(HarnessLabPage.Id);
        var timeout = Row(w, HarnessLabPage.Id, HarnessLabPage.Timeout);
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
        var undo = await w.UndoAsync();
        Require(undo.Applied && timeout.Value == start, $"undoing the drag gave {timeout.Value}, expected {start}");
        checks.Add($"slider drag {start} -> 20 -> 35 -> 50 is one undo entry; undo returns to {start}");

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
        checks.Add("reset to default: tooltip 'Reset to default (10 s)', resets and persists, then hidden (opacity 0, no input) with the layout unchanged");

        // Text: typing while the focus stays in the box is one entry; an invalid entry keeps the last valid value.
        var pattern = Row(w, HarnessLabPage.Id, HarnessLabPage.Pattern);
        var text = (TextEditor)pattern.Editor;
        string original = pattern.Value;
        w.History.Clear();
        Require(text.Box.Focus(), "the pattern box did not take the focus");
        foreach (var t in new[] { "s", "sh", "shot {counter}" })
        {
            text.Drive(t);
            await pattern.Pending;
        }
        Require(host.Settings.Output.FileNamePattern == "shot {counter}" && w.History.UndoCount == 1, $"typing: '{host.Settings.Output.FileNamePattern}', {w.History.UndoCount} entries");
        Require(!w.HandleShortcut(Key.Z, PhysicalKey.Z, KeyModifiers.Control), "Ctrl+Z inside a text box was taken by the window");
        text.Drive("{window} x");
        await pattern.Pending;
        Require(host.Settings.Output.FileNamePattern == "shot {counter}" && pattern.MessageSeverity == Severity.Error && pattern.MessageText?.Contains("{window}", StringComparison.Ordinal) == true,
            $"invalid: kept '{host.Settings.Output.FileNamePattern}', message '{pattern.MessageText}'");
        Require(text.Box.Text == "{window} x", "the invalid entry did not stay in the box");
        w.UndoButton.Focus();
        var u = await w.UndoAsync();
        Require(u.Applied && host.Settings.Output.FileNamePattern == original && text.Box.Text == original && pattern.MessageText == null,
            $"undo of the typing: '{host.Settings.Output.FileNamePattern}', box '{text.Box.Text}', message '{pattern.MessageText}'");
        Require(w.FocusManager?.GetFocusedElement() == text.Box, "after the undo the text box does not have the focus");
        checks.Add($"text: typing 's', 'sh', 'shot {{counter}}' while focused is one entry; Ctrl+Z inside the box is the box's; '{{window}} x' shows its error and keeps the valid value; undo restores '{original}' and focuses the box");

        // EnabledWhen: the pattern row is disabled (45 %, no input) while Save to a folder is off.
        var save = Row(w, HarnessLabPage.Id, HarnessLabPage.SaveToFolder);
        save.TypedEditor!.Drive(false);
        await save.Pending;
        await SettleAsync(w);
        Require(!pattern.View.IsEnabled && Math.Abs(pattern.View.Opacity - 0.45) < 0.01, $"pattern row enabled {pattern.View.IsEnabled}, opacity {pattern.View.Opacity} with saving off");
        save.TypedEditor!.Drive(true);
        await save.Pending;
        await SettleAsync(w);
        Require(pattern.View.IsEnabled && pattern.View.Opacity == 1, "pattern row still disabled with saving on");
        checks.Add("EnabledWhen: the file-name row is at 45 % and takes no input while Save to a folder is off, and back when on");
    }

    // ------------------------------------------------------------------ gates (spec 3.3, 4.4)

    /// <summary>A harness gate on the lab's number: it holds a change until released, or refuses, while armed.</summary>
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
        w.Navigate(HarnessLabPage.Id);
        var timeout = Row(w, HarnessLabPage.Id, HarnessLabPage.Timeout);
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
            Require(w.CurrentScreen?.Id == HarnessLabPage.Id && timeout.MessageText == "Harness gate: refused" && slider.Box.Text == "77",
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

    private static async Task WaitForAsync(Func<bool> condition)
    {
        while (!condition()) await Task.Delay(20);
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
        Require(!w.OpenLink("nope#x") && w.CurrentScreen?.Id == w.ScreenList[0].Id, $"an unknown screen opened '{w.CurrentScreen?.Id}'");
        Require(!w.OpenLink("general#general.nope") && w.CurrentScreen?.Id == w.ScreenList[0].Id, $"an unknown key opened '{w.CurrentScreen?.Id}'");
        Require(w.OpenLink("general#about") && w.CurrentScreen?.Id == GeneralSettingsPage.Id, "a section link was not followed");
        checks.Add($"deep links: general#general.launchAtSignIn shows General, flashes the Start-up card (opacity {flash:F2}, faded after {PageView.FlashSeconds} s), focuses the switch and pins its anchor; unknown screen or key opens the first screen (warning logged); general#about follows a section");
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
        foreach (var id in new[] { GeneralSettingsPage.Id, EditorSettingsPage.Id })
        {
            w.Navigate(id);
            await SettleAsync(w, 250);
            var page = Page(w, id);
            var lists = new List<(string Name, ListBox List)> { ("rail", w.Rail), ("on this page", page.Anchors) };
            lists.AddRange(page.GetVisualDescendants().OfType<ListBox>().Where(l => l != page.Anchors).Select(l => ($"{l.Classes.FirstOrDefault()} ({Avalonia.Automation.AutomationProperties.GetName(l)})", l)));
            var stops = new List<IInputElement>();
            IInputElement? cur = w.Rail.ContainerFromIndex(Math.Max(0, w.Rail.SelectedIndex)) as IInputElement;
            Require(cur != null, "no rail item");
            // Focus each stop, as Tab does (a list whose TabNavigation is Once re-enters on the element that last had
            // the focus), until the walk is back in the rail.
            for (int i = 0; i < 200 && cur != null; i++)
            {
                if (stops.Contains(cur) || (i > 0 && cur is Visual cv && cv.GetVisualAncestors().Contains(w.Rail))) break;
                stops.Add(cur);
                (cur as InputElement)?.Focus(NavigationMethod.Tab);
                // KeyboardNavigationHandler is internal in Avalonia 12 (FRICTION P10-4): the focus manager's own Tab search.
                cur = w.FocusManager?.FindNextElement(NavigationDirection.Next, new FindNextElementOptions { FocusedElement = cur as InputElement, SearchRoot = w });
            }
            foreach (var (name, list) in lists)
            {
                int n = stops.Count(s => s is Visual v && (v == list || v.GetVisualAncestors().Contains(list)));
                Require(n == 1, $"{id}: the {name} list has {n} Tab stops, expected 1 ({list.ItemCount} items); the Tab order: {string.Join(" > ", stops.Select(Describe))}");
                results.Add($"{id}/{name} 1 of {list.ItemCount}");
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

    // ------------------------------------------------------------------ Status (spec 2.3)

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

        var fake = host.FakeTarget ?? throw new HarnessException("no fake target");
        host.Spool.Options = host.Spool.Options with { Backoff = [TimeSpan.FromMinutes(10)] };
        fake.Mode = FakeTargetMode.Failing;
        var ticket = await host.Spool.EnqueueAsync(PngBytes(), Path.Combine(host.Profile.IsolatedRoot!, "targets", "status-test"), "status-wait", ".png");
        var first = await WithTimeout(ticket.FirstAttempt, 5000, "the failing attempt");
        Require(first.Outcome == SpoolOutcome.Pending, "the failing target delivered");
        await Task.Delay(200);
        Require(status.SpoolCard.Value == "1 waiting" && status.SpoolCard.Detail.Contains("Last error", StringComparison.Ordinal) && status.RetryEnabled, $"pending: {status.SpoolCard}, retry {status.RetryEnabled}");
        Require(host.Attention.Get("output#spool").Level == AttentionLevel.Warning, "no attention for the waiting image");
        fake.Mode = FakeTargetMode.Ok;
        await WithTimeout(status.RetryNowAsync(), 10000, "Retry now");
        await Task.Delay(200);
        Require(status.SpoolCard.Value == "0 waiting" && !status.RetryEnabled && host.Attention.Get("output#spool").IsNone, $"after retry: {status.SpoolCard}");

        // Only while visible: a spool event while another screen is shown refreshes nothing.
        w.Navigate(GeneralSettingsPage.Id);
        int refreshes = status.Refreshes;
        var ok = await host.Spool.EnqueueAsync(PngBytes(), Path.Combine(host.Profile.IsolatedRoot!, "targets", "status-test"), "status-ok", ".png");
        await WithTimeout(ok.FirstAttempt, 5000, "a delivering attempt");
        await Task.Delay(200);
        Require(status.Refreshes == refreshes && !status.IsActive, $"the hidden Status screen refreshed ({status.Refreshes - refreshes} times)");
        w.Navigate(StatusScreen.Id);
        Require(status.Refreshes > refreshes && status.IsActive, "the Status screen did not refresh when shown again");
        checks.Add($"Status: shortcut '{status.HotkeyCard.Value}' ({status.HotkeyCard.Detail}), folder '{status.FolderCard.Value}', app '{status.AppCard.Value}'; spool 0 -> 1 waiting with the last error and Retry now enabled (Output attention amber), Retry now -> 0; no refresh while hidden, one when shown again");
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

    private static async Task ScreenshotsAsync(MainWindow w, string shots, List<string> checks)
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
            var page = Page(w, GeneralSettingsPage.Id);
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

            // The rail and anchors with a dot, and the lab page (slider, box, text, cards, a disabled row).
            App.Host.Attention.Set("general#startup", Shell.Attention.Warning("Harness: needs attention"));
            await SettleAsync(w, 200);
            written.Add(Save(w, Path.Combine(shots, $"attention_{tag}.png")));
            App.Host.Attention.Set("general#startup", Shell.Attention.None);
            w.Navigate(HarnessLabPage.Id);
            Page(w, HarnessLabPage.Id).Scroller.Offset = new Vector(0, 120);
            await SettleAsync(w, 450);
            written.Add(Save(w, Path.Combine(shots, $"lab_scrolled_{tag}.png")));
        }
        checks.Add($"screenshots ({written.Count}) rendered from the window itself, both themes; focus ring pixel at the scroll area's edge is the accent");
        foreach (var f in written) Log.Info("screenshot " + f);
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

    // ------------------------------------------------------------------ state.json and reopening (spec 3.5)

    private static async Task StateAndReopenAsync(AppHost host, MainWindow w, List<string> checks)
    {
        w.Navigate(GeneralSettingsPage.Id);
        var size = w.NormalSize;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Closed += (_, _) => closed.TrySetResult();
        w.Close();
        await WithTimeout(closed.Task, 5000, "the window to close");
        Require(w.ScreenList.Count == 0 && w.History.UndoCount == 0 && w.Context.WindowClosed.IsCancellationRequested, "closing did not dispose the screens, drop the history and cancel WindowClosed");
        Require(host.OpenMainWindow == null, "the host still holds the closed window");
        var state = new MainWindowStateStore(host.Profile.StateFile, Core.IO.PhysicalFileSystem.Instance).Load();
        RequireInsideProfile(host, host.Profile.StateFile);
        Require(state.LastScreen == GeneralSettingsPage.Id && Math.Abs(state.Width - size.Width) < 1 && Math.Abs(state.Height - size.Height) < 1, $"state.json: {state}");
        var w2 = await OpenAsync(host);
        try
        {
            Require(w2.CurrentScreen?.Id == GeneralSettingsPage.Id, $"reopened on '{w2.CurrentScreen?.Id}', not the last screen");
            Require(Math.Abs(w2.Width - size.Width) < 1, $"reopened {w2.Width} wide, not {size.Width}");
        }
        finally
        {
            w2.Close();
        }
        checks.Add($"close: screens disposed, history dropped, WindowClosed cancelled; state.json (in the profile) has '{state.LastScreen}' and {state.Width:F0} x {state.Height:F0}; reopening shows General at that size");
    }

    // ------------------------------------------------------------------ the generic walk of one row

    /// <summary>
    /// Values to walk for a row (its choices, the ends of its range and a middle value, both bools, two texts), each
    /// set through the row's control and checked live and in settings.json, then undone and redone; the row ends on
    /// its value from before. Rows without a typed editor are skipped.
    /// </summary>
    private sealed class WalkerFor<T>(SettingRowView<T> row) : IWalkableRow
    {
        public string Key => row.Descriptor.Key.Path;

        public async Task<int> WalkAsync(AppHost host, MainWindow w)
        {
            var editor = row.TypedEditor ?? throw new HarnessException($"{Key}: no typed editor to drive");
            var d = row.Descriptor;
            var original = row.Value;
            var values = Candidates(d, original).Distinct().ToList();
            int n = 0;
            foreach (var v in values)
            {
                var before = row.Value;
                if (EqualityComparer<T>.Default.Equals(before, v)) continue;
                w.History.Clear();
                editor.Drive(v);
                await WithTimeout(row.Pending, 5000, $"{Key} = {v}");
                Require(EqualityComparer<T>.Default.Equals(row.Value, v), $"{Key}: set {v} through the control, the source holds {row.Value}");
                if (row.Source is SettingValueSource<T> || row.Source is LaunchAtSignInSource)
                {
                    var stored = d.Lens.Get(await PersistedAsync(host));
                    Require(EqualityComparer<T>.Default.Equals(stored, v), $"{Key}: settings.json holds {stored}, expected {v}");
                }
                Require(w.History.CanUndo, $"{Key}: nothing to undo after setting {v}");
                var u = await w.UndoAsync();
                Require(u.Applied && EqualityComparer<T>.Default.Equals(row.Value, before), $"{Key}: undo of {v} gave {row.Value}, expected {before}");
                Require(EqualityComparer<T>.Default.Equals(d.Lens.Get(await PersistedAsync(host)), before), $"{Key}: undo not persisted");
                var re = await w.RedoAsync();
                Require(re.Applied && EqualityComparer<T>.Default.Equals(row.Value, v), $"{Key}: redo of {v} gave {row.Value}");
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

        private static IEnumerable<T> Candidates(SettingDescriptor<T> d, T original)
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
            if (d.Hint == EditorHint.Text) yield return (T)(object)"walk {counter}";
            if (d.Hint == EditorHint.Custom && typeof(T) == typeof(string))
            {
                foreach (var k in EditorPalette.Keys) yield return (T)(object)k;
            }
            yield return original;
        }
    }

    private static IWalkableRow? WalkerOf(RowView row) => row switch
    {
        SettingRowView<bool> b => new WalkerFor<bool>(b),
        SettingRowView<int> i => new WalkerFor<int>(i),
        SettingRowView<string> s => new WalkerFor<string>(s),
        SettingRowView<ThemePreference> t => new WalkerFor<ThemePreference>(t),
        SettingRowView<StrokeSize> st => new WalkerFor<StrokeSize>(st),
        SettingRowView<AnnotateMode> a => new WalkerFor<AnnotateMode>(a),
        _ => null,
    };
}
