using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Shotgun.App.Theme;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Platform.Windows;

namespace Shotgun.App;

internal enum ToastKind
{
    Success,
    Info,
    Progress,
    Pending,
    Warning,
    Error,
}

/// <summary>A button on a toast ("Open spool folder").</summary>
internal sealed record ToastAction(string Label, Action Invoke);

/// <summary>What a toast shows (V1.md 1.5: thumbnail + status + path).</summary>
/// <param name="Body">Second line: usually the path.</param>
/// <param name="Detail">Optional third line (an error, "also copied to the clipboard").</param>
/// <param name="RevealPath">Clicking the toast opens Explorer with this file selected.</param>
/// <param name="Duration">Auto-hide delay; null = stays until replaced (a "saving..." state).</param>
/// <param name="IsOutput">An output result: a newer output toast replaces it instead of queueing behind it.</param>
internal sealed record ToastContent(ToastKind Kind, string Title, string? Body, string? Detail, string? RevealPath,
    IReadOnlyList<ToastAction> Actions, TimeSpan? Duration, bool IsOutput)
{
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(4);

    /// <summary>Not owned: <see cref="ToastHost"/> disposes thumbnails.</summary>
    public Bitmap? Thumbnail { get; init; }
}

/// <summary>
/// The toast: a small solid window (<c>Overlay</c> fill, <c>Line2</c> border; docs/SETTINGS.md 5) at the bottom right of
/// the primary work area. It never takes focus
/// (never activated, WS_EX_NOACTIVATE, so even a click leaves focus where it was), auto-hides after its duration,
/// and hovering pauses that. Clicking opens Explorer with the file selected (on a worker; the path may be a share).
/// Created once and parked between toasts (shown, DWM-cloaked, off-screen), like the overlays and the editor toolbar:
/// creating or re-showing a window costs tens of milliseconds of UI thread, which the output path must not pay.
/// Avalonia's TrayIcon has no balloon API.
/// </summary>
internal sealed class ToastWindow : Window
{
    private const double ToastWidth = 364;
    private readonly DispatcherTimer _timer;
    private readonly Border _root;
    private readonly Image _thumb;
    private readonly Border _thumbFrame;
    private readonly TextBlock _glyph;
    private readonly TextBlock _title;
    private readonly TextBlock _body;
    private readonly TextBlock _detail;
    private readonly StackPanel _actions;
    private readonly Button _close;
    private readonly Transitions _closeTransitions;
    private readonly Transitions _rootTransitions;
    private DispatcherTimer? _slide;
    private bool _parked = true;

