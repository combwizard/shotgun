using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Shotgun.App.Settings.Rendering;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Shell;

/// <summary>
/// The main window (docs/SETTINGS.md 2): a 48 px top bar drawn by the app (icon, name, version, Undo and Redo, the
/// caption buttons), a 72 px rail with one entry per screen, and the content host. The client area is extended into
/// the frame (<c>ExtendClientAreaToDecorationsHint</c>) and the top bar's parts carry
/// <see cref="WindowDecorationProperties.ElementRole"/>s, so Windows does the moving, the resize borders, snap,
/// maximise and the snap layouts flyout (FRICTION P10-2). Avalonia 12 would draw its own caption buttons over the
/// client area in this mode; the window's decorations template is empty instead. Created hidden (DWM-cloaked) and
/// shown once its first frame is drawn. Screens are created with the window and their views on the first visit; all
/// of it is disposed when the window closes.
/// </summary>
internal sealed class MainWindow : Window
{
    public const double DefaultWidth = 1100;
    public const double DefaultHeight = 760;
    public const double MinimumWidth = 760;
    public const double MinimumHeight = 520;
    public const double TopBarHeight = 48;
    public const double RailWidth = 72;
    public const double FadeSeconds = 0.18;
    private const double RailTopMargin = 6;
    private const double RailBottomMargin = 10;

    private readonly ScreenRegistry _registry;
    private readonly SettingsService _settings;
    private readonly AppServices _services;
    private readonly SettingsHistory _history = new();
    private readonly PendingFlag _historyStep = new();
    private readonly ScreenContext _context;
    private readonly List<ScreenEntry> _entries = [];
    private readonly ListBox _rail;
    private readonly TextBlock _railUp;
    private readonly TextBlock _railDown;
    private readonly Panel _content;
    private readonly Grid _root;
    private readonly Border _dragArea;
    private readonly Button _undo;
    private readonly Button _redo;
    private readonly Button _minimize;
    private readonly Button _maximize;
    private readonly Button _close;
    private readonly TextBlock _maximizeGlyph;
    private ScreenEntry? _current;
    private bool _syncingRail;
    private bool _firstFrameSeen;
    private IDisposable? _firstFrameFallback;
    private Size _normalSize;
    private WindowState _restoreState = WindowState.Normal;

    public MainWindow(ScreenRegistry registry, SettingsService settings, AppServices services, MainWindowState state)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        ArgumentNullException.ThrowIfNull(state);
        _context = new ScreenContext(settings, _history, services, _historyStep);

        Title = "Shotgun";
        Icon = TrayIconRenderer.AppIcon;
        Width = state.Width > 0 ? state.Width : DefaultWidth;
        Height = state.Height > 0 ? state.Height : DefaultHeight;
        MinWidth = MinimumWidth;
        MinHeight = MinimumHeight;
        _normalSize = new Size(Width, Height);
        FontFamily = Ui.TextFont;
        FontSize = 13;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = TopBarHeight;
        WindowDecorationsTheme = NoDrawnDecorations.Theme;
        WindowStartupLocation = WindowStartupLocation.Manual;
        this.Bind(BackgroundProperty, this.GetResourceObservable("Bg1"));
        AddResources(Resources);
        Styles.Add(new ShellStyles());

