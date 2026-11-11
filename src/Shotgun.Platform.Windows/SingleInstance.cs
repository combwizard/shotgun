using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;
using Windows.Win32;

namespace Shotgun.Platform.Windows;

/// <summary>What a second launch did when it asked the running instance to open Settings.</summary>
/// <param name="Signalled">The running instance's event was set.</param>
/// <param name="OwnerPid">The running instance's process id, as it published it; null when it published none.</param>
/// <param name="ForegroundGranted">AllowSetForegroundWindow for that process succeeded (the second launch, which the
/// user just started, may hand its right to take the foreground to the running instance).</param>
/// <param name="GrantError">The Win32 error when the grant failed (5: this process may not set the foreground itself).</param>
public sealed record SignalResult(bool Signalled, int? OwnerPid, bool ForegroundGranted, int GrantError)
{
    public override string ToString() => !Signalled ? "no running instance listens"
        : OwnerPid is not { } pid ? "signalled; the running instance published no process id, so no foreground grant"
        : ForegroundGranted ? $"signalled; foreground granted to process {pid}"
        : $"signalled; foreground grant to process {pid} refused (error {GrantError})";
}

/// <summary>
/// Single instance via a named mutex; a second launch signals the first through a named auto-reset event (open
/// Settings) and exits (V1.md 1.1: no WM_COPYDATA, no payloads). The names are scoped: the real profile uses
/// one scope, every isolated <c>--profile-dir</c> its own, so a test run never signals (or is blocked by) the
/// user's running Shotgun. The running instance also publishes its process id in a small named section, so a second
/// launch can grant it the right to take the foreground (<c>AllowSetForegroundWindow</c>) before it signals.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly MemoryMappedFile? _owner;
    private readonly RegisteredWaitHandle _wait;
    private bool _disposed;

    private SingleInstance(Mutex mutex, EventWaitHandle activate, MemoryMappedFile? owner)
    {
        _mutex = mutex;
        _activate = activate;
        _owner = owner;
        _wait = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => ActivationRequested?.Invoke(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Raised on a thread-pool thread when another launch asked us to show ourselves.</summary>
    public event Action? ActivationRequested;

    /// <summary>"user" for the real profile, else a short hash of the isolated profile directory.</summary>
    public static string ScopeFor(string? isolatedProfileRoot)
    {
        if (isolatedProfileRoot == null) return "user";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(isolatedProfileRoot.ToUpperInvariant()));
        return "p" + Convert.ToHexString(hash, 0, 8);
    }

    /// <summary>Becomes the instance for <paramref name="scope"/>, or returns null if one is already running.</summary>
    public static SingleInstance? TryAcquire(string scope)
    {
        // The event first, then the mutex: once a second launch can see the mutex (and so decides to signal instead of
        // starting), the event it signals already exists. In the other order a launch in between found the mutex but no
        // event, and its "open Settings" was lost. A signal that arrives before our wait is registered stays set (an
        // auto-reset event stays signalled until a wait consumes it) and is delivered as soon as it is.
        var evt = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(scope));
        var mutex = new Mutex(initiallyOwned: true, MutexName(scope), out bool createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            evt.Dispose(); // the running instance keeps its own handle: the event lives on
            return null;
        }
        return new SingleInstance(mutex, evt, PublishOwner(scope));
    }

    /// <summary>
    /// Asks the running instance to open Settings. First, when it published its process id, grants it the right to take
    /// the foreground (this process was just started by the user, so it has that right; the running instance is in the
    /// background and Windows' foreground lock would otherwise keep its window behind).
    /// </summary>
    public static SignalResult SignalRunningInstance(string scope)
    {
        if (!EventWaitHandle.TryOpenExisting(EventName(scope), out var evt)) return new SignalResult(false, null, false, 0);
        using (evt)
        {
            int? pid = ReadOwner(scope);
            bool granted = false;
            int error = 0;
            if (pid is { } p)
            {
                granted = PInvoke.AllowSetForegroundWindow((uint)p);
                if (!granted) error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            }
            return new SignalResult(evt.Set(), pid, granted, error);
        }
    }

    private static string MutexName(string scope) => $@"Local\Shotgun.{scope}.Instance";

    private static string EventName(string scope) => $@"Local\Shotgun.{scope}.Activate";

    private static string OwnerName(string scope) => $@"Local\Shotgun.{scope}.Owner";

    private static MemoryMappedFile? PublishOwner(string scope)
    {
        try
        {
            var mmf = MemoryMappedFile.CreateOrOpen(OwnerName(scope), sizeof(int));
            using var view = mmf.CreateViewAccessor(0, sizeof(int));
            view.Write(0, Environment.ProcessId);
            return mmf;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // a second launch then signals without the foreground grant
        }
    }

    private static int? ReadOwner(string scope)
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting(OwnerName(scope), MemoryMappedFileRights.Read);
            using var view = mmf.CreateViewAccessor(0, sizeof(int), MemoryMappedFileAccess.Read);
            int pid = view.ReadInt32(0);
            return pid > 0 ? pid : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Call on the thread that acquired the instance (it owns the mutex).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wait.Unregister(null);
        _activate.Dispose();
        _owner?.Dispose();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not owned by this thread; the OS releases it at exit.
        }
        _mutex.Dispose();
    }
}
