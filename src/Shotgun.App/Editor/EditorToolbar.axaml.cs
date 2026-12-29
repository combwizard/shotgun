using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Shotgun.App.Theme;
using Shotgun.Core.Editor;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Editor;

/// <summary>
/// The floating toolbar attached to the editor (V1.md 1.4): solid <c>Overlay</c> fill with a <c>Line2</c> border
/// (docs/SETTINGS.md 5), Segoe Fluent Icons, hover / pressed / selected states in the derived accent states, tooltips
/// with shortcuts. Tool buttons come from the <see cref="EditorToolRegistry"/>, the palette from
/// <see cref="EditorPalette"/>. The window never takes activation (WS_EX_NOACTIVATE), so clicking it leaves focus,
/// the IME and the text caret in the editor.
/// </summary>
public sealed partial class EditorToolbar : Window
{
    private readonly Dictionary<IEditorTool, ToggleButton> _toolButtons = [];
    private readonly List<(string Key, Button Button, Ellipse Ring, Ellipse Fill)> _swatches = [];
    private readonly List<(StrokeSize Size, ToggleButton Button)> _strokes = [];
    private Core.Geometry.PxPoint _gripStartCursor;
    private PixelPoint _gripStartWindow;
    private bool _gripping;
    private readonly StackPanel _promptRow;
    private readonly TextBlock _promptHint;
    private IEditorTool? _regionTool;
    private object? _regionToolTip;

    public EditorToolbar() : this(new EditorToolRegistry()) { }