    public ToastWindow()
    {
        Title = "Shotgun notification";
        WindowDecorations = WindowDecorations.BorderOnly;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 0;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.Height;
        Width = ToastWidth;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(-32000, -32000);
        // Solid: no transparency level; the Line2 border is DWM's own, so it follows the rounded corners.
        this.Bind(BackgroundProperty, this.GetResourceObservable("Overlay"));
        Styles.Add(new ChromeStyles());
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Win32Properties.SetWindowCornerPreference(this, Win32Properties.WindowCornerPreference.Round);
        Cursor = new Cursor(StandardCursorType.Hand);
        // The parked toast stays shown (cloaked, off-screen): keep it out of Alt+Tab.
        Shell.ToolWindows.Pin(this);

        var appIcon = new Image { Source = TrayIconRenderer.AppIconBitmap, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        var appName = Text("Shotgun", 12, "TextSecondary");
        appName.Margin = new Thickness(8, 0, 0, 0);
        appName.VerticalAlignment = VerticalAlignment.Center;
        _closeTransitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(120) }];
        _close = new Button
        {
            Classes = { "tool" },
            Width = 26,
            Height = 26,
            Opacity = 0,
            Content = new TextBlock { Text = "", Classes = { "glyph" }, FontSize = 11 },
            Cursor = new Cursor(StandardCursorType.Arrow),
            Transitions = _closeTransitions,
        };
        ToolTip.SetTip(_close, "Dismiss");
        _close.Click += (_, e) =>
        {
            e.Handled = true;
            Dismiss("closed");
        };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(14, 8, 6, 0) };
        header.Children.Add(appIcon);
        Grid.SetColumn(appName, 1);
        header.Children.Add(appName);
        Grid.SetColumn(_close, 2);
        header.Children.Add(_close);

        _thumb = new Image { Stretch = Stretch.Uniform, MaxWidth = 96, MaxHeight = 64 };
        RenderOptions.SetBitmapInterpolationMode(_thumb, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        _thumbFrame = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = _thumb,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 12, 0),
        };
        _thumbFrame.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Line"));

        _glyph = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) };
        _title = Text("", 14, "TextPrimary");
        _title.FontWeight = FontWeight.SemiBold;
        _title.TextWrapping = TextWrapping.Wrap;
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { _glyph, _title } };
        _body = Text("", 12, "TextSecondary");
        _body.TextTrimming = TextTrimming.PathSegmentEllipsis;
        _body.Margin = new Thickness(0, 3, 0, 0);
        _detail = Text("", 12, "TextSecondary");
        _detail.TextWrapping = TextWrapping.Wrap;
        _detail.MaxLines = 3;
        _detail.Margin = new Thickness(0, 3, 0, 0);
        _actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        var texts = new StackPanel { Children = { titleRow, _body, _detail, _actions } };

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(14, 4, 16, 14) };
        body.Children.Add(_thumbFrame);
        Grid.SetColumn(texts, 1);
        body.Children.Add(texts);

        _rootTransitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(160), Easing = new CubicEaseOut() }];
        _root = new Border
        {
            Child = new StackPanel { Children = { header, body } },
            Background = Brushes.Transparent, // hit-testable everywhere
            Transitions = _rootTransitions,
        };
        Content = _root;

        _timer = new DispatcherTimer();
        _timer.Tick += (_, _) => Dismiss("timeout");
        PointerEntered += (_, _) => HandlePointerEntered();
        PointerExited += (_, _) => HandlePointerExited();
        PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left) HandleClick();
        };
        ActualThemeVariantChanged += (_, _) => ApplyTitleBarTheme();
    }

    public nint Hwnd => TryGetPlatformHandle()?.Handle ?? 0;

    /// <summary>What is on screen now (null while parked).</summary>
    public ToastContent? Current { get; private set; }

    public bool IsHovered { get; private set; }

    /// <summary>
    /// Windows has animations turned off (docs/SETTINGS.md 5.3): the toast appears in place, with no slide and no fades.
    /// Read when a toast is presented.
    /// </summary>
    public Func<bool> ReducedMotion { get; set; } = () => false;

    /// <summary>The slide-in of the toast on screen is still running (harness).</summary>
    internal bool IsSliding => _slide?.IsEnabled == true;

    /// <summary>Opacity of the content (it fades in unless motion is reduced; harness).</summary>
    internal double ContentOpacity => _root.Opacity;

    /// <summary>The colour DWM draws the 1 px border in (Line2 over Overlay of the current theme; harness).</summary>
    internal Color FrameBorderColor { get; private set; }

    /// <summary>The buttons of the toast on screen, one per <see cref="ToastAction"/> (harness: clicked through their own handler).</summary>
    internal IReadOnlyList<Button> ActionButtons => _actions.Children.OfType<Button>().ToList();

    /// <summary>Raised when a toast is on screen (after its placement), and when it is hidden (with the reason).</summary>
    public event Action<ToastContent>? Presented;

    public event Action<ToastContent, string>? Dismissed;

    /// <summary>Creates the native window and parks it (startup warm-up), so the first toast costs no window creation.</summary>
    public void Park()
    {
        if (!IsVisible)
        {
            Show();
            var h = Hwnd;
            Dwm.Cloak(h, true);
            Dwm.SetNoActivate(h);
            Dwm.DisableTransitions(h);
            ApplyTitleBarTheme();
        }
        var wr = Dwm.GetWindowRect(Hwnd);
        Dwm.SetBounds(Hwnd, new PxRect(-32000, -32000, wr.Width, wr.Height), topmost: true);
        Dwm.Cloak(Hwnd, true);
        _parked = true;
    }

    /// <summary>
    /// Startup warm-up while parked and cloaked: lays out a representative toast (text in every style, a thumbnail,
    /// an action button) so the first real toast pays no font set-up, text shaping or JIT on the output path.
    /// </summary>
    public void Warmup(Bitmap thumbnail)
    {
        Fill(new ToastContent(ToastKind.Pending, "Saved locally, will retry", @"D:\Screenshots\Warm-up\warm-up.png",
            "The folder did not respond. Shotgun keeps trying.", null, [new ToastAction("Open spool folder", () => { })], null, IsOutput: true) { Thumbnail = thumbnail });
        UpdateLayout();
    }

    /// <summary>Clears the warm-up content (after its frame has rendered).</summary>
    public void EndWarmup()
    {
        if (Current != null) return;
        _thumb.Source = null;
        _actions.Children.Clear();
    }

    /// <summary>Shows <paramref name="content"/>, replacing whatever is shown.</summary>
    public void Present(ToastContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        bool wasShown = Current != null;
        Current = content;
        Fill(content);

        if (!IsVisible) Park();
        UpdateLayout(); // SizeToContent: the native window takes its new height now, before it is placed
        bool reduced = ReducedMotion();
        _close.Transitions = reduced ? null : _closeTransitions;
        _root.Transitions = reduced ? null : _rootTransitions;
        Place(animate: !wasShown && !reduced);
        RestartTimer();
        Log.Info($"toast: {content.Kind} '{content.Title}'{(content.Body != null ? " | " + content.Body : "")}");
        Presented?.Invoke(content);
    }

    /// <summary>Lays out <paramref name="content"/> without presenting it (also --docs-shots, on a parked toast).</summary>
    internal void Fill(ToastContent content)
    {
        _title.Text = content.Title;
        _body.Text = content.Body ?? "";
        _body.IsVisible = !string.IsNullOrEmpty(content.Body);
        _detail.Text = content.Detail ?? "";
        _detail.IsVisible = !string.IsNullOrEmpty(content.Detail);
        (_glyph.Text, var colour) = content.Kind switch
        {
            ToastKind.Success => ("", "Accent"),
            ToastKind.Progress => ("", "TextSecondary"),
            ToastKind.Pending => ("", "WarningText"),
            ToastKind.Warning => ("", "WarningText"),
            ToastKind.Error => ("", "ErrorText"),
            _ => ("", "TextSecondary"),
        };
        _glyph.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(colour));
        _thumb.Source = content.Thumbnail;
        _thumbFrame.IsVisible = content.Thumbnail != null;
        _actions.Children.Clear();
        foreach (var a in content.Actions)
        {
            var b = new Button { Content = a.Label, Classes = { "small" }, Cursor = new Cursor(StandardCursorType.Arrow) };
            b.Click += (_, e) =>
            {
                e.Handled = true;
                a.Invoke();
                Dismiss("action");
            };
            _actions.Children.Add(b);
        }
        _actions.IsVisible = content.Actions.Count > 0;
        Cursor = new Cursor(content.RevealPath != null ? StandardCursorType.Hand : StandardCursorType.Arrow);
        ToolTip.SetTip(_root, content.RevealPath != null ? "Show in Explorer" : null);
    }

    /// <summary>Hides the toast (parks the window).</summary>
    public void Dismiss(string reason)
    {
        var c = Current;
        if (c == null) return;
        _timer.Stop();
        _slide?.Stop();
        Current = null;
        IsHovered = false;
        _close.Opacity = 0;
        _root.Opacity = 0;
        Park();
        Log.Info($"toast hidden ({reason})");
        Dismissed?.Invoke(c, reason);
    }

    // ------------------------------------------------------------------ input (also the harness's entry points)

    public void HandlePointerEntered()
    {
        if (Current == null) return;
        IsHovered = true;
        _close.Opacity = 1;
        _timer.Stop(); // hovering pauses auto-hide
    }

    public void HandlePointerExited()
    {
        IsHovered = false;
        _close.Opacity = 0;
        if (Current != null) RestartTimer();
    }

    /// <summary>Opens Explorer with the file selected (worker thread: the file may be on a share), then hides.</summary>
    public void HandleClick()
    {
        var c = Current;
        if (c?.RevealPath is not { } path) return;
        _ = Task.Run(() =>
        {
            try
            {
                ShellLauncher.RevealFile(path);
            }
            catch (Exception ex)
            {
                Log.Warn("toast: could not open Explorer", ex);
            }
        });
        Dismiss("clicked");
    }

    // ------------------------------------------------------------------ placement

    private void RestartTimer()
    {
        _timer.Stop();
        if (Current?.Duration is not { } d || IsHovered) return;
        _timer.Interval = d;
        _timer.Start();
    }

    /// <summary>Bottom right of the primary monitor's work area, 12 DIP from its edges; slides in 10 DIP on first show.</summary>
    private void Place(bool animate)
    {
        var h = Hwnd;
        if (h == 0) return;
        var primary = MonitorLayout.Primary(Monitors.Enumerate());
        var wr = Dwm.GetWindowRect(h);
        var frame = Dwm.GetFrameBounds(h);
        if (_parked)
        {
            // Frame insets are only meaningful on screen; parked windows report the same rect for both.
            frame = wr;
        }
        int margin = (int)Math.Round(12 * primary.Scale);
        int x = primary.WorkArea.Right - margin - frame.Width - (frame.X - wr.X);
        int y = primary.WorkArea.Bottom - margin - frame.Height - (frame.Y - wr.Y);
        int offset = animate ? (int)Math.Round(10 * primary.Scale) : 0;
        Dwm.SetBounds(h, new PxRect(x, y + offset, wr.Width, wr.Height), topmost: true);
        if (_parked)
        {
            Dwm.Cloak(h, false);
            _parked = false;
        }
        _slide?.Stop();
        if (offset == 0)
        {
            _root.Opacity = 1;
            return;
        }
        // Parked with opacity 0: the content fades in through its transition while the window slides up.
        Dispatcher.UIThread.Post(() => _root.Opacity = 1, DispatcherPriority.Render);
        long t0 = Timing.Now;
        _slide = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(8) };
        _slide.Tick += (_, _) =>
        {
            double t = Math.Min(1, Timing.Ms(t0, Timing.Now) / 160.0);
            double eased = 1 - Math.Pow(1 - t, 3);
            int dy = (int)Math.Round(offset * (1 - eased));
            Dwm.SetBounds(h, new PxRect(x, y + dy, wr.Width, wr.Height), topmost: true);
            if (t >= 1) _slide?.Stop();
        };
        _slide.Start();
    }

    /// <summary>Dark title-bar mode and the Line2 border, for the current theme (our own window only).</summary>
    private void ApplyTitleBarTheme()
    {
        var h = Hwnd;
        if (h == 0) return;
        Dwm.SetImmersiveDarkMode(h, ActualThemeVariant == ThemeVariant.Dark);
        FrameBorderColor = App.Theme.For(ActualThemeVariant).OverlayBorder;
        Dwm.SetBorderColor(h, Palette.ColorRef(FrameBorderColor));
    }

    private TextBlock Text(string text, double size, string brush)
    {
        var t = new TextBlock { Text = text, FontSize = size };
        t.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(brush));
        return t;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        // Re-used window: Alt+F4 (it never has focus, but still) just hides it.
        if (e.CloseReason == WindowCloseReason.WindowClosing && !AllowClose)
        {
            e.Cancel = true;
            Dispatcher.UIThread.Post(() => Dismiss("closed"));
        }
        base.OnClosing(e);
    }

    public bool AllowClose { get; set; }
}

