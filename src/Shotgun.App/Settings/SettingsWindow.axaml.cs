using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Shotgun.Core.Diagnostics;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Settings;

/// <summary>What the placeholder Settings window shows.</summary>
internal sealed record SettingsSnapshot(string Hotkey, string HotkeyStatus, bool HotkeyFailed, string SaveFolder, bool OpenEditorAfterCapture, bool CopyToClipboard, bool SaveToFolder);

/// <summary>
/// Phase-1 Settings: Mica (falls back to acrylic, then solid), Windows 11 cards, follows the system theme live
/// including the DWM title bar. Read-only for now; the editable Settings UI is phase 3.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent(); // designer
    }

    internal SettingsWindow(SettingsSnapshot snapshot, Action openSaveFolder) : this()
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Icon = TrayIconRenderer.AppIcon;
        HotkeyBox.Text = snapshot.Hotkey;
        HotkeyStatus.Text = snapshot.HotkeyStatus;
        if (snapshot.HotkeyFailed) HotkeyStatus.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("ErrorText"));
        SaveFolderText.Text = snapshot.SaveFolder;
        OpenFolderButton.Click += (_, _) => openSaveFolder();
        var outputs = (snapshot.CopyToClipboard, snapshot.SaveToFolder) switch
        {
            (true, true) => "copy to the clipboard and save to the folder",
            (true, false) => "copy to the clipboard",
            (false, true) => "save to the folder",
            _ => "no output",
        };
        AfterCaptureText.Text = snapshot.OpenEditorAfterCapture ? $"Open the editor; Done will {outputs}" : $"Skip the editor and {outputs}";

        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";
        var avaloniaVersion = typeof(Window).Assembly.GetName().Version?.ToString(3) ?? "?";
        VersionText.Text = version;
        StackText.Text = $"Avalonia {avaloniaVersion} · .NET {Environment.Version.ToString(3)}";

        ActualThemeVariantChanged += (_, _) => ApplyTitleBarTheme();
        Opened += (_, _) =>
        {
            ApplyTitleBarTheme();
            Log.Info($"settings opened: ActualTransparencyLevel={ActualTransparencyLevel}, theme={ActualThemeVariant}, RenderScaling={RenderScaling}");
        };
    }

    public nint Hwnd => TryGetPlatformHandle()?.Handle ?? 0;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty && IsVisible) Log.Info($"settings: ActualTransparencyLevel -> {ActualTransparencyLevel}");
    }

    private void ApplyTitleBarTheme()
    {
        if (Hwnd == 0) return;
        Dwm.SetImmersiveDarkMode(Hwnd, ActualThemeVariant == ThemeVariant.Dark);
    }
}
