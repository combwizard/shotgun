using Windows.Win32;
using Windows.Win32.System.ProcessStatus;

namespace Shotgun.Platform.Windows;

public static unsafe class ProcessMemory
{
    /// <summary>
    /// (private bytes = commit charge, private working set = resident private memory), in bytes, for this process.
    /// </summary>
    public static (ulong PrivateBytes, ulong PrivateWorkingSet) Query()
    {
        var c = new PROCESS_MEMORY_COUNTERS_EX2();
        c.cb = (uint)sizeof(PROCESS_MEMORY_COUNTERS_EX2);
        if (PInvoke.GetProcessMemoryInfo(PInvoke.GetCurrentProcess(), (PROCESS_MEMORY_COUNTERS*)&c, c.cb))
            return (c.PrivateUsage, c.PrivateWorkingSetSize);
        return (0, 0);
    }
}
