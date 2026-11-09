using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Shotgun.App.Output;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Output;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Editor;

/// <summary>
/// Borderless editor (V1.md 1.4, phase-1 subset): DWM rounded corners + DWM shadow (BorderOnly decorations with the
/// client area extended over the frame), the renderer's output shown 1:1 in physical pixels (fitted, never
/// resampled in the output, if it exceeds 80 % of the monitor), centred on the selection's monitor, with an
/// attached floating toolbar (Copy, Save, Done, Close). Keys: Enter = Done, Ctrl+C = Copy, Ctrl+S = Save,
/// Esc = Close.
///
/// The window and its toolbar are created once and re-used (creating an Avalonia window costs ~60 ms). Each open
/// is shown DWM-cloaked and uncloaked once its first frame has rendered, so a re-used window never flashes the
/// previous capture. Ported from the spike.
/// </summary>
internal sealed class EditorWindow : Window
{
    private readonly EditorView _view;
    private readonly EditorToolbar _toolbar;
    private readonly Border _toast;
    private readonly TextBlock _toastText;
    private readonly Func<IReadOnlyList<MonitorInfo>> _monitors;
    private readonly List<Task> _pending = [];
    private DispatcherTimer? _toastTimer;

    // Per-session state.
    private EditorSession? _session;
    private MonitorInfo? _monitor;
    private long _confirmTs;
    private PxRect _target;
    private bool _silent;
    private bool _allowClose;

    /// <param name="topmost">Harness processes only: they never activate windows (no focus stealing), and Windows
    /// does not let a non-activated window rise above the user's foreground window, so the editor would open behind it
    /// and screen read-back checks would see the other window. Set once here, never toggled.</param>
    public EditorWindow(Func<IReadOnlyList<MonitorInfo>> monitors, bool topmost = false)
    {
        _monitors = monitors;
        Topmost = topmost;
        Title = "Shotgun editor";
        Icon = TrayIconRenderer.AppIcon;
        WindowDecorations = WindowDecorations.BorderOnly;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 0;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        // Never toggled between sessions: in Avalonia 12.1.6 changing ShowInTaskbar on a hidden window leaves the
        // re-shown window with no visible content (spike FRICTION #11).
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = new ImmutableSolidColorBrush(Color.FromRgb(32, 32, 32));
        // The toolbar is owned by the editor; do not route our Close() through it (spike FRICTION #10).
        ClosingBehavior = WindowClosingBehavior.OwnerWindowOnly;
        Win32Properties.SetWindowCornerPreference(this, Win32Properties.WindowCornerPreference.Round);

        _view = new EditorView();
        _view.FirstFramePresented += OnViewFirstFrame;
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
        Content = new Panel { Children = { _view, _toast } };

        _toolbar = new EditorToolbar { OwnerPosition = () => Position };
        _toolbar.CommandInvoked += cmd => _ = ExecuteAsync(cmd);
        _toolbar.KeyForwarded += e =>
        {
            if (!e.Handled && HandleKey(e.Key, e.KeyModifiers)) e.Handled = true;
        };
        _toolbar.MoveRequested += p => Position = p;

        Hwnd = TryGetPlatformHandle()?.Handle ?? 0;
        ToolbarHwnd = _toolbar.TryGetPlatformHandle()?.Handle ?? 0;
        PositionChanged += (_, _) => PlaceToolbar();
        ActualThemeVariantChanged += (_, _) => ApplyTitleBarTheme();
    }

    public nint Hwnd { get; }

    public nint ToolbarHwnd { get; }

    public EditorToolbar Toolbar => _toolbar;

    public EditorView View => _view;

    public EditorSession? Session => _session;

    public bool IsSessionOpen => _session != null;

    /// <summary>(confirm -> first frame rendered, confirm -> uncloaked and composed) in ms.</summary>
    public event Action<double, double>? FirstFramePresented;

    /// <summary>Raised when the session ends (once per <see cref="Open"/>), with how it ended.</summary>
    public event Action<EditorSession, EditorOutcome>? SessionEnded;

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

