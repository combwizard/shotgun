using System.Diagnostics;

namespace Shotgun.Platform.Windows;

/// <summary>Opens Explorer. Always with <see cref="ProcessStartInfo.ArgumentList"/>, never a shell string.</summary>
public static class ShellLauncher
{
    /// <summary>
    /// Opens a folder in Explorer, creating it first. May touch a network path: call it from a worker thread,
    /// never the UI thread.
    /// </summary>
    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        psi.ArgumentList.Add(folder);
        using var _ = Process.Start(psi);
    }

    /// <summary>Opens Explorer with a file selected. Same threading rule as <see cref="OpenFolder"/>.</summary>
    public static void RevealFile(string file)
    {
        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        psi.ArgumentList.Add("/select," + file);
        using var _ = Process.Start(psi);
    }
}