        // ---- top bar: the drag area under everything, then the parts that take input (role User / caption buttons)
        _dragArea = new Border { Background = Brushes.Transparent };
        WindowDecorationProperties.SetElementRole(_dragArea, Avalonia.Input.WindowDecorationsElementRole.TitleBar);
        var icon = new Image { Source = TrayIconRenderer.AppIconBitmap, Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var name = Ui.Text("Shotgun", 13, FontWeight.SemiBold, "TextPrimary");
        name.VerticalAlignment = VerticalAlignment.Center;
        name.Margin = new Thickness(10, 0, 0, 0);
        name.IsHitTestVisible = false;
        VersionText = Ui.Text("v" + services.Version, 11.5, FontWeight.Normal, "TextSecondary");
        VersionText.VerticalAlignment = VerticalAlignment.Center;
        VersionText.Margin = new Thickness(8, 1, 0, 0);
        VersionText.IsHitTestVisible = false;
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 0, 0), IsHitTestVisible = false, Children = { icon, name, VersionText } };

        _undo = HistoryButton("", "Undo (Ctrl+Z)");
        _undo.Click += async (_, _) => await UndoAsync();
        _redo = HistoryButton("", "Redo (Ctrl+Y)");
        _redo.Click += async (_, _) => await RedoAsync();
        _redo.Margin = new Thickness(2, 0, 14, 0);

        _minimize = CaptionButton("", "Minimize", Avalonia.Input.WindowDecorationsElementRole.MinimizeButton);
        _minimize.Click += (_, _) => WindowState = WindowState.Minimized;
        _maximizeGlyph = new TextBlock { Text = "" };
        _maximize = CaptionButton("", "Maximize", Avalonia.Input.WindowDecorationsElementRole.MaximizeButton);
        _maximize.Content = _maximizeGlyph;
        _maximize.Click += (_, _) => ToggleMaximized();
        _close = CaptionButton("", "Close", Avalonia.Input.WindowDecorationsElementRole.CloseButton);
        _close.Classes.Add("close");
        _close.Click += (_, _) => Close();

        var topBar = new Grid { Height = TopBarHeight, ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto,Auto") };
        topBar.Children.Add(_dragArea);
        Grid.SetColumnSpan(_dragArea, 7);
        topBar.Children.Add(brand);
        Grid.SetColumn(_undo, 2);
        topBar.Children.Add(_undo);
        Grid.SetColumn(_redo, 3);
        topBar.Children.Add(_redo);
        Grid.SetColumn(_minimize, 4);
        topBar.Children.Add(_minimize);
        Grid.SetColumn(_maximize, 5);
        topBar.Children.Add(_maximize);
        Grid.SetColumn(_close, 6);
        topBar.Children.Add(_close);
        TopBar = topBar;

        // ---- rail and content
        _rail = new ListBox
        {
            Classes = { "rail" },
            SelectionMode = SelectionMode.Single,
            ItemsPanel = new FuncTemplate<Panel?>(() =>
            {
                var panel = new RailPanel();
                panel.OverflowChanged += () => UpdateRailChevrons(panel);
                return panel;
            }),
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, RailTopMargin, 0, RailBottomMargin),
        };
        Avalonia.Automation.AutomationProperties.SetName(_rail, "Screens");
        // More screens than fit: a chevron above and below the top group says that the rail scrolls (wheel, arrows).
        _railUp = new TextBlock { Text = "", Classes = { "railChevron" }, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false, IsVisible = false, Margin = new Thickness(0, 0, 6, 0) };
        _railDown = new TextBlock { Text = "", Classes = { "railChevron" }, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false, IsVisible = false };
        var railHost = new Border { Width = RailWidth, Child = new Panel { Children = { _rail, _railUp, _railDown } } };
        Ui.Bind(railHost, Border.BackgroundProperty, "Bg1");
        _content = new Panel { ClipToBounds = true };
        Ui.Bind(_content, Panel.BackgroundProperty, "Bg2");
        var contentFrame = new Border { CornerRadius = new CornerRadius(8, 0, 0, 0), ClipToBounds = true, Child = _content, BorderThickness = new Thickness(1, 1, 0, 0) };
        Ui.Bind(contentFrame, Border.BorderBrushProperty, "Line");
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions($"{RailWidth},*") };
        body.Children.Add(railHost);
        Grid.SetColumn(contentFrame, 1);
        body.Children.Add(contentFrame);

        _root = new Grid { RowDefinitions = new RowDefinitions($"{TopBarHeight},*") };
        _root.Children.Add(topBar);
        Grid.SetRow(body, 1);
        _root.Children.Add(body);
        Content = _root;

        // ---- screens (factories run now: the window is opening)
        foreach (var registration in _registry.Registrations)
        {
            var screen = _registry.Create(registration);
            var entry = new ScreenEntry(registration, screen, RailItem(screen, registration.AtBottom));
            _entries.Add(entry);
            _rail.Items.Add(entry.RailItem);
            screen.AttentionChanged += () => UpdateRailItem(entry);
        }
        for (int i = 0; i < _entries.Count; i++) UpdateRailItem(_entries[i]);
        _rail.SelectionChanged += (_, _) =>
        {
            if (_syncingRail || _rail.SelectedIndex < 0) return;
            Navigate(_rail.SelectedIndex);
        };

        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        _history.Changed += UpdateHistoryButtons;
        _settings.GatePendingChanged += OnGatePendingChanged;
        UpdateHistoryButtons();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty) OnWindowStateChanged();
            else if (e.Property == ClientSizeProperty) OnClientSizeChanged();
            else if (e.Property == OffScreenMarginProperty) _root.Margin = OffScreenMargin;
        };
        Opened += (_, _) => OnOpened();
        Closed += (_, _) => OnClosed();
    }

    // ------------------------------------------------------------------ what the host and the harness see

    public nint Hwnd => TryGetPlatformHandle()?.Handle ?? 0;

    public SettingsHistory History => _history;

    public ScreenContext Context => _context;

    public Control TopBar { get; }

    public TextBlock VersionText { get; }

    public ListBox Rail => _rail;

    public Button UndoButton => _undo;

    public Button RedoButton => _redo;

    public Button MinimizeButton => _minimize;

    public Button MaximizeButton => _maximize;

    public Button CloseButton => _close;

    public Border DragArea => _dragArea;

    public IReadOnlyList<IScreen> ScreenList => _entries.Select(e => e.Screen).ToList();

    public IScreen? CurrentScreen => _current?.Screen;

    /// <summary>The view of a screen once visited (harness).</summary>
    public Control? ViewOf(string screenId) => _entries.FirstOrDefault(e => e.Screen.Id == screenId)?.View;

    public bool IsRailDotShown(string screenId) => Entry(screenId).Dot.IsVisible;

    public string? RailToolTip(string screenId) => ToolTip.GetTip(Entry(screenId).RailItem) as string;

    /// <summary>When the window was asked to open (<see cref="Timing.Now"/>), for <c>settings_open_ms</c>.</summary>
    public long OpenRequestedAt { get; set; }

    /// <summary>The first frame has been drawn and the window uncloaked (<see cref="Timing.Now"/>), or 0.</summary>
    public long FirstFramePresentedAt { get; private set; }

    /// <summary>DWM still had the window cloaked when it opened (it is shown only after its first frame).</summary>
    public bool WasCloakedWhenOpened { get; private set; }

    /// <summary>Raised on the UI thread once the first frame is on screen.</summary>
    public event Action? FirstFramePresented;

    /// <summary>Raised after a screen became visible: its id and whether this was its first visit.</summary>
    public event Action<string, bool>? ScreenShown;

    /// <summary>Called by the host right after construction: the window stays invisible until its first frame.</summary>
    public void CloakUntilFirstFrame()
    {
        if (Hwnd != 0) Dwm.Cloak(Hwnd, true);
    }

    // ------------------------------------------------------------------ navigation

    /// <summary>Shows the screen at a rail index (its view is built on the first visit).</summary>
    public void Navigate(int index)
    {
        if (index < 0 || index >= _entries.Count) return;
        var e = _entries[index];
        if (ReferenceEquals(_current, e)) return;
        bool firstVisit = e.View == null;
        if (_current != null)
        {
            _current.Screen.OnDeactivated();
            if (_current.View != null) _current.View.IsVisible = false;
        }
        if (e.View == null)
        {
            e.View = e.Screen.CreateView(_context);
            _content.Children.Add(e.View);
        }
        e.View.IsVisible = true;
        if (e.View is PageView pv) pv.ApplyWindowWidth(ClientSize.Width);
        _current = e;
        SyncRail(index);
        e.Screen.OnActivated();
        FadeIn(e.View);
        ScreenShown?.Invoke(e.Screen.Id, firstVisit);
    }

    public bool Navigate(string screenId)
    {
        int i = _entries.FindIndex(e => string.Equals(e.Screen.Id, screenId, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        Navigate(i);
        return true;
    }

    /// <summary>
    /// A deep link (docs/SETTINGS.md 2.4): <c>screen</c> or <c>screen#key</c> (a setting key or a section id). Opens the
    /// screen, scrolls to the row, flashes its card and focuses its control. An unknown screen or key opens the first
    /// screen and logs a warning; null opens <paramref name="fallbackScreen"/> (the last one, from state.json).
    /// </summary>
    public bool OpenLink(string? link, string? fallbackScreen = null)
    {
        if (_entries.Count == 0) return false;
        if (string.IsNullOrWhiteSpace(link))
        {
            if (fallbackScreen == null || !Navigate(fallbackScreen)) Navigate(0);
            return true;
        }
        var (screenId, key) = SettingsLink.Parse(link);
        if (!Navigate(screenId))
        {
            Log.Warn($"main window: no screen '{screenId}' (deep link '{link}'); opening the first screen");
            Navigate(0);
            return false;
        }
        if (key == null) return true;
        if (_current?.Screen is ISettingsScreen s && s.Contains(key) && s.Reveal(key, focus: true, flash: true)) return true;
        Log.Warn($"main window: the screen '{screenId}' has no row or section '{key}'; opening the first screen");
        Navigate(0);
        return false;
    }

    // ------------------------------------------------------------------ undo and redo (docs/SETTINGS.md 4.4)

    public Task<HistoryResult> UndoAsync() => StepAsync(undo: true);

    public Task<HistoryResult> RedoAsync() => StepAsync(undo: false);

    /// <summary>Whether an undo or redo that did not complete at once is running (every row takes no input meanwhile).</summary>
    public bool IsHistoryStepPending => _historyStep.IsSet;

    private async Task<HistoryResult> StepAsync(bool undo)
    {
        if (_settings.IsGatePending || _historyStep.IsSet) return AfterHistory(HistoryResult.Busy);
        var step = undo ? _history.UndoAsync() : _history.RedoAsync();
        if (step.IsCompleted) return AfterHistory(step.Result);
        // It waits for a gate: no row takes input until it lands (the history is right either way, but the window
        // should not invite a change meanwhile). A step that completes at once never disables anything, so the focus
        // stays where it is.
        _historyStep.Set(true);
        UpdateHistoryButtons();
        HistoryResult r;
        try
        {
            r = await step;
        }
        finally
        {
            _historyStep.Set(false);
            UpdateHistoryButtons();
        }
        return AfterHistory(r);
    }

    /// <summary>After an undo or redo the screen with that row is shown and the row's control gets the focus; a
    /// refusal is shown under the row.</summary>
    private HistoryResult AfterHistory(HistoryResult r)
    {
        if (r.Key is not { } key) return r;
        int index = _entries.FindIndex(e => e.Screen is ISettingsScreen s && s.Contains(key.Path));
        if (index < 0) return r;
        Navigate(index);
        var screen = (ISettingsScreen)_entries[index].Screen;
        screen.Reveal(key.Path, focus: true, flash: false);
        if (!r.Applied && r.Error != null) screen.ShowRefusal(key.Path, r.Error);
        return r;
    }

    private void UpdateHistoryButtons()
    {
        // The counts, not CanUndo / CanRedo: the history is busy for a moment during every step, also one that completes
        // at once, and a focused Undo button that disables itself for that moment loses the focus. A step that waits sets
        // _historyStep, which disables both.
        bool pending = _settings.IsGatePending || _historyStep.IsSet;
        _undo.IsEnabled = _history.UndoCount > 0 && !pending;
        _redo.IsEnabled = _history.RedoCount > 0 && !pending;
    }

    private void OnGatePendingChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnGatePendingChanged);
            return;
        }
        UpdateHistoryButtons();
    }

    // ------------------------------------------------------------------ keyboard (docs/SETTINGS.md 2.4)

    /// <summary>
    /// The window-level shortcuts, from the tunnel handler of real key presses and from the harness: Alt+1 to Alt+9,
    /// Ctrl+Z, Ctrl+Y and Ctrl+Shift+Z (not inside a text box). A recording control has priority. True when handled.
    /// </summary>
    public bool HandleShortcut(Key key, PhysicalKey physical, KeyModifiers modifiers)
    {
        var focused = FocusManager?.GetFocusedElement();
        bool inTextBox = focused is TextBox;
        bool recording = focused is Visual v && v.GetSelfAndVisualAncestors().OfType<IKeyRecorder>().Any(r => r.IsRecordingKeys);
        var (command, index) = ShellKeys.Route(key, physical, modifiers, inTextBox, recording, _entries.Count);
        switch (command)
        {
            case ShellCommand.Screen:
                Navigate(index);
                _entries[index].RailItem.Focus(NavigationMethod.Directional);
                return true;
            case ShellCommand.Undo:
                if (_undo.IsEnabled) _ = UndoAsync();
                return true;
            case ShellCommand.Redo:
                if (_redo.IsEnabled) _ = RedoAsync();
                return true;
            default:
                return false;
        }
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (HandleShortcut(e.Key, e.PhysicalKey, e.KeyModifiers)) e.Handled = true;
    }

    // ------------------------------------------------------------------ caption buttons and window state

    /// <summary>The maximise button's action (also the harness's entry point).</summary>
    public void ToggleMaximized() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>The size of the normal (not maximised) window, for state.json.</summary>
    public Size NormalSize => _normalSize;

    /// <summary>
    /// Settings asked for while the window is open (the tray, a second launch, a toast action): a minimised window comes
    /// back as it was before (normal or maximised), then it asks to be the foreground window; if Windows refuses (the
    /// foreground lock), its taskbar button flashes until the person switches to it. Nothing is forced: no
    /// AttachThreadInput, no synthetic input. The host calls it only for a person, never in an automated run (harness
    /// processes never activate a window).
    /// </summary>
    public void BringForward()
    {
        RestoreFromMinimized();
        ComeToFront();
    }

    /// <summary>
    /// A minimised window comes back as it was before it was minimised: normal or maximised. For a person through the
    /// window state (Windows restores and activates it); with <paramref name="activate"/> false (the harness, on a
    /// cloaked window) with a show command that activates nothing.
    /// </summary>
    public void RestoreFromMinimized(bool activate = true)
    {
        if (WindowState != WindowState.Minimized) return;
        if (activate) WindowState = _restoreState;
        else Dwm.RestoreWithoutActivating(Hwnd);
    }

    /// <summary>The window state a minimised window returns to (harness).</summary>
    public WindowState RestoreState => _restoreState;

    /// <summary>Asks for the foreground, or flashes the taskbar button when Windows refuses. Only for a person.</summary>
    public void ComeToFront()
    {
        bool front = Dwm.BringToFrontOrFlash(Hwnd);
        Log.Info(front ? "main window: brought to the front" : "main window: Windows kept another window in front; the taskbar button flashes until Settings is chosen");
    }

    private void OnWindowStateChanged()
    {
        if (WindowState != WindowState.Minimized) _restoreState = WindowState;
        bool max = WindowState == WindowState.Maximized;
        _maximizeGlyph.Text = max ? "" : "";
        ToolTip.SetTip(_maximize, max ? "Restore down" : "Maximize");
    }

    private void OnClientSizeChanged()
    {
        if (WindowState == WindowState.Normal && IsVisible) _normalSize = ClientSize;
        if (_current?.View is PageView pv) pv.ApplyWindowWidth(ClientSize.Width);
    }

    // ------------------------------------------------------------------ first frame, close

    /// <summary>How long the window waits for its first frame before it uncloaks anyway (and logs why).</summary>
    public static readonly TimeSpan FirstFrameFallback = TimeSpan.FromSeconds(1);

    /// <summary>Harness only: the rendered frame is ignored, as if it never arrived, so the fallback can be checked.</summary>
    public bool IgnoreRenderedFrameForHarness { get; set; }

    /// <summary>Why the window was uncloaked: "frame" (its first frame was drawn) or "fallback" (none came within
    /// <see cref="FirstFrameFallback"/>); null while it is still cloaked.</summary>
    public string? UncloakedBy { get; private set; }

    private void OnOpened()
    {
        WasCloakedWhenOpened = Hwnd != 0 && Dwm.GetCloaked(Hwnd) != 0;
        Dwm.SetImmersiveDarkMode(Hwnd, ActualThemeVariant == ThemeVariant.Dark);
        ActualThemeVariantChanged += (_, _) => Dwm.SetImmersiveDarkMode(Hwnd, ActualThemeVariant == ThemeVariant.Dark);
        // A window whose first frame never arrives (a render failure, a lost device) must not stay invisible.
        _firstFrameFallback = DispatcherTimer.RunOnce(() =>
        {
            if (_firstFrameSeen) return;
            Log.Warn($"main window: no frame was drawn within {FirstFrameFallback.TotalSeconds:F0} s of opening; showing it anyway");
            OnFirstFrame("fallback");
        }, FirstFrameFallback);
        Dispatcher.UIThread.Post(WaitForFirstFrame, DispatcherPriority.Render);
    }

    private void WaitForFirstFrame()
    {
        if (IgnoreRenderedFrameForHarness) return;
        var compositor = ElementComposition.GetElementVisual(this)?.Compositor;
        if (compositor == null)
        {
            OnFirstFrame("frame");
            return;
        }
        compositor.RequestCompositionBatchCommitAsync().Rendered.ContinueWith(_ => Dispatcher.UIThread.Post(() => OnFirstFrame("frame"), DispatcherPriority.Send),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void OnFirstFrame(string by)
    {
        if (_firstFrameSeen || Hwnd == 0) return;
        _firstFrameSeen = true;
        _firstFrameFallback?.Dispose();
        UncloakedBy = by;
        Dwm.Cloak(Hwnd, false);
        Dwm.Flush();
        FirstFramePresentedAt = Timing.Now;
        if (OpenRequestedAt != 0) Log.Info($"main window: {(by == "frame" ? "first frame" : "shown without a frame")} on screen {Timing.Ms(OpenRequestedAt, FirstFramePresentedAt):F1} ms after the open request");
        FirstFramePresented?.Invoke();
    }

    /// <summary>Completes when the next frame (everything invalidated so far) has been rendered.</summary>
    public Task NextFrameAsync()
    {
        var compositor = ElementComposition.GetElementVisual(this)?.Compositor;
        return compositor == null ? Task.CompletedTask : compositor.RequestCompositionBatchCommitAsync().Rendered;
    }

    /// <summary>What state.json keeps of this window (docs/SETTINGS.md 3.5).</summary>
    public MainWindowState CurrentState => new() { LastScreen = _current?.Screen.Id, Width = _normalSize.Width, Height = _normalSize.Height };

    private void OnClosed()
    {
        _firstFrameFallback?.Dispose();
        _history.Changed -= UpdateHistoryButtons;
        _settings.GatePendingChanged -= OnGatePendingChanged;
        foreach (var e in _entries)
        {
            try
            {
                e.Screen.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warn($"main window: disposing the screen '{e.Screen.Id}' failed", ex);
            }
        }
        _entries.Clear();
        _history.Clear();
        IsClosed = true;
    }

    /// <summary>The window has closed and disposed its screens (harness).</summary>
    public bool IsClosed { get; private set; }

    // ------------------------------------------------------------------ building

    private static Button HistoryButton(string glyph, string tip)
    {
        var b = new Button { Classes = { "icon", "history" }, Content = new TextBlock { Text = glyph, Classes = { "iconGlyph" } }, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(b, tip);
        Avalonia.Automation.AutomationProperties.SetName(b, tip);
        WindowDecorationProperties.SetElementRole(b, Avalonia.Input.WindowDecorationsElementRole.User);
        return b;
    }

    private static Button CaptionButton(string glyph, string tip, Avalonia.Input.WindowDecorationsElementRole role)
    {
        var b = new Button { Classes = { "caption" }, Content = new TextBlock { Text = glyph } };
        ToolTip.SetTip(b, tip);
        Avalonia.Automation.AutomationProperties.SetName(b, tip);
        WindowDecorationProperties.SetElementRole(b, role);
        return b;
    }

    private static RailEntryItem RailItem(IScreen screen, bool atBottom)
    {
        var glyph = new TextBlock { Text = screen.Glyph, Classes = { "railGlyph" } };
        var dot = new Ellipse { Width = 12, Height = 12, StrokeThickness = 2, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -3, -7, 0) };
        Ui.Bind(dot, Shape.StrokeProperty, "Bg1");
        var glyphHost = new Panel { HorizontalAlignment = HorizontalAlignment.Center, Children = { glyph, dot } };
        var label = new TextBlock { Text = screen.Title.ToUpperInvariant(), Classes = { "railLabel" }, TextTrimming = TextTrimming.CharacterEllipsis };
        var item = new ListBoxItem
        {
            Content = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), Children = { glyphHost, label } },
        };
        if (atBottom) item.Classes.Add("bottom");
        Avalonia.Automation.AutomationProperties.SetName(item, screen.Title);
        return new RailEntryItem(item, dot);
    }

    private void UpdateRailItem(ScreenEntry e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => UpdateRailItem(e));
            return;
        }
        int index = _entries.IndexOf(e);
        var a = e.Screen.Attention;
        e.Dot.IsVisible = !a.IsNone;
        Ui.Bind(e.Dot, Shape.FillProperty, a.Level == AttentionLevel.Error ? "Error" : "Warning");
        var shortcut = ShellKeys.ShortcutFor(index);
        var tip = shortcut == null ? e.Screen.Title : $"{e.Screen.Title} ({shortcut})";
        if (!a.IsNone) tip += Environment.NewLine + a.Reason;
        ToolTip.SetTip(e.RailItem, tip);
        // Not by colour or a tooltip alone: a screen reader reads the reason with the item.
        Avalonia.Automation.AutomationProperties.SetHelpText(e.RailItem, a.Describe());
    }

    private void UpdateRailChevrons(RailPanel panel)
    {
        _railUp.IsVisible = panel.HiddenAbove > 0;
        _railDown.IsVisible = panel.HiddenBelow > 0;
        _railDown.Margin = new Thickness(0, 0, 6, RailBottomMargin + panel.BottomHeight - 2);
    }

    /// <summary>The rail item's automation help text (harness): the attention in words, or null.</summary>
    public string? RailHelpText(string screenId) => Avalonia.Automation.AutomationProperties.GetHelpText(Entry(screenId).RailItem);

    /// <summary>The rail's own items panel (harness: the overflow when more screens are registered than fit).</summary>
    public RailPanel? RailItems => _rail.ItemsPanelRoot as RailPanel;

    /// <summary>The rail item of a screen (harness).</summary>
    public ListBoxItem RailItemOf(string screenId) => Entry(screenId).RailItem;
    private void SyncRail(int index)
    {
        _syncingRail = true;
        try
        {
            _rail.SelectedIndex = index;
        }
        finally
        {
            _syncingRail = false;
        }
    }

    private void FadeIn(Control view)
    {
        view.Transitions = null;
        if (_services.ReducedMotion)
        {
            view.Opacity = 1;
            view.RenderTransform = null;
            return;
        }
        view.Opacity = 0;
        view.RenderTransform = TransformOperations.Parse("translateY(4px)");
        Dispatcher.UIThread.Post(() =>
        {
            view.Transitions =
            [
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromSeconds(FadeSeconds) },
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromSeconds(FadeSeconds) },
            ];
            view.Opacity = 1;
            view.RenderTransform = TransformOperations.Parse("translateY(0px)");
        }, DispatcherPriority.Render);
    }

    private ScreenEntry Entry(string screenId) => _entries.First(e => e.Screen.Id == screenId);

    /// <summary>
    /// Window-scoped resources (docs/SETTINGS.md 5.1, 5.3): Fluent keys this window's controls use, pointed at the
    /// application's own token brushes (so an accent change stays live), and the geometry of the slider, the scroll
    /// bar and the inputs' focus ring. Not application resources: no other window resolves them.
    /// </summary>
    private static void AddResources(IResourceDictionary resources)
    {
        var theme = App.Theme;
        foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            var d = new ResourceDictionary();
            SolidColorBrush B(string token) => theme.Brush(variant, token);
            foreach (var k in new[] { "ToggleSwitchFillOff", "ToggleSwitchFillOffPointerOver", "ToggleSwitchFillOffPressed", "ToggleSwitchStrokeOff", "ToggleSwitchStrokeOffPointerOver", "ToggleSwitchStrokeOffPressed" })
                d[k] = B("SwitchTrackOff");
            foreach (var k in new[] { "ToggleSwitchKnobFillOff", "ToggleSwitchKnobFillOffPointerOver", "ToggleSwitchKnobFillOffPressed" })
                d[k] = B("SwitchKnobOff");
            // Inputs are a step below the card in dark (Bg1 on Bg3) and a step above it in light (Bg2, white, on Bg3):
            // Bg1 on Bg3 in light is about 1.07:1, and the fields looked disabled.
            string input = variant == ThemeVariant.Light ? "Bg2" : "Bg1";
            foreach (var k in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused" })
                d[k] = B(input);
            d["TextControlBorderBrush"] = B("Line");
            d["TextControlBorderBrushPointerOver"] = B("Line2");
            d["TextControlBorderBrushFocused"] = B("Accent");
            d["TextControlForeground"] = B("TextPrimary");
            d["TextControlForegroundPointerOver"] = B("TextPrimary");
            d["TextControlForegroundFocused"] = B("TextPrimary");
            d["TextControlPlaceholderForeground"] = B("TextSecondary");
            // A row that is off is at 45 % opacity, and a row that takes no input for a moment (its commit, an undo) is
            // not dimmed at all (docs/SETTINGS.md 5.3): inputs, switches and sliders keep their own look when disabled
            // (Fluent's grey fills would dim them twice, or flash for the moment a commit takes).
            d["TextControlBackgroundDisabled"] = B(input);
            d["TextControlBorderBrushDisabled"] = B("Line");
            d["TextControlForegroundDisabled"] = B("TextPrimary");
            d["TextControlPlaceholderForegroundDisabled"] = B("TextSecondary");
            d["ToggleSwitchFillOnDisabled"] = B("Accent");
            d["ToggleSwitchStrokeOnDisabled"] = B("Accent");
            d["ToggleSwitchKnobFillOnDisabled"] = B("TextOnAccent");
            d["ToggleSwitchFillOffDisabled"] = B("SwitchTrackOff");
            d["ToggleSwitchStrokeOffDisabled"] = B("SwitchTrackOff");
            d["ToggleSwitchKnobFillOffDisabled"] = B("SwitchKnobOff");
            d["SliderTrackFillDisabled"] = B("Line2");
            d["SliderTrackValueFillDisabled"] = B("Accent");
            d["SliderThumbBackgroundDisabled"] = B("Accent");
            d["SliderContainerBackgroundDisabled"] = Brushes.Transparent;
            // A button disabled in a row that takes input (Clear at the default chord, Retry now while it retries) reads
            // as disabled: no fill, the Line border, the faint text token; an accent button the same, not a bold neutral
            // one. Inside a row that takes no input, buttons keep their look (ShellStyles: Border.row.inert).
            foreach (var prefix in new[] { "Button", "AccentButton" })
            {
                d[prefix + "BackgroundDisabled"] = Brushes.Transparent;
                d[prefix + "BorderBrushDisabled"] = B("Line");
                d[prefix + "ForegroundDisabled"] = B("TextFaint");
            }
            d["SliderTrackFill"] = B("Line2");
            d["SliderTrackFillPointerOver"] = B("Line2");
            d["SliderTrackFillPressed"] = B("Line2");
            d["ScrollBarPanningThumbBackground"] = B("ScrollThumb");
            d["ScrollBarThumbFillPointerOver"] = B("Accent");
            d["ScrollBarThumbFillPressed"] = B("Accent");
            var palette = theme.For(variant);
            d["ScrollBarThumbBackgroundColor"] = palette.ScrollThumb;
            d["ScrollBarPanningThumbBackgroundColor"] = palette.ScrollThumb;
            d["InputFocusRing"] = new BoxShadows(new BoxShadow { Spread = 3, Color = palette.AccentRing });
            resources.ThemeDictionaries[variant] = d;
        }
        resources["ScrollBarSize"] = 10.0;
        resources["SliderTrackThemeHeight"] = 4.0;
        resources["SliderHorizontalThumbWidth"] = 16.0;
        resources["SliderHorizontalThumbHeight"] = 16.0;
        resources["SliderThumbCornerRadius"] = new CornerRadius(8);
        resources["TextControlThemeMinHeight"] = 34.0;
    }

    private sealed record RailEntryItem(ListBoxItem Item, Ellipse Dot);

    private sealed class ScreenEntry(ScreenRegistration registration, IScreen screen, RailEntryItem rail)
    {
        public ScreenRegistration Registration { get; } = registration;

        public IScreen Screen { get; } = screen;

        public ListBoxItem RailItem { get; } = rail.Item;

        public Ellipse Dot { get; } = rail.Dot;

        public Control? View { get; set; }
    }
}