        // What the editor shows is exactly the renderer's output (WYSIWYG, V1.md 1.4).
        long r0 = Timing.Now;
        var rendered = session.Render();
        _view.SetImage(new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, rendered.Address,
            new PixelSize(rendered.Width, rendered.Height), new Vector(96, 96), rendered.Stride));
        long r1 = Timing.Now;

        // Client area = the image at 1:1, or fitted into 80 % of the monitor (view scaled down, never up).
        var size = rendered.Size;
        double s = Math.Min(1.0, Math.Min(monitor.Bounds.Width * 0.8 / size.Width, monitor.Bounds.Height * 0.8 / size.Height));
        int vw = Math.Max(1, (int)Math.Round(size.Width * s));
        int vh = Math.Max(1, (int)Math.Round(size.Height * s));
        _target = new PxRect(monitor.Bounds.X + (monitor.Bounds.Width - vw) / 2, monitor.Bounds.Y + (monitor.Bounds.Height - vh) / 2, vw, vh);
        Position = new PixelPoint(_target.X, _target.Y);
        Width = vw / monitor.Scale;
        Height = vh / monitor.Scale;

        ShowActivated = !silent && activate;
        Dwm.Cloak(Hwnd, true);
        Dwm.Cloak(ToolbarHwnd, true);
        long o1 = Timing.Now;
        Show();
        long o2 = Timing.Now;
        AlignClientToTarget();
        ApplyTitleBarTheme();
        Dwm.SetCornerPreference(Hwnd, CornerPreference.Round);
        long o3 = Timing.Now;
        if (_toolbar.Owner == null) _toolbar.Show(this);
        else _toolbar.Show();
        PlaceToolbar();
        if (!silent)
        {
            Log.Info($"editor open: render {Timing.Ms(r0, r1):F1} ms, setup {Timing.Ms(confirmTs, o1):F1} ms after confirm, Show {Timing.Ms(o1, o2):F1} ms, align {Timing.Ms(o2, o3):F1} ms, toolbar {Timing.Ms(o3, Timing.Now):F1} ms");
        }
        if (!silent && activate)
        {
            Activate();
            Dwm.ForceForeground(Hwnd);
        }
        _view.Focus();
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
    /// area is exactly the target rect (image 1:1, border outside the image). Spike FRICTION #9.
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

    private void ApplyTitleBarTheme()
    {
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        if (Hwnd != 0) Dwm.SetImmersiveDarkMode(Hwnd, dark);
        if (ToolbarHwnd != 0) Dwm.SetImmersiveDarkMode(ToolbarHwnd, dark);
    }

    private void PlaceToolbar()
    {
        if (Hwnd == 0 || ToolbarHwnd == 0 || !_toolbar.IsVisible) return;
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

    // ---------------------------------------------------------------- commands

    /// <summary>
    /// Runs an editor command; also the harness entry point. Copy / Save return the delivery report; Done and Close
    /// end the session (the pipeline then delivers for Done) and return null.
    /// </summary>
    public async Task<OutputReport?> ExecuteAsync(EditorCommand command)
    {
        var session = _session;
        if (session == null) return null;
        switch (command)
        {
            case EditorCommand.Done:
                EndSession(EditorOutcome.Done);
                return null;
            case EditorCommand.Close:
                EndSession(EditorOutcome.Closed);
                return null;
        }

        string id = command == EditorCommand.Copy ? OutputIds.Clipboard : OutputIds.Folder;
        var task = session.DeliverAsync(OutputSelection.Only(id), CancellationToken.None);
        _pending.Add(task);
        try
        {
            var report = await task;
            var r = report.For(id);
            if (_session == session)
            {
                ShowToast(r is not { Success: true } ? (command == EditorCommand.Copy ? "Copy failed" : "Save failed")
                    : command == EditorCommand.Copy ? "Copied to clipboard" : "Saved " + Path.GetFileName(r.Location));
            }
            return report;
        }
        finally
        {
            _pending.Remove(task);
        }
    }

    /// <summary>Deliveries started from the editor that have not finished yet (the host waits for them).</summary>
    public Task PendingDeliveries => Task.WhenAll(_pending.ToArray());

    /// <summary>Editor keyboard: shared by real key presses and the harness.</summary>
    public bool HandleKey(Key key, KeyModifiers modifiers)
    {
        if (_session == null) return false;
        bool ctrl = modifiers.HasFlag(KeyModifiers.Control);
        EditorCommand? cmd = key switch
        {
            Key.Enter when !ctrl => EditorCommand.Done,
            Key.Escape => EditorCommand.Close,
            Key.C when ctrl => EditorCommand.Copy,
            Key.S when ctrl => EditorCommand.Save,
            _ => null,
        };
        if (cmd == null) return false;
        _ = ExecuteAsync(cmd.Value);
        return true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        // Automated sessions ignore the real keyboard (a user typing must not interfere with a test).
        if (!e.Handled && _session is { Capture.Request.Automated: false } && HandleKey(e.Key, e.KeyModifiers)) e.Handled = true;
        base.OnKeyDown(e);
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

    // ---------------------------------------------------------------- closing = hide + end session

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!_allowClose)
        {
            e.Cancel = true;
            EndSession(EditorOutcome.Closed);
        }
        base.OnClosing(e);
    }

    /// <summary>Hides the editor and ends the session (the window is kept for re-use).</summary>
    public void EndSession(EditorOutcome outcome)
    {
        var session = _session;
        if (session == null) return;
        _session = null;
        _toastTimer?.Stop();
        _toolbar.Hide();
        // Not parked like the overlays: the editor's swap chain is only image-sized; parking it saved no measurable
        // memory in the spike but added ~20 ms to confirm -> editor.
        Hide();
        _view.SetImage(null);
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
    }
}
