using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using Shotgun.App.Output;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Editor;

/// <summary>
/// Borderless editor (V1.md 1.4): DWM rounded corners + DWM shadow (BorderOnly decorations with the client area
/// extended over the frame), the session's canvas shown 1:1 in physical pixels (fitted, never resampled in the
/// output, if it exceeds 80 % of the monitor), centred on the selection's monitor, with the attached floating
/// toolbar. Keys: Enter = Done, Ctrl+C = Copy, Ctrl+S = Save, Esc = close (asks inline first when there are edits),
/// Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z = undo / redo, Ctrl+0 / Ctrl+1 = fit / 100 %, tool letters, 1 / 2 / 3 = stroke size.
///
/// The window and its toolbar are created once and re-used (creating an Avalonia window costs ~60 ms). Each open
/// is shown DWM-cloaked and uncloaked once its first frame has rendered, so a re-used window never flashes the
/// previous capture.
/// </summary>
internal sealed class EditorWindow : Window
{
    private readonly EditorView _view;
    private readonly EditorToolbar _toolbar;
    private readonly Border _toast;
    private readonly TextBlock _toastText;
    private readonly Border _banner;
    private readonly TextBlock _bannerHint;
    private Action? _proceedAfterDiscard;
    private readonly Func<(bool Copy, bool Save)> _outputs;
    private readonly Func<IReadOnlyList<MonitorInfo>> _monitors;
    private readonly EditorToolRegistry _tools;
    private readonly ITextMeasurer _text;
    private readonly Func<Color> _accent;
    private readonly Func<(string Color, StrokeSize Stroke)> _loadStyle;
    private readonly Action<string, StrokeSize> _saveStyle;
    private readonly List<Task> _pending = [];
    private DispatcherTimer? _toastTimer;
    private string _lastToolId;

    // Per-session state.
    private EditorSession? _session;
    private EditorController? _controller;
    private MonitorInfo? _monitor;
    private long _confirmTs;
    private PxRect _target;
    private bool _silent;
    private bool _allowClose;

    /// <param name="topmost">Harness processes only: they never activate windows (no focus stealing), and Windows
    /// does not let a non-activated window rise above the user's foreground window, so the editor would open behind it
    /// and screen read-back checks would see the other window. Set once here, never toggled.</param>
    /// <param name="outputs">What Done delivers with the current settings (the Done tooltip says so).</param>
    public EditorWindow(Func<IReadOnlyList<MonitorInfo>> monitors, EditorToolRegistry tools, ITextMeasurer text, Func<Color> accent,
        Func<(string, StrokeSize)> loadStyle, Action<string, StrokeSize> saveStyle, Func<(bool Copy, bool Save)> outputs, bool topmost = false)
    {
        ArgumentNullException.ThrowIfNull(tools);
        _monitors = monitors;
        _outputs = outputs;
        _bannerHint = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        _tools = tools;
        _text = text;
        _accent = accent;
        _loadStyle = loadStyle;
        _saveStyle = saveStyle;
        _lastToolId = tools.ById("rectangle")?.Id ?? tools.Tools[0].Id;
        Topmost = topmost;
        Title = "Shotgun editor";
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Icon = TrayIconRenderer.AppIcon;
        WindowDecorations = WindowDecorations.BorderOnly;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 0;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        // Never toggled between sessions: in Avalonia 12.1.6 changing ShowInTaskbar on a hidden window leaves the
        // re-shown window with no visible content.
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // The toolbar is owned by the editor; do not route our Close() through it (its Closing handler would re-enter the session close).
        ClosingBehavior = WindowClosingBehavior.OwnerWindowOnly;
        Win32Properties.SetWindowCornerPreference(this, Win32Properties.WindowCornerPreference.Round);

        _view = new EditorView { Accent = accent };
        _view.FirstFramePresented += OnViewFirstFrame;
        _view.ZoomChanged += _ => RefreshToolbar();
        _toastText = new TextBlock { Foreground = Brushes.White, FontSize = 12, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI") };
        _toast = new Border
        {
            Background = new ImmutableSolidColorBrush(Color.FromArgb(230, 32, 32, 32)),
            BorderBrush = new ImmutableSolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5),
            Margin = new Thickness(0, 0, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Opacity = 0,
            Child = _toastText,
            Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(160) }],
        };
        _banner = BuildBanner();
        Content = new Panel { Children = { _view, _toast, _banner } };

