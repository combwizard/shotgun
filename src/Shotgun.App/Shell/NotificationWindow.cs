using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Shotgun.Core.Geometry;
using Shotgun.Platform.Windows;

namespace Shotgun.App;

/// <summary>
/// A small toast (bottom-right of the primary work area, never activated, auto-dismiss). Phase 1 uses it for the
/// hotkey conflict and for a reset settings file; phase 3 builds the full output toast (thumbnail, path, click to
/// reveal). Avalonia's TrayIcon has no balloon API, so this is an Avalonia window. Ported from the spike.
/// </summary>
internal sealed class NotificationWindow : Window
{
    private readonly DispatcherTimer _timer;

    public NotificationWindow(string title, string body, TimeSpan duration)
    {
        Title = "Shotgun";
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
        Width = 364;
        WindowStartupLocation = WindowStartupLocation.Manual;
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.None];
        this.Bind(BackgroundProperty, this.GetResourceObservable("ToolbarBackground"));
        TransparencyBackgroundFallback = Brushes.Transparent;
        Win32Properties.SetWindowCornerPreference(this, Win32Properties.WindowCornerPreference.Round);
        Cursor = new Cursor(StandardCursorType.Hand);

        var glyph = new TextBlock
        {
            Text = "", // Warning
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 20,
            Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xE1, 0x00)),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 14, 0),
        };
        var titleText = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var bodyText = new TextBlock { Text = body, FontSize = 13, TextWrapping = TextWrapping.Wrap, Opacity = 0.85, Margin = new Thickness(0, 4, 0, 0) };
        var stack = new StackPanel { Children = { titleText, bodyText } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(16, 14, 16, 16) };
        grid.Children.Add(glyph);
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);
        Content = grid;

        PointerPressed += (_, _) => Close();
        _timer = new DispatcherTimer { Interval = duration };
        _timer.Tick += (_, _) => Close();
        Opened += (_, _) =>
        {
            var h = TryGetPlatformHandle()?.Handle ?? 0;
            if (h != 0) Dwm.SetImmersiveDarkMode(h, ActualThemeVariant == ThemeVariant.Dark);
            PlaceBottomRight();
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private void PlaceBottomRight()
    {
        var h = TryGetPlatformHandle()?.Handle ?? 0;
        if (h == 0) return;
        var primary = MonitorLayout.Primary(Monitors.Enumerate());
        var frame = Dwm.GetFrameBounds(h);
        var wr = Dwm.GetWindowRect(h);
        int margin = (int)Math.Round(12 * primary.Scale);
        int x = primary.WorkArea.Right - margin - frame.Width;
        int y = primary.WorkArea.Bottom - margin - frame.Height;
        Dwm.SetBounds(h, new PxRect(x - (frame.X - wr.X), y - (frame.Y - wr.Y), wr.Width, wr.Height), topmost: true);
    }
}
