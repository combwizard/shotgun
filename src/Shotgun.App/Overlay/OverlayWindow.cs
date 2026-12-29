using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Overlay;

/// <summary>
/// One opaque, borderless, topmost Avalonia window per monitor. Created hidden at startup, re-used for every
/// capture, parked at 16x16 while idle. All the spike fixes are here: exact physical bounds, logical size kept in
/// sync with RenderScaling, the hidden-window DPI bounce, and park / pre-unpark.
/// </summary>
internal sealed class OverlayWindow : Window
{
    private bool _allowClose;
    private bool _parked;
    private bool _unparking;

    public OverlayWindow(MonitorInfo monitor)
    {
        Monitor = monitor;
        Title = "Shotgun overlay";
        WindowDecorations = WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        Background = Brushes.Black; // opaque: no transparency level requested
        WindowStartupLocation = WindowStartupLocation.Manual;
        Cursor = new Cursor(StandardCursorType.Cross);
        Win32Properties.SetWindowCornerPreference(this, Win32Properties.WindowCornerPreference.DoNotRound);

        Surface = new OverlaySurface(this);
        Content = Surface;

        Position = new PixelPoint(monitor.Bounds.X, monitor.Bounds.Y);
        Width = monitor.Bounds.Width / monitor.Scale;
        Height = monitor.Bounds.Height / monitor.Scale;

        Hwnd = TryGetPlatformHandle()?.Handle ?? 0;
        Shell.ToolWindows.Pin(this); // parked overlays stay shown: keep them out of Alt+Tab
        if (Hwnd != 0)
        {
            Dwm.DisableTransitions(Hwnd);
            Dwm.SetCornerPreference(Hwnd, CornerPreference.DoNotRound);
        }
    }

    public MonitorInfo Monitor { get; }
    public OverlaySurface Surface { get; }
    public nint Hwnd { get; }

    /// <summary>
    /// Exact monitor rect AND the top of the topmost band. A re-shown window keeps its old z-order slot, so any
    /// topmost window that appeared since (another app's always-on-top window, our harness Settings) would cover the
    /// overlay; SetWindowPos(HWND_TOPMOST) without activation puts it back on top (FRICTION P1-26).
    /// </summary>
    public void RaiseToTop()
    {
        if (Hwnd == 0) return;
        Dwm.SetBounds(Hwnd, Monitor.Bounds, topmost: true);
    }

    /// <summary>Parked and idle: keep the (cloaked, tiny) window shown but far off every monitor, so it can never catch input.</summary>
    public void MoveOffScreen()
    {
        if (Hwnd == 0) return;
        Dwm.SetBounds(Hwnd, new PxRect(-32000, -32000, 32, 32), topmost: true);
    }

    /// <summary>Makes the window rect exactly the monitor rect in physical pixels (guards against DPI rounding).</summary>
    public void EnsureExactBounds()
    {
        if (Hwnd == 0) return;
        // Keep Avalonia's logical size in sync with the physical size at the CURRENT scaling, or it re-applies a
        // stale logical size on the next Show / DPI change (e.g. 2560 DIP at 150 % = 3840 px).
        double s = RenderScaling;
        if (Math.Abs(Width * s - Monitor.Bounds.Width) > 0.5) Width = Monitor.Bounds.Width / s;
        if (Math.Abs(Height * s - Monitor.Bounds.Height) > 0.5) Height = Monitor.Bounds.Height / s;
        var r = Dwm.GetWindowRect(Hwnd);
        bool unparking = _unparking;
        _unparking = false;
        if (r != Monitor.Bounds)
        {
            if (!unparking) Log.Info($"overlay {Monitor.ShortName}: window rect {r} != monitor {Monitor.Bounds}; correcting");
            Dwm.SetBounds(Hwnd, Monitor.Bounds, topmost: true);
        }
    }

    /// <summary>
    /// Idle-memory fix: shrink the cloaked window to 16x16 so the next composition frame
    /// resizes its swap chain from full-monitor size to tiny; the manager hides it after that frame.
    /// </summary>
    /// <param name="size">Parked size in physical px (default 16x16; Windows enforces a small minimum). The startup
    /// warm-up parks at a few hundred px so the magnifier and readout are actually drawn (shaders compiled).</param>
    public void Park(int size = 16)
    {
        if (Hwnd == 0) return;
        _parked = true;
        double s = RenderScaling;
        Width = size / s;
        Height = size / s;
        Dwm.SetBounds(Hwnd, new PxRect(Monitor.Bounds.X, Monitor.Bounds.Y, size, size), topmost: true);
        Surface.InvalidateVisual();
    }

    /// <summary>Back to the full monitor size before the next Show (exact rect re-applied after Show).</summary>
    public void Unpark()
    {
        if (!_parked) return;
        _parked = false;
        _unparking = true;
        double s = RenderScaling;
        Width = Monitor.Bounds.Width / s;
        Height = Monitor.Bounds.Height / s;
    }

