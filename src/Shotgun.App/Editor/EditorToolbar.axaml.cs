using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Editor;

/// <summary>The floating toolbar attached to the editor (acrylic, Segoe Fluent Icons, tooltips with shortcuts).</summary>
public sealed partial class EditorToolbar : Window
{
    private Core.Geometry.PxPoint _gripStartCursor;
    private PixelPoint _gripStartWindow;
    private bool _gripping;

    public EditorToolbar()
    {
        InitializeComponent();
        CopyButton.Click += (_, _) => CommandInvoked?.Invoke(EditorCommand.Copy);
        SaveButton.Click += (_, _) => CommandInvoked?.Invoke(EditorCommand.Save);
        DoneButton.Click += (_, _) => CommandInvoked?.Invoke(EditorCommand.Done);
        CloseButton.Click += (_, _) => CommandInvoked?.Invoke(EditorCommand.Close);

        Grip.PointerPressed += OnGripPressed;
        Grip.PointerMoved += OnGripMoved;
        Grip.PointerReleased += (_, e) =>
        {
            _gripping = false;
            e.Pointer.Capture(null);
        };
        Win32Properties.SetWindowCornerPreference(this, Win32Properties.WindowCornerPreference.Round);
    }

    internal event Action<EditorCommand>? CommandInvoked;

    internal event Action<KeyEventArgs>? KeyForwarded;

    /// <summary>Raised while dragging the grip, with the new top-left of the editor (physical px).</summary>
    internal event Action<PixelPoint>? MoveRequested;

    internal Func<PixelPoint>? OwnerPosition { get; set; }

    internal bool AllowClose { get; set; }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!AllowClose)
        {
            // Re-used window. Alt+F4 on the toolbar closes the editor session (deferred, not re-entrant: spike FRICTION #10).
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
        if (TryGetPlatformHandle()?.Handle is { } h && h != 0) Dwm.SetImmersiveDarkMode(h, ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
    }
}

internal enum EditorCommand
{
    /// <summary>Run the output pipeline (every enabled destination) and close. Enter.</summary>
    Done,

    /// <summary>Clipboard only; stay open. Ctrl+C.</summary>
    Copy,

    /// <summary>Folder only; stay open. Ctrl+S.</summary>
    Save,

    /// <summary>Close without output. Esc.</summary>
    Close,
}