/// <summary>
/// The rail's items panel: the screens in rail order from the top, those registered <c>AtBottom</c> (Status) pinned to
/// the bottom, in one list (one Tab stop). When more screens are registered than fit (about seven at the minimum window
/// height), the top group scrolls by whole items above the pinned bottom group: the wheel over the rail, and the list's
/// own bring-into-view (arrow keys, Alt+digit, a deep link) reveal the others, and a small chevron marks each side
/// where items are hidden. Items out of view are arranged outside the panel, where the list clips them.
/// </summary>
internal sealed class RailPanel : Panel
{
    private int _first;
    private RailLayout.Result _layout = RailLayout.Result.Empty;

    public RailPanel()
    {
        AddHandler(RequestBringIntoViewEvent, OnRequestBringIntoView);
        AddHandler(PointerWheelChangedEvent, OnWheel);
    }

    /// <summary>Top items scrolled out above (harness).</summary>
    public int HiddenAbove => _layout.HiddenAbove;

    /// <summary>Top items that do not fit below the visible ones (harness).</summary>
    public int HiddenBelow => _layout.HiddenBelow;

    /// <summary>Scrolls the top group by whole items (the wheel; harness).</summary>
    public void ScrollBy(int items)
    {
        _first = Math.Max(0, _first + items);
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = 0, h = 0;
        foreach (var c in Children)
        {
            c.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            w = Math.Max(w, c.DesiredSize.Width);
            h += c.DesiredSize.Height;
        }
        // Never taller than the rail: the bottom group stays pinned and the top group scrolls instead.
        return new Size(w, double.IsInfinity(availableSize.Height) ? h : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = Children.ToList();
        _layout = RailLayout.Place(children.Select(c => c.DesiredSize.Height).ToList(), children.Select(c => c.Classes.Contains("bottom")).ToList(), finalSize.Height, _first);
        _first = _layout.First;
        for (int i = 0; i < children.Count; i++)
        {
            double h = children[i].DesiredSize.Height;
            double y = _layout.Tops[i] ?? (i < _layout.First && !_layout.IsBottom[i] ? -h - 8 : finalSize.Height + 8);
            children[i].Arrange(new Rect(0, y, finalSize.Width, h));
        }
        // Panel.Render is sealed in Avalonia 12: the window draws the chevrons over the rail.
        OverflowChanged?.Invoke();
        return finalSize;
    }

    /// <summary>The height of the pinned bottom group (the window puts the lower chevron above it).</summary>
    public double BottomHeight => Math.Max(0, Bounds.Height - _layout.TopRoom);

    /// <summary>Raised when <see cref="HiddenAbove"/>, <see cref="HiddenBelow"/> or <see cref="BottomHeight"/> may have changed.</summary>
    public event Action? OverflowChanged;

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_layout.HiddenAbove == 0 && _layout.HiddenBelow == 0) return;
        ScrollBy(e.Delta.Y > 0 ? -1 : e.Delta.Y < 0 ? 1 : 0);
        e.Handled = true;
    }

    private void OnRequestBringIntoView(object? sender, RequestBringIntoViewEventArgs e)
    {
        // The list scrolls its selected item into view this way (the rail's scroll viewer is off): show it.
        if (e.TargetObject is not Visual target) return;
        var children = Children.ToList();
        int index = children.FindIndex(c => c == target || c.IsVisualAncestorOf(target));
        if (index < 0) return;
        int first = RailLayout.FirstToShow(children.Select(c => c.DesiredSize.Height).ToList(), children.Select(c => c.Classes.Contains("bottom")).ToList(), Bounds.Height, _first, index);
        if (first != _first)
        {
            _first = first;
            InvalidateArrange();
        }
        e.Handled = true;
    }
}