    /// <summary>
    /// Mixed-DPI fix. The HWND is created on the primary and shown on its monitor while
    /// cloaked; after every Hide/Show it reports 96 DPI and no WM_DPICHANGED arrives, so Avalonia renders at 1.0 on
    /// a 150 % monitor. Bouncing the still-cloaked window across a monitor of another DPI and back makes Windows
    /// send real WM_DPICHANGED messages. Invisible; 2-4 ms, only for windows on a non-100 % monitor.
    /// </summary>
    public void EnsureDpi(IReadOnlyList<MonitorInfo> monitors)
    {
        if (Hwnd == 0 || Math.Abs(RenderScaling - Monitor.Scale) < 1e-6) return;
        var other = monitors.FirstOrDefault(m => m.Dpi != Monitor.Dpi);
        if (other == null) return;
        double before = RenderScaling;
        long t0 = Timing.Now;
        Dwm.SetBounds(Hwnd, new PxRect(other.Bounds.X, other.Bounds.Y, 64, 64), topmost: true);
        Dwm.SetBounds(Hwnd, Monitor.Bounds, topmost: true);
        EnsureExactBounds();
        Log.Info($"overlay {Monitor.ShortName}: RenderScaling {before} != {Monitor.Scale}; bounced via {other.ShortName} -> {RenderScaling} in {Timing.Ms(t0, Timing.Now):F2} ms");
    }

    /// <summary>
    /// Overlay keyboard: arrows nudge the cursor 1 px (Shift: 10 px), typed size / Backspace, Enter confirms the
    /// hovered snap / fixed size / drag, Esc clears typed size then cancels. The harness calls this directly; real
    /// key presses arrive through <see cref="OnKeyDown"/>.
    /// </summary>
    public bool HandleKey(Key key, KeyModifiers modifiers)
    {
        // Annotating on the screen (V1.md 1.4.1): the on-screen editor has the keyboard (and routes picking keys first).
        if (Surface.Editor is { } editor) return editor.HandleKey(key, modifiers);
        var session = Surface.Session;
        if (session == null) return false;
        if (HandlePickingKey(session, key, modifiers, interactive: !session.Automated)) return true;
        // Esc with nothing to clear (no typed size, no drag): cancel the capture.
        if (key == Key.Escape && !modifiers.HasFlag(KeyModifiers.Control) && !modifiers.HasFlag(KeyModifiers.Alt))
        {
            session.Cancel();
            return true;
        }
        return false;
    }

    /// <summary>
    /// Typed size, nudges, Enter and Esc-clear while choosing a region (shared with the on-screen Region tool).
    /// Esc that has nothing to clear returns false so the caller can cancel or ask (on-screen may have annotations).
    /// </summary>
    internal static bool HandlePickingKey(OverlaySession session, Key key, KeyModifiers modifiers, bool interactive)
    {
        if (modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Alt)) return false;
        if (key == Key.Back && session.HandleBackspace()) return true;
        int step = modifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        (int dx, int dy)? nudge = key switch
        {
            Key.Left => (-step, 0),
            Key.Right => (step, 0),
            Key.Up => (0, -step),
            Key.Down => (0, step),
            _ => null,
        };
        if (nudge is { } n)
        {
            var p = session.Nudge(n.dx, n.dy);
            // Interactive only: move the real cursor to the projected screen cell. Never in automated runs.
            if (interactive) NativeCursor.MoveTo(session.Zoom.Project(p));
            return true;
        }
        switch (key)
        {
            case Key.Enter:
                session.ConfirmHovered();
                return true;
            case Key.Escape:
                return session.HandleEscapeClear();
            default:
                // Digits and size separators also arrive as text input; Key.D0..D9 still help when TextInput is quiet.
                if (!modifiers.HasFlag(KeyModifiers.Shift) && key is >= Key.D0 and <= Key.D9)
                    return session.HandleTextInput(((char)('0' + (key - Key.D0))).ToString());
                if (!modifiers.HasFlag(KeyModifiers.Shift) && key is >= Key.NumPad0 and <= Key.NumPad9)
                    return session.HandleTextInput(((char)('0' + (key - Key.NumPad0))).ToString());
                if (key is Key.X or Key.Multiply)
                    return session.HandleTextInput("x");
                return false;
        }
    }

    /// <summary>Typed <c>W×H</c> while picking, or text for the on-screen editor's text tool. Harness entry point.</summary>
    public bool HandleTextInput(string text)
    {
        if (Surface.Editor is { } editor) return editor.HandleTextInput(text);
        return Surface.Session is { } session && session.HandleTextInput(text);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!e.Handled && Surface.Session is { Automated: false } && HandleKey(e.Key, e.KeyModifiers)) e.Handled = true;
        base.OnKeyDown(e);
    }

    /// <summary>Typed characters: size input while picking, or the on-screen editor's text tool / IME.</summary>
    protected override void OnTextInput(TextInputEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!e.Handled && Surface.Session is { Automated: false } && e.Text is { } t && HandleTextInput(t)) e.Handled = true;
        base.OnTextInput(e);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        // Never cancelled when the app or Windows shuts down: that would hold up the shutdown (AppHost.OnSessionEnding).
        if (!_allowClose && e.CloseReason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown))
        {
            // Alt+F4 on an overlay = cancel the capture (on-screen editor: Esc, which asks first when there are edits);
            // keep the window for re-use.
            e.Cancel = true;
            if (Surface.Editor is { } editor) Avalonia.Threading.Dispatcher.UIThread.Post(() => editor.HandleKey(Key.Escape, KeyModifiers.None));
            else Surface.Session?.Cancel();
        }
        base.OnClosing(e);
    }

    public void CloseForReal()
    {
        _allowClose = true;
        Close();
    }
}