        _toolbar = new EditorToolbar(tools) { OwnerPosition = () => Position };
        _toolbar.CommandInvoked += cmd => _ = ExecuteAsync(cmd);
        _toolbar.ToolPicked += PickTool;
        _toolbar.ColorPicked += PickColor;
        _toolbar.StrokePicked += PickStroke;
        _toolbar.UndoRequested += () => WithController(c => c.Undo());
        _toolbar.RedoRequested += () => WithController(c => c.Redo());
        _toolbar.ZoomToggleRequested += ToggleZoom;
        _toolbar.KeyForwarded += e =>
        {
            if (!e.Handled && IsInteractive && HandleKey(e.Key, e.KeyModifiers)) e.Handled = true;
        };
        _toolbar.TextForwarded += e =>
        {
            if (!e.Handled && IsInteractive && e.Text is { } t && HandleTextInput(t)) e.Handled = true;
        };
        _toolbar.MoveRequested += p => Position = p;

        Hwnd = TryGetPlatformHandle()?.Handle ?? 0;
        ToolbarHwnd = _toolbar.TryGetPlatformHandle()?.Handle ?? 0;
        PositionChanged += (_, _) => PlaceToolbar();
        // A parked toolbar coming back onto a monitor with another DPI is rescaled after it was placed.
        _toolbar.SizeChanged += (_, _) => PlaceToolbar();
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        ApplyTheme();
    }

    public nint Hwnd { get; }

    public nint ToolbarHwnd { get; }

    public EditorToolbar Toolbar => _toolbar;

    public EditorView View => _view;

    public EditorSession? Session => _session;

    public EditorController? Controller => _controller;

    public bool IsSessionOpen => _session != null;

    /// <summary>The inline "discard your edits?" question is showing.</summary>
    public bool IsConfirmShown => _banner.IsVisible;

    /// <summary>The question showing was asked by a capture trigger (a second trigger or Discard starts that capture).</summary>
    public bool IsConfirmForCapture => _banner.IsVisible && _proceedAfterDiscard != null;

    /// <summary>A Copy / Save failed with an exception (logged here; the host shows an error toast).</summary>
    public event Action<EditorCommand, Exception>? CommandFailed;

    /// <summary>Real keyboard / pointer input applies (automated sessions ignore it: a user typing must not interfere with a test).</summary>
    private bool IsInteractive => _session is { Capture.Request.Automated: false };

    /// <summary>(confirm -> first frame rendered, confirm -> uncloaked and composed) in ms.</summary>
    public event Action<double, double>? FirstFramePresented;

    /// <summary>Raised when the session ends (once per <see cref="Open"/>), with how it ended.</summary>
    public event Action<EditorSession, EditorOutcome>? SessionEnded;

    /// <summary>Toolbar tool button (also the harness entry point).</summary>
    public void PickTool(IEditorTool tool) => WithController(c => c.SelectTool(tool));

    /// <summary>Toolbar swatch (also the harness entry point).</summary>
    public void PickColor(string key) => WithController(c => c.SetColor(key));

    /// <summary>Toolbar stroke size (also the harness entry point).</summary>
    public void PickStroke(StrokeSize size) => WithController(c => c.SetStroke(size));

    /// <summary>Toolbar zoom button: toggles fit and 100 %.</summary>
    public void ToggleZoomCommand() => ToggleZoom();

    private void WithController(Action<EditorController> action)
    {
        if (_controller == null) return;
        HideBanner();
        action(_controller);
        RefreshToolbar();
    }

    /// <summary>Starts an editor session and shows the window (cloaked until its first frame).</summary>
    /// <param name="activate">Take focus (interactive use). Automated runs pass false so tests never steal focus.</param>
    /// <param name="silent">Warm-up: never uncloaked, never activated, no events.</param>
    public void Open(EditorSession session, MonitorInfo monitor, long confirmTs, bool activate, bool silent = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(monitor);
        if (_session != null) EndSession(EditorOutcome.Closed);
        _session = session;
        _monitor = monitor;
        _confirmTs = confirmTs;
        _silent = silent;
        _toast.Opacity = 0;
        HideBanner();

        // What the editor shows is exactly the renderer's output (WYSIWYG, V1.md 1.4).
        long r0 = Timing.Now;
        int gc0 = GC.CollectionCount(0), gc2 = GC.CollectionCount(2);
        session.ShowState(session.Document);
        long ra = Timing.Now;
        var (color, stroke) = _loadStyle();
        var controller = new EditorController(session, _tools, _text, () => ToArgb(_accent()), color, stroke);
        controller.SelectTool(_tools.ById(_lastToolId) ?? _tools.Tools[0]);
        controller.StateChanged += RefreshToolbar;
        controller.StyleChanged += _saveStyle;
        _controller = controller;
        long rb = Timing.Now;
        _view.IgnoreRealInput = session.Capture.Request.Automated;
        _view.Attach(controller);
        long r1 = Timing.Now;

        // Client area = the image at 1:1, or fitted into 80 % of the monitor's work area (view scaled down, never up),
        // centred in the work area: the taskbar is not room the editor can use.
        var size = session.ImageSize;
        _target = EditorPlacement.FitInWorkArea(size, monitor.WorkArea.IsEmpty ? monitor.Bounds : monitor.WorkArea);
        Position = new PixelPoint(_target.X, _target.Y);
        Width = _target.Width / monitor.Scale;
        Height = _target.Height / monitor.Scale;

        ShowActivated = !silent && activate;
        Dwm.Cloak(Hwnd, true);
        Dwm.Cloak(ToolbarHwnd, true);
        // One-row toolbar where it fits the monitor's work area, else two rows (narrow laptops at 125 %+).
        if (_toolbar.FitTo(monitor.WorkArea.Width / monitor.Scale)) Log.Info($"editor toolbar: {(_toolbar.IsCompact ? "two rows" : "one row")} for {monitor.ShortName} ({monitor.WorkArea.Width / monitor.Scale:F0} DIP work area)");
        long o1 = Timing.Now;
        Show();
        long o2 = Timing.Now;
        AlignClientToTarget();
        ApplyTheme();
        Dwm.SetCornerPreference(Hwnd, CornerPreference.Round);
        long o3 = Timing.Now;
        // The toolbar is shown once and then parked between sessions (cloaked, off-screen) instead of hidden:
        // re-showing a hidden window costs ~5 ms on the confirm -> editor path (FRICTION P1-29, P2-18). Avalonia hides
        // (and un-owns) an owned window together with its owner, so the toolbar is owned at the Win32 level instead.
        if (!_toolbar.IsVisible)
        {
            _toolbar.Show();
            Dwm.SetOwner(ToolbarHwnd, Hwnd);
        }
        RefreshToolbar();
        PlaceToolbar();
        if (!silent)
        {
            Log.Info($"editor open: canvas {Timing.Ms(r0, ra):F1} + controller {Timing.Ms(ra, rb):F1} + view {Timing.Ms(rb, r1):F1} ms, setup {Timing.Ms(confirmTs, o1):F1} ms after confirm, Show {Timing.Ms(o1, o2):F1} ms, align {Timing.Ms(o2, o3):F1} ms, toolbar {Timing.Ms(o3, Timing.Now):F1} ms; tool {controller.ActiveTool.Id}; GCs during open: gen0 +{GC.CollectionCount(0) - gc0}, gen2 +{GC.CollectionCount(2) - gc2}");
        }
        if (!silent && activate)
        {
            Activate();
            Dwm.ForceForeground(Hwnd);
        }
        _view.Focus();
    }

    private static Argb ToArgb(Color c) => Argb.FromRgb(c.R, c.G, c.B);

    private void RefreshToolbar()
    {
        _toolbar.Refresh(_controller, _view.DevicePixelsPerImagePixel, _accent());
        var (copy, save) = _outputs();
        _toolbar.SetDoneOutputs(copy, save);
    }

    private void OnViewFirstFrame(long renderedTs)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_session == null) return;
            double rendered = Timing.Ms(_confirmTs, renderedTs);
            double visible = rendered;
            if (!_silent)
            {
                Dwm.Cloak(Hwnd, false);
                Dwm.Cloak(ToolbarHwnd, false);
                Dwm.Flush();
                visible = Timing.Ms(_confirmTs, Timing.Now);
                Log.Info($"editor presented: confirm -> rendered {rendered:F2} ms, on screen {visible:F2} ms; 1:1={_view.IsOneToOne}, view={_view.ViewRect}, client={Dwm.GetClientScreenRect(Hwnd)}");
                FirstFramePresented?.Invoke(rendered, visible);
            }
        }, DispatcherPriority.Send);
    }

    /// <summary>
    /// Avalonia keeps a 1 px DWM border around an extended BorderOnly window; move/resize the window so the CLIENT
    /// area is exactly the target rect (image 1:1, border outside the image).
    /// </summary>
    private void AlignClientToTarget()
    {
        if (Hwnd == 0) return;
        var client = Dwm.GetClientScreenRect(Hwnd);
        if (client == _target) return;
        var wr = Dwm.GetWindowRect(Hwnd);
        Dwm.SetBounds(Hwnd, new PxRect(
            wr.X + (_target.X - client.X), wr.Y + (_target.Y - client.Y),
            wr.Width + (_target.Width - client.Width), wr.Height + (_target.Height - client.Height)), topmost: false);
    }

    private void ApplyTheme()
    {
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        if (Hwnd != 0) Dwm.SetImmersiveDarkMode(Hwnd, dark);
        if (ToolbarHwnd != 0) Dwm.SetImmersiveDarkMode(ToolbarHwnd, dark);
        if (this.TryFindResource("EditorBackdrop", ActualThemeVariant, out var b) && b is IBrush brush)
        {
            _view.Backdrop = brush;
            Background = brush;
            _view.InvalidateVisual();
        }
    }

    private void PlaceToolbar()
    {
        if (_session == null || Hwnd == 0 || ToolbarHwnd == 0 || !_toolbar.IsVisible) return;
        var ed = Dwm.GetFrameBounds(Hwnd);
        var tbFrame = Dwm.GetFrameBounds(ToolbarHwnd);
        var tbWin = Dwm.GetWindowRect(ToolbarHwnd);
        var mon = MonitorLayout.Dominant(_monitors(), ed) ?? _monitor;
        if (mon == null) return;
        int gap = (int)Math.Round(8 * mon.Scale);
        int x = ed.X + (ed.Width - tbFrame.Width) / 2;
        int y = ed.Bottom + gap;
        if (y + tbFrame.Height > mon.WorkArea.Bottom) y = ed.Y - gap - tbFrame.Height; // above
        if (y < mon.WorkArea.Y) y = ed.Bottom - gap - tbFrame.Height;                   // inside, bottom
        x = Math.Clamp(x, mon.WorkArea.X + gap, Math.Max(mon.WorkArea.X + gap, mon.WorkArea.Right - gap - tbFrame.Width));
        int ox = tbFrame.X - tbWin.X, oy = tbFrame.Y - tbWin.Y;
        Dwm.SetBounds(ToolbarHwnd, new PxRect(x - ox, y - oy, tbWin.Width, tbWin.Height), topmost: false);
    }

    /// <summary>Cloaks the toolbar and moves it off every monitor (no input can reach it); it stays "shown".</summary>
    private void ParkToolbar()
    {
        if (ToolbarHwnd == 0 || !_toolbar.IsVisible)
        {
            _toolbar.Hide();
            return;
        }
        Dwm.Cloak(ToolbarHwnd, true);
        var wr = Dwm.GetWindowRect(ToolbarHwnd);
        Dwm.SetBounds(ToolbarHwnd, new PxRect(-32000, -32000, wr.Width, wr.Height), topmost: false);
    }

    // ---------------------------------------------------------------- commands

    /// <summary>
    /// Runs an editor command; also the harness entry point. Copy / Save return the delivery report with final results
    /// (a save waits for the move out of the spool, without blocking anything); Done and Close end the session (the
    /// pipeline then delivers for Done) and return null. Close asks first when there are edits.
    /// </summary>
    public async Task<OutputReport?> ExecuteAsync(EditorCommand command)
    {
        var session = _session;
        if (session == null) return null;
        HideBanner();
        switch (command)
        {
            case EditorCommand.Done:
                _controller?.EndInteraction();
                EndSession(EditorOutcome.Done);
                return null;
            case EditorCommand.Close:
                RequestClose();
                return null;
        }

        // The image is exported as committed: a half-typed text is committed first, a drag is cancelled.
        _controller?.EndInteraction();
        string id = command == EditorCommand.Copy ? OutputIds.Clipboard : OutputIds.Folder;
        OutputReport report;
        try
        {
            var task = session.DeliverAsync(OutputSelection.Only(id), CancellationToken.None);
            // Pending = until the image is encoded and handed over (for a save: safe in the local spool). The move to the
            // target that follows is not waited for by the pipeline: closing the editor never waits for a slow share.
            _pending.Add(task);
            OutputReport accepted;
            try
            {
                accepted = await task;
            }
            finally
            {
                _pending.Remove(task);
            }
            var final = new List<OutputResult>(accepted.Results.Count);
            foreach (var x in accepted.Results) final.Add(await x.FinalAsync());
            report = new OutputReport(final);
        }
        catch (Exception ex)
        {
            // The toolbar and the keys start commands fire-and-forget: a failure must be reported here, not lost.
            Log.Error($"editor {command} failed", ex);
            report = new OutputReport([OutputResult.Failed(id, ex.GetBaseException().Message)]);
            CommandFailed?.Invoke(command, ex);
        }
        var r = report.For(id);
        if (_session == session)
        {
            ShowToast(command == EditorCommand.Copy ? (r is { Success: true } ? "Copied to clipboard" : "Copy failed")
                : r is { Success: true } ? "Saved " + Path.GetFileName(r.Location)
                : r is { IsDeferred: true } ? "Saved locally, will retry"
                : "Save failed");
        }
        return report;
    }

    /// <summary>Esc / Close: closes when there is nothing to lose, otherwise asks once, inline (a second Esc discards).</summary>
    private void RequestClose()
    {
        if (_controller is { HasEdits: true } && !_banner.IsVisible)
        {
            ShowBanner(null);
            return;
        }
        EndSession(EditorOutcome.Closed);
    }

    /// <summary>
    /// A capture was triggered (hotkey, tray) while this editor is open (V1.md 1.4). Without edits the session ends and
    /// the capture may start (true). With annotations or a crop nothing is discarded: the editor comes forward and asks
    /// inline, and the capture does not start (false); a second trigger while the question shows discards and lets it
    /// start (true), and the Discard button discards and calls <paramref name="proceed"/>. Esc then discards without
    /// a capture; any other key keeps editing.
    /// </summary>
    public bool AskBeforeNewCapture(Action proceed)
    {
        ArgumentNullException.ThrowIfNull(proceed);
        if (_session == null || _silent) return true;
        if (_controller is not { HasEdits: true } || _banner.IsVisible)
        {
            if (_controller?.HasEdits == true) Log.Info("editor: capture triggered again while asking; discarding the edits");
            EndSession(EditorOutcome.Closed);
            return true;
        }
        ShowBanner(proceed);
        if (IsInteractive)
        {
            Activate();
            Dwm.ForceForeground(Hwnd);
        }
        return false;
    }

    /// <summary>Deliveries started from the editor that have not finished yet (the host waits for them).</summary>
    public Task PendingDeliveries => Task.WhenAll(_pending.ToArray());

    /// <summary>Editor keyboard: shared by real key presses and the harness.</summary>
    public bool HandleKey(Key key, KeyModifiers modifiers)
    {
        var c = _controller;
        if (_session == null || c == null) return false;
        bool ctrl = modifiers.HasFlag(KeyModifiers.Control), shift = modifiers.HasFlag(KeyModifiers.Shift), alt = modifiers.HasFlag(KeyModifiers.Alt);

        if (_banner.IsVisible)
        {
            if (key == Key.Escape && !ctrl && !alt)
            {
                EndSession(EditorOutcome.Closed);
                return true;
            }
            if (IsModifierKey(key)) return false; // Shift on its own is not "another key": it does not answer the question
            HideBanner();
        }

        if (ctrl && !alt)
        {
            switch (key)
            {
                case Key.Z:
                    if (shift) c.Redo();
                    else c.Undo();
                    RefreshToolbar();
                    return true;
                case Key.Y:
                    c.Redo();
                    RefreshToolbar();
                    return true;
                case Key.C:
                    _ = ExecuteAsync(EditorCommand.Copy);
                    return true;
                case Key.S:
                    _ = ExecuteAsync(EditorCommand.Save);
                    return true;
                case Key.D0 or Key.NumPad0:
                    _view.ZoomToFit();
                    return true;
                case Key.D1 or Key.NumPad1:
                    _view.ZoomToActual();
                    return true;
                case Key.OemPlus or Key.Add:
                    _view.ZoomStep(1);
                    return true;
                case Key.OemMinus or Key.Subtract:
                    _view.ZoomStep(-1);
                    return true;
            }
        }

        EditorKey? ek = key switch
        {
            Key.Enter => EditorKey.Enter,
            Key.Escape => EditorKey.Escape,
            Key.Back => EditorKey.Backspace,
            Key.Delete => EditorKey.Delete,
            Key.Left => EditorKey.Left,
            Key.Right => EditorKey.Right,
            Key.Up => EditorKey.Up,
            Key.Down => EditorKey.Down,
            Key.Home => EditorKey.Home,
            Key.End => EditorKey.End,
            _ => null,
        };
        var tm = (shift ? ToolModifiers.Shift : 0) | (ctrl ? ToolModifiers.Control : 0) | (alt ? ToolModifiers.Alt : 0);
        if (ek is { } k && c.KeyDown(k, tm))
        {
            RefreshToolbar();
            return true;
        }
        if (c.TextEdit != null) return false; // characters arrive as text input

        switch (key)
        {
            case Key.Enter when !ctrl && !alt:
                _ = ExecuteAsync(EditorCommand.Done);
                return true;
            case Key.Escape:
                RequestClose();
                return true;
        }
        if (ctrl || alt) return false;
        if (key is >= Key.A and <= Key.Z && _tools.ByShortcut((char)('A' + (key - Key.A))) is { } tool)
        {
            c.SelectTool(tool);
            RefreshToolbar();
            return true;
        }
        // Colour from the keyboard: Shift+1..8 picks a swatch, [ and ] step through them (shown in the swatch tooltips).
        int digit = key is >= Key.D1 and <= Key.D9 ? key - Key.D1 + 1 : key is >= Key.NumPad1 and <= Key.NumPad9 ? key - Key.NumPad1 + 1 : 0;
        if (shift && digit is >= 1 && digit <= EditorPalette.Keys.Count)
        {
            c.SetColor(EditorPalette.Keys[digit - 1]);
            RefreshToolbar();
            return true;
        }
        if (key is Key.OemOpenBrackets or Key.OemCloseBrackets)
        {
            int i = Math.Max(0, EditorPalette.Keys.ToList().IndexOf(c.ColorKey));
            int n = EditorPalette.Keys.Count;
            c.SetColor(EditorPalette.Keys[(i + (key == Key.OemCloseBrackets ? 1 : n - 1)) % n]);
            RefreshToolbar();
            return true;
        }
        if (shift) return false;
        StrokeSize? stroke = key switch
        {
            Key.D1 or Key.NumPad1 => StrokeSize.Small,
            Key.D2 or Key.NumPad2 => StrokeSize.Medium,
            Key.D3 or Key.NumPad3 => StrokeSize.Large,
            _ => null,
        };
        if (stroke is { } st)
        {
            c.SetStroke(st);
            RefreshToolbar();
            return true;
        }
        return false;
    }

    /// <summary>Typed characters (WM_CHAR, committed IME text); shared by real input and the harness.</summary>
    public bool HandleTextInput(string text)
    {
        if (_controller == null || !_controller.TextInput(text)) return false;
        HideBanner();
        return true;
    }

    private void ToggleZoom()
    {
        if (_view.IsOneToOne) _view.ZoomToFit();
        else _view.ZoomToActual();
        RefreshToolbar();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!e.Handled && IsInteractive && HandleKey(e.Key, e.KeyModifiers)) e.Handled = true;
        base.OnKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!e.Handled && IsInteractive && e.Text is { } t && HandleTextInput(t)) e.Handled = true;
        base.OnTextInput(e);
    }

    private void ShowToast(string text)
    {
        _toastText.Text = text;
        _toast.Opacity = 1;
        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _toastTimer.Tick += (_, _) =>
        {
            _toast.Opacity = 0;
            _toastTimer?.Stop();
        };
        _toastTimer.Start();
    }

    // ---------------------------------------------------------------- inline "discard?" banner (not a modal dialog)

    private Border BuildBanner()
    {
        var discard = new Button { Content = "Discard", Classes = { "accent" }, Padding = new Thickness(12, 4), MinWidth = 72, HorizontalContentAlignment = HorizontalAlignment.Center };
        var keep = new Button { Content = "Keep editing", Padding = new Thickness(12, 4), HorizontalContentAlignment = HorizontalAlignment.Center };
        discard.Click += (_, _) => Discard();
        keep.Click += (_, _) =>
        {
            HideBanner();
            _view.Focus();
        };
        var title = new TextBlock { Text = "Discard your edits?", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var hint = _bannerHint;
        title.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        hint.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextSecondary"));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { title, hint, keep, discard } };
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 8, 8, 8),
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            BoxShadow = BoxShadows.Parse("0 4 16 0 #40000000"),
            IsVisible = false,
            Child = row,
        };
        border.Bind(Border.BackgroundProperty, this.GetResourceObservable("BannerBackground"));
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("CardStroke"));
        return border;
    }

    /// <param name="proceedCapture">Asked by a capture trigger: what Discard (or the trigger again) goes on to do.</param>
    private void ShowBanner(Action? proceedCapture)
    {
        _proceedAfterDiscard = proceedCapture;
        _bannerHint.Text = proceedCapture == null ? "Esc again to discard" : "Shortcut again for a new capture, Esc discards";
        _banner.IsVisible = true;
        Log.Info(proceedCapture == null ? "editor: Esc with edits, asking inline before discarding" : "editor: capture triggered with edits, asking inline before discarding");
    }

    private void HideBanner()
    {
        _banner.IsVisible = false;
        _proceedAfterDiscard = null;
    }

    /// <summary>The banner's Discard button (also the harness entry point): ends the session; asked by a capture
    /// trigger, it then starts that capture.</summary>
    public void Discard()
    {
        var proceed = _proceedAfterDiscard;
        EndSession(EditorOutcome.Closed);
        proceed?.Invoke();
    }

    private static bool IsModifierKey(Key key) => key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    // ---------------------------------------------------------------- closing = hide + end session

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!_allowClose)
        {
            e.Cancel = true;
            if (e.CloseReason == WindowCloseReason.WindowClosing) Dispatcher.UIThread.Post(RequestClose);
            else EndSession(EditorOutcome.Closed);
        }
        base.OnClosing(e);
    }

    /// <summary>Hides the editor and ends the session (the window is kept for re-use).</summary>
    public void EndSession(EditorOutcome outcome)
    {
        var session = _session;
        if (session == null) return;
        _session = null;
        if (_controller is { } c)
        {
            c.StateChanged -= RefreshToolbar;
            c.StyleChanged -= _saveStyle;
            if (!_silent) _lastToolId = c.ActiveTool.Id;
        }
        _controller = null;
        _toastTimer?.Stop();
        HideBanner();
        ParkToolbar();
        // Not parked like the overlays: the editor's swap chain is only image-sized; parking it saved no measurable
        // memory in the spike but added ~20 ms to confirm -> editor.
        Hide();
        _view.Detach();
        bool silent = _silent;
        _silent = false;
        if (!silent) Log.Info($"editor closed: {outcome}");
        SessionEnded?.Invoke(session, outcome);
    }

    public void CloseForReal()
    {
        EndSession(EditorOutcome.Closed);
        _allowClose = true;
        _toolbar.AllowClose = true;
        _toolbar.Close();
        Close();
        _view.Detach();
    }
}

/// <summary>Where the editor's client area goes (pure, unit-tested).</summary>
internal static class EditorPlacement
{
    /// <summary>The image 1:1, or scaled down to fit 80 % of <paramref name="area"/> (the work area), centred in it.</summary>
    public static PxRect FitInWorkArea(PxSize image, PxRect area)
    {
        double s = Math.Min(1.0, Math.Min(area.Width * 0.8 / image.Width, area.Height * 0.8 / image.Height));
        int vw = Math.Max(1, (int)Math.Round(image.Width * s));
        int vh = Math.Max(1, (int)Math.Round(image.Height * s));
        return new PxRect(area.X + (area.Width - vw) / 2, area.Y + (area.Height - vh) / 2, vw, vh);
    }
}
