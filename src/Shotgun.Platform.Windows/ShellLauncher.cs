using System.Diagnostics;
using Shotgun.Core.Diagnostics;
using Windows.Win32;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Shell.Common;

namespace Shotgun.Platform.Windows;

/// <summary>Opens Explorer, or a file in its own app. Never through a shell string: a folder by <see cref="ProcessStartInfo.ArgumentList"/>, a file
/// to select through the shell API.</summary>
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

    /// <summary>Opens a local file of the app's own with the app registered for its type.</summary>
    public static void OpenFile(string file)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        using var _ = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
    }

    /// <summary>
    /// Opens Explorer with a file selected (SHOpenFolderAndSelectItems). Same threading rule as <see cref="OpenFolder"/>.
    /// <c>explorer.exe /select,&lt;path&gt;</c> cannot carry every path: Explorer splits its command line at commas
    /// (its switches are comma-separated), so <c>/select,C:\Shots\a,b.png</c> selects nothing useful. If the shell
    /// call fails the folder is opened instead, and the command line is used only for a path without a comma.
    /// </summary>
    public static void RevealFile(string file)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        if (RevealWithShell(file)) return;
        if (!file.Contains(',', StringComparison.Ordinal))
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(RevealArgument(file));
            using var _ = Process.Start(psi);
            return;
        }
        OpenFolder(Path.GetDirectoryName(file) ?? file);
    }

    /// <summary>The single argument <c>explorer.exe /select,</c> takes (only used as a fallback, for paths without a comma).</summary>
    internal static string RevealArgument(string file) => "/select," + file;

    /// <summary>The path an item ID list made from <paramref name="path"/> stands for (tests: the shell sees the whole path).</summary>
    internal static unsafe string? ShellRoundTrip(string path)
    {
        var pidl = PInvoke.ILCreateFromPath(path);
        if (pidl == null) return null;
        try
        {
            var buf = stackalloc char[32768];
            return PInvoke.SHGetPathFromIDList(pidl, buf) ? new string(buf) : null;
        }
        finally
        {
            PInvoke.ILFree(pidl);
        }
    }

    /// <summary>
    /// The shell call on its own short-lived STA thread (the shell wants COM initialised as STA; the caller is a
    /// thread-pool thread). An item ID list carries the path as one item, so no character in it is special.
    /// </summary>
    private static unsafe bool RevealWithShell(string file)
    {
        bool ok = false;
        var t = new Thread(() =>
        {
            var hr = PInvoke.CoInitializeEx(null, COINIT.COINIT_APARTMENTTHREADED);
            try
            {
                ITEMIDLIST* pidl = PInvoke.ILCreateFromPath(file);
                if (pidl == null) return;
                try
                {
                    // cidl 0: pidlFolder is the item itself; Explorer opens its folder with it selected.
                    ok = PInvoke.SHOpenFolderAndSelectItems(pidl, 0, null, 0).Succeeded;
                }
                finally
                {
                    PInvoke.ILFree(pidl);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("SHOpenFolderAndSelectItems failed", ex);
            }
            finally
            {
                if (hr.Succeeded) PInvoke.CoUninitialize();
            }
        })
        { IsBackground = true, Name = "shell-reveal" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(TimeSpan.FromSeconds(10));
        return ok;
    }
}