/// <summary>
/// Owns the toast window: one toast at a time. A new output toast replaces the current one (a "saving..." toast is
/// updated in place when the result arrives); other toasts (warnings at startup) wait their turn. Thumbnails shown
/// are owned and disposed here.
/// </summary>
internal sealed class ToastHost
{
    private readonly Queue<ToastContent> _queue = new();
    private readonly List<string> _history = [];
    private ToastWindow? _window;
    private Bitmap? _shownThumbnail;

    public ToastWindow Window => _window ??= Create();

    public bool IsCreated => _window != null;

    /// <summary>Titles of every toast shown in this process, oldest first (harness).</summary>
    public IReadOnlyList<string> History => _history;

    public event Action<ToastContent>? Presented;

    public event Action<ToastContent, string>? Dismissed;

    /// <summary>Windows has animations turned off (docs/SETTINGS.md 5.3); asked each time a toast is presented.</summary>
    public Func<bool> ReducedMotion { get; set; } = () => false;

    private ToastWindow Create()
    {
        long t0 = Timing.Now;
        var w = new ToastWindow { ReducedMotion = () => ReducedMotion() };
        w.Presented += c =>
        {
            _history.Add(c.Title);
            Presented?.Invoke(c);
        };
        w.Dismissed += (c, reason) =>
        {
            Dismissed?.Invoke(c, reason);
            if (_queue.Count > 0) Dispatcher.UIThread.Post(() => ShowNow(_queue.Dequeue()));
            else ReleaseThumbnail(null);
        };
        w.Park();
        Log.Info($"toast window created and parked in {Timing.Ms(t0, Timing.Now):F1} ms");
        return w;
    }