    internal EditorToolbar(EditorToolRegistry tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        InitializeComponent();
        // The parked toolbar stays shown (cloaked, off-screen): keep it out of Alt+Tab.
        Shell.ToolWindows.Pin(this);
        foreach (var tool in tools.Tools) AddTool(tool);
        for (int i = 0; i < EditorPalette.Keys.Count; i++) AddSwatch(EditorPalette.Keys[i], EditorPalette.Names[i]);
        AddStroke(StrokeSize.Small, 4, "Thin (1)");
        AddStroke(StrokeSize.Medium, 7, "Medium (2)");
        AddStroke(StrokeSize.Large, 11, "Thick (3)");

        UndoButton.Click += (_, _) => UndoRequested?.Invoke();
        RedoButton.Click += (_, _) => RedoRequested?.Invoke();
        ZoomButton.Click += (_, _) => ZoomToggleRequested?.Invoke();
        CopyButton.Click += (_, _) => CommandInvoked?.Invoke(EditorCommand.Copy);
        SaveButton.Click += (_, _) => CommandInvoked?.Invoke(EditorCommand.Save);
        DoneButton.Click += (_, _) => CommandInvoked?.Invoke(EditorCommand.Done);
        CloseButton.Click += (_, _) => CommandInvoked?.Invoke(EditorCommand.Close);

        // Screen readers: every icon-only control gets a name (the tooltips are not read as names).
        AutomationProperties.SetName(Grip, "Move the editor");
        AutomationProperties.SetName(UndoButton, "Undo");
        AutomationProperties.SetName(RedoButton, "Redo");
        AutomationProperties.SetName(ZoomButton, "Zoom: fit or 100 percent");
        UpdateCopyAndSaveTips();
        AutomationProperties.SetName(DoneButton, "Done");
        AutomationProperties.SetName(CloseButton, "Close");

        // The inline "Discard your edits?" question of the on-screen editor (V1.md 1.4.1); the editor window shows its own.
        _promptHint = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        _promptHint.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextSecondary"));
        var promptTitle = new TextBlock { Text = "Discard your edits?", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var keep = new Button { Content = "Keep editing", Classes = { "small" }, VerticalAlignment = VerticalAlignment.Center };
        var discard = new Button { Content = "Discard", Classes = { "small", "accent" }, MinWidth = 72, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        keep.Click += (_, _) => PromptKeep?.Invoke();
        discard.Click += (_, _) => PromptDiscard?.Invoke();
        _promptRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(18, 4, 4, 2), IsVisible = false, Children = { promptTitle, _promptHint, keep, discard } };
        Rows.Children.Add(_promptRow);

        Grip.PointerPressed += OnGripPressed;
        Grip.PointerMoved += OnGripMoved;
        Grip.PointerReleased += (_, e) =>
        {
            _gripping = false;
            e.Pointer.Capture(null);
        };
        Win32Properties.SetWindowCornerPreference(this, Win32Properties.WindowCornerPreference.Round);
        ActualThemeVariantChanged += (_, _) => ApplyFrameTheme();
    }

    internal event Action<EditorCommand>? CommandInvoked;

    internal event Action<IEditorTool>? ToolPicked;

    internal event Action<string>? ColorPicked;

    internal event Action<StrokeSize>? StrokePicked;

    internal event Action? UndoRequested;

    internal event Action? RedoRequested;

    internal event Action? ZoomToggleRequested;

    internal event Action<KeyEventArgs>? KeyForwarded;

    internal event Action<TextInputEventArgs>? TextForwarded;

    /// <summary>Raised while dragging the grip, with the new top-left of the editor (physical px).</summary>
    internal event Action<PixelPoint>? MoveRequested;

    /// <summary>The prompt's Keep editing / Discard buttons (on-screen editor).</summary>
    internal event Action? PromptKeep;

    internal event Action? PromptDiscard;

    // ------------------------------------------------------------------ on-screen mode (V1.md 1.4.1)

    /// <summary>The toolbar is on the frozen screen (the overlay) instead of under the editor window.</summary>
    internal bool IsOnScreen { get; private set; }

    /// <summary>
    /// On the frozen screen there is no window to move or zoom, so the grip and the zoom button go; Crop becomes
    /// Region (the region is the crop of the frozen frame); Copy and Save close the overlay. Back in the window,
    /// everything is as it was.
    /// </summary>
    internal void SetOnScreen(bool onScreen, IEditorTool? regionTool)
    {
        if (onScreen == IsOnScreen && ReferenceEquals(regionTool, _regionTool)) return;
        IsOnScreen = onScreen;
        Grip.IsVisible = !onScreen;
        ZoomButton.IsVisible = !onScreen;
        if (_regionTool != null && ButtonFor(_regionTool) is { } old)
        {
            ToolTip.SetTip(old, _regionToolTip);
            AutomationProperties.SetName(old, $"{_regionTool.DisplayName} tool");
        }
        _regionTool = onScreen ? regionTool : null;
        if (_regionTool != null && ButtonFor(_regionTool) is { } b)
        {
            _regionToolTip = ToolTip.GetTip(b);
            ToolTip.SetTip(b, Tip("Region", _regionTool.Shortcut.ToString(), "Drag, or click a window, to choose what is captured. Then drag inside to move it, handles to resize, double-click inside to start over"));
            AutomationProperties.SetName(b, "Region tool");
        }
        UpdateCopyAndSaveTips();
        ToolTip.SetTip(CloseButton, onScreen ? Tip("Close", "Esc", "Right-click does the same") : "Close (Esc)");
        HidePrompt();
    }

    /// <summary>Copy / Save / Done need a region on the screen; without one they are dimmed (the keys still take the hovered window).</summary>
    internal void SetOutputsEnabled(bool enabled)
    {
        CopyButton.IsEnabled = enabled;
        SaveButton.IsEnabled = enabled;
        DoneButton.IsEnabled = enabled;
    }

    internal bool IsPromptShown => _promptRow.IsVisible;

    internal string PromptHint => _promptHint.Text ?? "";

    internal void ShowPrompt(string hint)
    {
        _promptHint.Text = hint;
        _promptRow.IsVisible = true;
    }

    internal void HidePrompt() => _promptRow.IsVisible = false;

    /// <summary>Cloaks the toolbar and moves it off every monitor (no input can reach it); it stays "shown" (FRICTION P2-18).</summary>
    internal void Park()
    {
        var h = TryGetPlatformHandle()?.Handle ?? 0;
        if (h == 0 || !IsVisible)
        {
            Hide();
            return;
        }
        Dwm.Cloak(h, true);
        var wr = Dwm.GetWindowRect(h);
        Dwm.SetBounds(h, new Core.Geometry.PxRect(-32000, -32000, wr.Width, wr.Height), topmost: false);
    }

    internal Func<PixelPoint>? OwnerPosition { get; set; }

    internal bool AllowClose { get; set; }

    /// <summary>The button of a tool (harness and DPI checks).</summary>
    internal ToggleButton? ButtonFor(IEditorTool tool) => _toolButtons.GetValueOrDefault(tool);

    // ------------------------------------------------------------------ layout: one row, or two on narrow work areas

    /// <summary>Space kept free on each side of the toolbar inside the work area (DIP).</summary>
    public const double EdgeMargin = 8;

    /// <summary>Palette and stroke sizes are on a second row.</summary>
    internal bool IsCompact { get; private set; }

    /// <summary>The one-row layout does not fit a work area <paramref name="workAreaWidthDip"/> wide.</summary>
    internal bool NeedsCompact(double workAreaWidthDip) => FullWidth + 2 * EdgeMargin > workAreaWidthDip;

    /// <summary>One-row width, measured once (DIP widths do not depend on the monitor; keeps the editor open fast).</summary>
    internal double FullWidth => _fullWidth ??= MeasureWidth(compact: false);

    private double? _fullWidth;

    /// <summary>Picks the layout for a work area of this width (DIP). Returns true if the layout changed.</summary>
    internal bool FitTo(double workAreaWidthDip) => SetCompact(NeedsCompact(workAreaWidthDip));

    /// <summary>Width of the toolbar's content in a layout (DIP; the window adds its 1 px DWM border).</summary>
    internal double MeasureWidth(bool compact)
    {
        bool was = IsCompact;
        SetCompact(compact);
        Rows.InvalidateMeasure();
        var root = (Control)Content!;
        root.Measure(Size.Infinity);
        double w = root.DesiredSize.Width;
        SetCompact(was);
        return w;
    }

    /// <summary>Every command button, whichever row it is on (the layout check: nothing is lost in compact mode).</summary>
    internal IReadOnlyList<Control> AllCommands() =>
        [.. ToolsPanel.Children, .. SwatchPanel.Children, .. StrokePanel.Children, UndoButton, RedoButton, .. (IsOnScreen ? Array.Empty<Control>() : [ZoomButton]), CopyButton, SaveButton, DoneButton, CloseButton];

    /// <summary>
    /// In a layout, every command sits on a visible row (it and every parent up to the toolbar are visible). The
    /// layout is switched only for the check, without a render in between, and restored.
    /// </summary>
    internal bool AllCommandsShown(bool compact)
    {
        bool was = IsCompact;
        SetCompact(compact);
        bool ok = AllCommands().All(c =>
        {
            for (Control? x = c; x != null && x != Rows; x = x.Parent as Control)
            {
                if (!x.IsVisible) return false;
            }
            return c.Parent != null;
        });
        SetCompact(was);
        return ok;
    }

    internal bool SetCompact(bool compact)
    {
        if (compact == IsCompact) return false;
        if (compact)
        {
            Row1.Children.Remove(SwatchPanel);
            Row1.Children.Remove(SwatchDivider);
            Row1.Children.Remove(StrokePanel);
            Row1.Children.Remove(StrokeDivider);
            Row2.Children.Add(SwatchPanel);
            Row2.Children.Add(SwatchDivider);
            Row2.Children.Add(StrokePanel);
        }
        else
        {
            Row2.Children.Clear();
            int at = Row1.Children.IndexOf(ToolsDivider) + 1;
            Row1.Children.InsertRange(at, [SwatchPanel, SwatchDivider, StrokePanel, StrokeDivider]);
        }
        Row2.IsVisible = compact;
        IsCompact = compact;
        return true;
    }

    // ------------------------------------------------------------------ building

    private void AddTool(IEditorTool tool)
    {
        Control content;
        if (tool.Badge is { } badge)
        {
            var ring = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1.5),
                Child = new TextBlock
                {
                    Text = badge,
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, -1, 0, 0),
                },
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            content = ring;
        }
        else
        {
            content = new TextBlock
            {
                Text = tool.Glyph,
                Classes = { "glyph" },
                RenderTransform = tool.GlyphRotation != 0 ? new RotateTransform(tool.GlyphRotation) : null,
            };
        }
        var button = new ToggleButton { Classes = { "tool" }, Content = content };
        ToolTip.SetTip(button, Tip($"{tool.DisplayName}", tool.Shortcut.ToString(), tool.Hint));
        AutomationProperties.SetName(button, $"{tool.DisplayName} tool");
        AutomationProperties.SetAcceleratorKey(button, tool.Shortcut.ToString());
        button.Click += (_, _) => ToolPicked?.Invoke(tool);
        _toolButtons[tool] = button;
        ToolsPanel.Children.Add(button);
    }

    private void AddSwatch(string key, string name)
    {
        var ring = new Ellipse { Width = 22, Height = 22, StrokeThickness = 2, IsVisible = false };
        ring.Bind(Shape.StrokeProperty, this.GetResourceObservable("TextPrimary"));
        var fill = new Ellipse { Width = 16, Height = 16, StrokeThickness = 1 };
        fill.Bind(Shape.StrokeProperty, this.GetResourceObservable("SwatchStroke"));
        if (key != EditorPalette.AccentKey && Core.Editor.Argb.TryParse(key, out var c))
        {
            fill.Fill = new SolidColorBrush(Color.FromUInt32(c.Value));
        }
        var button = new Button
        {
            Classes = { "tool", "swatch" },
            Content = new Grid { Children = { ring, fill } },
        };
        string shortcut = $"Shift+{_swatches.Count + 1}";
        ToolTip.SetTip(button, Tip(name, shortcut, "Colour for new annotations and the selected one. [ and ] step through the colours"));
        AutomationProperties.SetName(button, $"Colour {name}");
        AutomationProperties.SetAcceleratorKey(button, shortcut);
        button.Click += (_, _) => ColorPicked?.Invoke(key);
        _swatches.Add((key, button, ring, fill));
        SwatchPanel.Children.Add(button);
    }

    private void AddStroke(StrokeSize size, double dot, string name)
    {
        var e = new Ellipse { Width = dot, Height = dot, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var button = new ToggleButton { Classes = { "tool", "stroke" }, Content = e };
        ToolTip.SetTip(button, Tip(name.Split(' ')[0], name.Split(' ')[1].Trim('(', ')'), "Line width, text size, step size, pixelate block"));
        AutomationProperties.SetName(button, $"Stroke {name.Split(' ')[0]}");
        AutomationProperties.SetAcceleratorKey(button, name.Split(' ')[1].Trim('(', ')'));
        button.Click += (_, _) => StrokePicked?.Invoke(size);
        _strokes.Add((size, button));
        StrokePanel.Children.Add(button);
    }

    /// <summary>A Windows 11 style tooltip: name, shortcut in a key cap, and an optional hint line.</summary>
    private static StackPanel Tip(string title, string? key, string? hint)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (!string.IsNullOrEmpty(key))
        {
            head.Children.Add(new Border
            {
                Classes = { "keycap" },
                Child = new TextBlock { Text = key, FontSize = 11 },
            });
        }
        var panel = new StackPanel { Spacing = 2, MaxWidth = 280 };
        panel.Children.Add(head);
        if (!string.IsNullOrEmpty(hint)) panel.Children.Add(new TextBlock { Text = hint, Classes = { "tiphint" }, TextWrapping = TextWrapping.Wrap });
        return panel;
    }

    /// <summary>The Done tooltip says what Done will do with the current output settings.</summary>
    internal string DoneTip { get; private set; } = "";

    /// <summary>What the Copy and Save buttons do with the current output settings (their tooltips and accessible names).</summary>
    internal string CopyTip { get; private set; } = "";

    internal string SaveTip { get; private set; } = "";

    private EditorOutputs _outputs = new(Copy: true, Save: true);

    /// <summary>The output settings the Done, Copy and Save tooltips follow.</summary>
    internal void SetOutputs(EditorOutputs outputs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        if (outputs != _outputs)
        {
            _outputs = outputs;
            UpdateCopyAndSaveTips();
        }
        SetDoneTip(outputs.Copy, outputs.Save);
    }

    private void UpdateCopyAndSaveTips()
    {
        const string closes = "The overlay cannot stay over the desktop, so it closes";
        bool copySaves = _outputs.CopyAlsoSaves, saveCopies = _outputs.SaveAlsoCopies;
        CopyTip = copySaves ? "Copy to clipboard and save to folder" : "Copy to clipboard";
        SaveTip = saveCopies ? "Save to folder and copy to clipboard" : "Save to folder";
        ToolTip.SetTip(CopyButton, IsOnScreen ? Tip(copySaves ? "Copy, save and close" : "Copy and close", "Ctrl+C", closes) : CopyTip + " (Ctrl+C)");
        ToolTip.SetTip(SaveButton, IsOnScreen ? Tip(saveCopies ? "Save, copy and close" : "Save and close", "Ctrl+S", closes) : SaveTip + " (Ctrl+S)");
        AutomationProperties.SetName(CopyButton, IsOnScreen ? CopyTip + " and close" : CopyTip);
        AutomationProperties.SetName(SaveButton, IsOnScreen ? SaveTip + " and close" : SaveTip);
    }

    private void SetDoneTip(bool copy, bool save)
    {
        string what = (copy, save) switch
        {
            (true, true) => "copy and save, then close",
            (true, false) => "copy to the clipboard, then close",
            (false, true) => "save to the folder, then close",
            _ => "close (copying and saving are off in Settings)",
        };
        if (what == DoneTip) return;
        DoneTip = what;
        ToolTip.SetTip(DoneButton, Tip("Done", "Enter", char.ToUpperInvariant(what[0]) + what[1..]));
    }

    /// <summary>Every control whose content is an icon, not text (harness: each must have an accessible name).</summary>
    internal IEnumerable<Control> IconOnlyControls()
    {
        yield return Grip;
        yield return UndoButton;
        yield return RedoButton;
        yield return CopyButton;
        yield return SaveButton;
        yield return DoneButton;
        yield return CloseButton;
        foreach (var b in _toolButtons.Values) yield return b;
        foreach (var s in _swatches) yield return s.Button;
        foreach (var s in _strokes) yield return s.Button;
    }

    // ------------------------------------------------------------------ state

    /// <summary>Reflects the controller's tool, style, undo state and the zoom.</summary>
    internal void Refresh(EditorController? c, double zoom, Color accent)
    {
        foreach (var (key, _, ring, fill) in _swatches)
        {
            if (key == EditorPalette.AccentKey) fill.Fill = new SolidColorBrush(accent);
            ring.IsVisible = c != null && c.ColorKey == key;
        }
        ZoomText.Text = $"{Math.Round(zoom * 100):0}%";
        if (c == null) return;
        foreach (var (tool, button) in _toolButtons) button.IsChecked = ReferenceEquals(tool, c.ActiveTool);
        foreach (var (size, button) in _strokes) button.IsChecked = size == c.Stroke;
        UndoButton.IsEnabled = c.CanUndo;
        RedoButton.IsEnabled = c.CanRedo;
        // Style controls that do not apply to the active tool (and no selection or text is there to restyle) are dimmed, still usable.
        var use = c.ActiveTool.StyleUse;
        bool target = c.Selection != null || c.TextEdit != null;
        SwatchPanel.Opacity = target || use.HasFlag(ToolStyleUse.Color) ? 1 : 0.45;
        StrokePanel.Opacity = target || use.HasFlag(ToolStyleUse.Stroke) ? 1 : 0.45;
    }

    /// <summary>
    /// The accent sample sheets (--selftest-theme): shows a tool, a stroke size and a colour as selected without an
    /// editor session. The next session's <see cref="Refresh"/> sets every state again.
    /// </summary>
    internal void ShowSampleState(IEditorTool tool, StrokeSize stroke, string colorKey, Color accent)
    {
        Refresh(null, 1, accent);
        foreach (var (t, button) in _toolButtons) button.IsChecked = ReferenceEquals(t, tool);
        foreach (var (size, button) in _strokes) button.IsChecked = size == stroke;
        foreach (var (key, _, ring, _) in _swatches) ring.IsVisible = key == colorKey;
        SwatchPanel.Opacity = 1;
        StrokePanel.Opacity = 1;
    }

    /// <summary>The toolbar's content (its window adds the Overlay background and DWM's border).</summary>
    internal Control Root => (Control)Content!;

    // ------------------------------------------------------------------ window

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        // Never cancelled when the app or Windows shuts down: that would hold up the shutdown (AppHost.OnSessionEnding).
        if (!AllowClose && e.CloseReason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown))
        {
            // Re-used window. Alt+F4 on the toolbar closes the editor session (deferred, not re-entrant).
            e.Cancel = true;
            if (e.CloseReason == WindowCloseReason.WindowClosing) Dispatcher.UIThread.Post(() => CommandInvoked?.Invoke(EditorCommand.Close));
        }
        base.OnClosing(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        KeyForwarded?.Invoke(e);
        base.OnKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        TextForwarded?.Invoke(e);
        base.OnTextInput(e);
    }

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(Grip).Properties.IsLeftButtonPressed || OwnerPosition == null) return;
        _gripping = true;
        _gripStartCursor = NativeCursor.GetPosition();
        _gripStartWindow = OwnerPosition();
        e.Pointer.Capture(Grip);
        e.Handled = true;
    }

    private void OnGripMoved(object? sender, PointerEventArgs e)
    {
        if (!_gripping) return;
        var c = NativeCursor.GetPosition();
        MoveRequested?.Invoke(new PixelPoint(_gripStartWindow.X + c.X - _gripStartCursor.X, _gripStartWindow.Y + c.Y - _gripStartCursor.Y));
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (TryGetPlatformHandle()?.Handle is { } h && h != 0)
        {
            ApplyFrameTheme();
            Dwm.SetNoActivate(h);
        }
    }

    /// <summary>The colour DWM draws the 1 px border in (Line2 over Overlay of the current theme; harness).</summary>
    internal Color FrameBorderColor { get; private set; }

    /// <summary>Dark title-bar mode and the Line2 border, for the current theme (our own window only).</summary>
    internal void ApplyFrameTheme()
    {
        var h = TryGetPlatformHandle()?.Handle ?? 0;
        if (h == 0) return;
        Dwm.SetImmersiveDarkMode(h, ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        FrameBorderColor = App.Theme.For(ActualThemeVariant).OverlayBorder;
        Dwm.SetBorderColor(h, Palette.ColorRef(FrameBorderColor));
    }
}

internal enum EditorCommand
{
    /// <summary>Run the output pipeline (every enabled destination) and close. Enter.</summary>
    Done,

    /// <summary>The clipboard, and the folder with Copy also saves; stay open. Ctrl+C.</summary>
    Copy,

    /// <summary>The folder, and the clipboard with Save also copies; stay open. Ctrl+S.</summary>
    Save,

    /// <summary>Close (asks first when there are edits). Esc.</summary>
    Close,
}
