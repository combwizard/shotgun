using Windows.Win32;
using Windows.Win32.Foundation;

namespace Shotgun.Platform.Windows;

/// <summary>
/// Posting a message to a window, for the in-process harness only, and only to a window of this process (CLAUDE.md
/// rule 3): the handle must be non-null and owned by our own PID, or nothing is sent.
/// </summary>
public static unsafe class OwnWindowMessages
{
    public const uint WmSettingChange = 0x001A;

    /// <summary>Windows asks every top-level window whether the session may end; 0 as the answer holds up the shutdown.</summary>
    public const uint WmQueryEndSession = 0x0011;

    /// <summary>SPI_SETWORKAREA, the wParam of the WM_SETTINGCHANGE broadcast when the work area changes.</summary>
    public const uint SpiSetWorkArea = 0x002F;

    /// <summary>Posts <paramref name="msg"/> to <paramref name="hwnd"/> if it is one of ours; throws otherwise.</summary>
    public static void Post(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        RequireOwn(hwnd);
        if (!PInvoke.PostMessage((HWND)hwnd, msg, new WPARAM(wParam), new LPARAM(lParam)))
            throw new InvalidOperationException($"PostMessage failed: {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}");
    }

    /// <summary>
    /// Sends <paramref name="msg"/> to <paramref name="hwnd"/> if it is one of ours (throws otherwise). For messages
    /// that cannot be posted (WM_SETTINGCHANGE: ERROR_MESSAGE_SYNC_ONLY). Call it on the window's own thread.
    /// </summary>
    public static nint Send(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        RequireOwn(hwnd);
        return PInvoke.SendMessage((HWND)hwnd, msg, new WPARAM(wParam), new LPARAM(lParam)).Value;
    }

    /// <summary>The top-level windows of the calling thread, visible or not: the ones a broadcast reaches.</summary>
    public static IReadOnlyList<nint> TopLevelOfThisThread()
    {
        var result = new List<nint>();
        uint thread = PInvoke.GetCurrentThreadId();
        PInvoke.EnumWindows((hwnd, _) =>
        {
            uint pid;
            if (PInvoke.GetWindowThreadProcessId(hwnd, &pid) == thread && pid == (uint)Environment.ProcessId) result.Add((nint)hwnd.Value);
            return true;
        }, default);
        return result;
    }

    /// <summary>Whether <paramref name="hwnd"/> still exists and is one of ours.</summary>
    public static bool IsOwn(nint hwnd)
    {
        uint pid;
        return hwnd != 0 && PInvoke.GetWindowThreadProcessId((HWND)hwnd, &pid) != 0 && pid == (uint)Environment.ProcessId;
    }

    private static void RequireOwn(nint hwnd)
    {
        if (hwnd == 0) throw new InvalidOperationException("refusing to message a null window handle");
        uint pid;
        _ = PInvoke.GetWindowThreadProcessId((HWND)hwnd, &pid);
        if (pid != (uint)Environment.ProcessId) throw new InvalidOperationException($"refusing to message a window of another process (PID {pid})");
    }
}