    /// <summary>
    /// Startup warm-up: creates and parks the window and lays out a representative toast in it (cloaked, off-screen),
    /// so the first real toast costs the output path no window creation, font set-up or JIT.
    /// </summary>
    public async Task PrewarmAsync()
    {
        long t0 = Timing.Now;
        var w = Window;
        using var px = Core.Imaging.TestPattern.Create(new Core.Geometry.PxRect(0, 0, 96, 60));
        using var thumb = Thumbnail.Create(px, 96, 60);
        w.Warmup(thumb);
        await Task.Delay(100); // a frame renders while cloaked
        w.EndWarmup();
        Log.Info($"toast warmed up in {Timing.Ms(t0, Timing.Now):F1} ms (cloaked, off-screen)");
    }

    public void Show(ToastContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var w = Window;
        var current = w.Current;
        if (current == null || (content.IsOutput && current.IsOutput) || current.Duration == null) ShowNow(content);
        else _queue.Enqueue(content);
    }

    private void ShowNow(ToastContent content)
    {
        ReleaseThumbnail(content.Thumbnail);
        _shownThumbnail = content.Thumbnail;
        Window.Present(content);
    }

    private void ReleaseThumbnail(Bitmap? keep)
    {
        if (_shownThumbnail != null && !ReferenceEquals(_shownThumbnail, keep))
        {
            var old = _shownThumbnail;
            _shownThumbnail = null;
            // After the next frame: the image control may still hold it for the frame being composed.
            Dispatcher.UIThread.Post(old.Dispose, DispatcherPriority.Background);
        }
    }

    /// <summary>A toast with this title was shown, is showing, or waits its turn (harness).</summary>
    public bool ShownOrQueued(string title) => _history.Contains(title) || _queue.Any(q => q.Title == title);

    /// <summary>The toast shown or queued owns this thumbnail (it is disposed here when that toast ends).</summary>
    public bool Holds(Bitmap thumbnail) => ReferenceEquals(_shownThumbnail, thumbnail) || _queue.Any(q => ReferenceEquals(q.Thumbnail, thumbnail));

    public void CloseForReal()
    {
        // Thumbnails of the toast on screen and of queued toasts that will never show.
        _shownThumbnail?.Dispose();
        _shownThumbnail = null;
        while (_queue.Count > 0) _queue.Dequeue().Thumbnail?.Dispose();
        if (_window == null) return;
        _window.AllowClose = true;
        _window.Close();
    }
}
