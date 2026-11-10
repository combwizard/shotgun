using Shotgun.Core.Diagnostics;
using Shotgun.Core.IO;

namespace Shotgun.App.Output;

/// <summary>How the fake target behaves (<c>--fake-target</c>; the harness switches it in-process).</summary>
internal enum FakeTargetMode
{
    /// <summary>Pass-through to the real file system.</summary>
    Ok,

    /// <summary>Writing a file takes <see cref="FakeTargetFileSystem.SlowWrite"/> (a slow link, within the timeout).</summary>
    Slow,

    /// <summary>Every call hangs, like an unreachable SMB server, until the mode changes or 60 s pass, then fails.</summary>
    Unreachable,

    /// <summary>Every call fails at once ("The network path was not found").</summary>
    Failing,
}

/// <summary>
/// The spool's target file system in test runs: the real file system behind a switch that can make the target slow,
/// hung or failing, so unreachable shares are tested without any network (CLAUDE.md: never point at a real host).
/// Only the spooler's target operations go through it; the spool itself always uses the real local disk.
/// </summary>
internal sealed class FakeTargetFileSystem : IFileSystem, IDisposable
{
    private readonly IFileSystem _inner;
    private readonly object _lock = new();
    private ManualResetEventSlim _modeChanged = new(false);
    private FakeTargetMode _mode;
    private int _hung;

    public FakeTargetFileSystem(IFileSystem inner, FakeTargetMode mode)
    {
        _inner = inner;
        _mode = mode;
    }

    public TimeSpan SlowWrite { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Calls currently hanging (Unreachable mode).</summary>
    public int HungCalls => Volatile.Read(ref _hung);

    public FakeTargetMode Mode
    {
        get
        {
            lock (_lock) return _mode;
        }
        set
        {
            ManualResetEventSlim old;
            lock (_lock)
            {
                if (_mode == value) return;
                _mode = value;
                old = _modeChanged;
                _modeChanged = new ManualResetEventSlim(false);
            }
            Log.Info($"fake target: mode {value}");
            old.Set(); // wakes hung calls; they fail (the share "timed out" for them)
        }
    }

    public void Dispose()
    {
        lock (_lock) _modeChanged.Set();
    }

    private void Gate(bool isWrite)
    {
        FakeTargetMode mode;
        ManualResetEventSlim changed;
        lock (_lock)
        {
            mode = _mode;
            changed = _modeChanged;
        }
        switch (mode)
        {
            case FakeTargetMode.Unreachable:
                Interlocked.Increment(ref _hung);
                try
                {
                    changed.Wait(TimeSpan.FromSeconds(60));
                }
                finally
                {
                    Interlocked.Decrement(ref _hung);
                }
                throw new IOException("The network path was not found. (fake target: unreachable)");
            case FakeTargetMode.Failing:
                throw new IOException("The network path was not found. (fake target: failing)");
            case FakeTargetMode.Slow when isWrite:
                Thread.Sleep(SlowWrite);
                break;
        }
    }

    public bool FileExists(string path)
    {
        Gate(false);
        return _inner.FileExists(path);
    }

    public bool DirectoryExists(string path)
    {
        Gate(false);
        return _inner.DirectoryExists(path);
    }

    public void CreateDirectory(string path)
    {
        Gate(false);
        _inner.CreateDirectory(path);
    }

    public byte[] ReadAllBytes(string path)
    {
        Gate(false);
        return _inner.ReadAllBytes(path);
    }

    public long GetLength(string path)
    {
        Gate(false);
        return _inner.GetLength(path);
    }

    public DateTimeOffset GetLastWriteTimeUtc(string path)
    {
        Gate(false);
        return _inner.GetLastWriteTimeUtc(path);
    }

    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        var copy = data.ToArray();
        Gate(true);
        _inner.WriteAllBytes(path, copy);
    }

    public void Move(string sourcePath, string destinationPath, bool overwrite)
    {
        Gate(false);
        _inner.Move(sourcePath, destinationPath, overwrite);
    }

    public void Delete(string path)
    {
        Gate(false);
        _inner.Delete(path);
    }

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern)
    {
        Gate(false);
        return _inner.EnumerateFiles(directory, searchPattern);
    }
}
