using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Shotgun.Platform.Windows;

/// <summary>
/// Windows' "Animation effects" switch (Settings, Accessibility, Visual effects), read with
/// SPI_GETCLIENTAREAANIMATION. Read only: Shotgun never changes it. When it is off, Shotgun's own decorative motion
/// is off too (docs/SETTINGS.md 5.3). Windows broadcasts WM_SETTINGCHANGE when it changes; the app re-reads it then.
/// </summary>
public static unsafe class SystemAnimations
{
    /// <summary>WM_SETTINGCHANGE's wParam when the switch changed (SPI_SETCLIENTAREAANIMATION).</summary>
    public const uint SettingChangedAction = 0x1043;

    /// <summary>True when Windows has animations on (also when the value cannot be read: Windows' own default).</summary>
    public static bool ClientAreaAnimationEnabled()
    {
        BOOL on = true;
        bool ok = PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETCLIENTAREAANIMATION, 0, &on, 0);
        return !ok || on;
    }
}
