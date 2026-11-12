using Avalonia.Controls;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Shell;

/// <summary>
/// Keeps our helper windows (overlays, editor toolbar, toast) out of Alt+Tab and Task View. They stay "shown" while
/// parked (cloaked and off-screen), and Avalonia's <c>ShowInTaskbar = false</c> only removes the taskbar button.
/// Avalonia rebuilds the extended style from scratch on every Show, so setting WS_EX_TOOLWINDOW once is not enough:
/// a WndProc hook rewrites every change of the extended style to keep it (FRICTION P13-25).
/// </summary>
internal static class ToolWindows
{
    /// <summary>Call in the constructor, before the first Show.</summary>
    public static void Pin(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        Win32Properties.AddWndProcHookCallback(window, Hook);
        if (window.TryGetPlatformHandle()?.Handle is { } h && h != 0) Dwm.SetToolWindow(h);
    }

    private static nint Hook(nint hWnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        Dwm.PinToolWindowStyle(msg, wParam, lParam);
        return 0;
    }
}