/// <summary>The rail's arrangement (pure, unit-tested): the bottom group pinned, the top group from a first item, by
/// whole items.</summary>
internal static class RailLayout
{
    /// <param name="Tops">Each item's top, or null when it is out of view.</param>
    /// <param name="TopRoom">The height left for the top group above the bottom group.</param>
    internal sealed record Result(IReadOnlyList<double?> Tops, IReadOnlyList<bool> IsBottom, int First, int HiddenAbove, int HiddenBelow, double TopRoom)
    {
        public static Result Empty { get; } = new([], [], 0, 0, 0, 0);
    }

    public static Result Place(IReadOnlyList<double> heights, IReadOnlyList<bool> isBottom, double height, int first)
    {
        ArgumentNullException.ThrowIfNull(heights);
        ArgumentNullException.ThrowIfNull(isBottom);
        var tops = new double?[heights.Count];
        var topItems = Enumerable.Range(0, heights.Count).Where(i => !isBottom[i]).ToList();
        var bottomItems = Enumerable.Range(0, heights.Count).Where(i => isBottom[i]).ToList();
        double bottomHeight = bottomItems.Sum(i => heights[i]);
        double room = Math.Max(0, height - bottomHeight);

        // The last first item that still fills the room: scrolling never leaves empty space under the top group.
        int fitFromEnd = 0;
        double used = 0;
        for (int k = topItems.Count - 1; k >= 0; k--)
        {
            if (used + heights[topItems[k]] > room + 0.5) break;
            used += heights[topItems[k]];
            fitFromEnd++;
        }
        int maxFirst = Math.Max(0, topItems.Count - fitFromEnd);
        first = Math.Clamp(first, 0, maxFirst);

        double y = 0;
        int below = 0;
        for (int k = 0; k < topItems.Count; k++)
        {
            int i = topItems[k];
            if (k < first) continue;
            if (y + heights[i] <= room + 0.5)
            {
                tops[i] = y;
                y += heights[i];
            }
            else
            {
                below++;
            }
        }
        // The bottom group from the bottom up, never above the top of the rail.
        double b = height;
        for (int k = bottomItems.Count - 1; k >= 0; k--)
        {
            int i = bottomItems[k];
            b -= heights[i];
            tops[i] = Math.Max(0, b);
        }
        return new Result(tops, isBottom, first, first, below, room);
    }

