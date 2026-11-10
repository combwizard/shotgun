using System.Security.Cryptography;
using System.Text;

namespace Shotgun.Platform.Windows;

/// <summary>
/// Single instance via a named mutex; a second launch signals the first through a named auto-reset event (open
/// Settings) and exits (V1.md 1.1: no WM_COPYDATA, no payloads). The names are scoped: the real profile uses
/// one scope, every isolated <c>--profile-dir</c> its own, so a test run never signals (or is blocked by) the
/// user's running Shotgun.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly RegisteredWaitHandle _wait;
    private bool _disposed;

    private SingleInstance(Mutex mutex, EventWaitHandle activate)
    {
        _mutex = mutex;
        _activate = activate;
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
        return new SingleInstance(mutex, evt);
    }

    /// <summary>Asks the running instance to open Settings. Returns false if none is listening.</summary>
    public static bool SignalRunningInstance(string scope)
    {
        if (!EventWaitHandle.TryOpenExisting(EventName(scope), out var evt)) return false;
        using (evt)
        {
            return evt.Set();
        }
    }

    private static string MutexName(string scope) => $@"Local\Shotgun.{scope}.Instance";

    private static string EventName(string scope) => $@"Local\Shotgun.{scope}.Activate";

    /// <summary>Call on the thread that acquired the instance (it owns the mutex).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wait.Unregister(null);
        _activate.Dispose();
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