    /// <summary>The first item to show so that <paramref name="index"/> is in view, moving as little as it can.</summary>
    public static int FirstToShow(IReadOnlyList<double> heights, IReadOnlyList<bool> isBottom, double height, int first, int index)
    {
        ArgumentNullException.ThrowIfNull(heights);
        ArgumentNullException.ThrowIfNull(isBottom);
        if (index < 0 || index >= heights.Count || isBottom[index]) return first;
        var topItems = Enumerable.Range(0, heights.Count).Where(i => !isBottom[i]).ToList();
        int k = topItems.IndexOf(index);
        var placed = Place(heights, isBottom, height, first);
        if (placed.Tops[index] != null) return placed.First;
        if (k < placed.First) return k;
        // Below the view: the smallest first item that shows it at the bottom of the room.
        double room = placed.TopRoom;
        double used = 0;
        int f = k;
        while (f >= 0 && used + heights[topItems[f]] <= room + 0.5)
        {
            used += heights[topItems[f]];
            f--;
        }
        return Math.Min(k, f + 1);
    }
}

/// <summary>
/// The window's decorations theme: a template with no content, so Avalonia draws no title bar and no caption buttons
/// of its own over the client area (they are the top bar's). A null template is not enough: it is ignored and the
/// Fluent one stays (FRICTION P10-2).
/// </summary>
internal sealed class NoDrawnDecorations : IWindowDrawnDecorationsTemplate
{
    public static ControlTheme Theme { get; } = new(typeof(WindowDrawnDecorations))
    {
        Setters = { new Setter(WindowDrawnDecorations.TemplateProperty, new NoDrawnDecorations()) },
    };

    public Avalonia.Controls.Templates.TemplateResult<WindowDrawnDecorationsContent> Build() => new(new WindowDrawnDecorationsContent(), new NameScope());

    object? ITemplate.Build() => Build();
}
