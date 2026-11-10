using System.Text;
using Shotgun.Core.IO;
using Shotgun.Core.Time;

namespace Shotgun.Core.Tests;

/// <summary>In-memory file system with fault injection. Paths are case-insensitive, like NTFS. Thread-safe (the spool uses several threads).</summary>
internal sealed class FakeFileSystem : IFileSystem
{
    private readonly object _lock = new();
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _times = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _operations = [];

    public List<string> Operations
    {
        get
        {
            lock (_lock) return _operations.ToList();
        }
    }

    /// <summary>Throw this from the next ReadAllBytes / Move, if set.</summary>
    public Exception? FailRead { get; set; }

    public Exception? FailMove { get; set; }

    /// <summary>The next Move is carried out, then throws this (a share that applied a rename but reported an error).</summary>
    public Exception? ThrowAfterNextMove { get; set; }

    /// <summary>Stamps written files (last write time); a test with a fake clock points it there.</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>Called before every operation, outside the lock, with the operation name and path (tests block in it to interleave threads).</summary>
    public Action<string, string>? Hook { get; set; }

    public IReadOnlyCollection<string> Files
    {
        get
        {
            lock (_lock) return _files.Keys.ToList();
        }
    }

    public void Put(string path, string utf8) => Put(path, Encoding.UTF8.GetBytes(utf8));

    public void Put(string path, byte[] bytes, DateTimeOffset? writtenUtc = null)
    {
        var at = writtenUtc ?? Clock();
        lock (_lock)
        {
            _files[path] = bytes.ToArray();
            _times[path] = at;
        }
    }

    public string Text(string path)
    {
        lock (_lock) return Encoding.UTF8.GetString(_files[path]);
    }

    public byte[] Bytes(string path)
    {
        lock (_lock) return _files[path].ToArray();
    }

    public IReadOnlyList<string> FilesIn(string directory)
    {
        lock (_lock) return _files.Keys.Where(f => string.Equals(Path.GetDirectoryName(f), directory, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public bool FileExists(string path)
    {
        lock (_lock) return _files.ContainsKey(path);
    }

    public bool DirectoryExists(string path)
    {
        lock (_lock) return _dirs.Contains(path);
    }

    public void CreateDirectory(string path)
    {
        lock (_lock) _dirs.Add(path);
    }

    public byte[] ReadAllBytes(string path)
    {
        Hook?.Invoke("read", path);
        if (FailRead is { } e) throw e;
        lock (_lock) return _files.TryGetValue(path, out var b) ? b.ToArray() : throw new FileNotFoundException(path);
    }

    public long GetLength(string path)
    {
        lock (_lock) return _files.TryGetValue(path, out var b) ? b.Length : throw new FileNotFoundException(path);
    }

    public DateTimeOffset GetLastWriteTimeUtc(string path)
    {
        lock (_lock) return _times.TryGetValue(path, out var t) ? t : throw new FileNotFoundException(path);
    }

    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        var copy = data.ToArray();
        Hook?.Invoke("write", path);
        var at = Clock();
        lock (_lock)
        {
            _operations.Add($"write {Path.GetFileName(path)}");
            _files[path] = copy;
            _times[path] = at;
        }
    }

    public void Move(string sourcePath, string destinationPath, bool overwrite)
    {
        Hook?.Invoke("move", destinationPath);
        Exception? after;
        lock (_lock)
        {
            _operations.Add($"move {Path.GetFileName(sourcePath)} -> {Path.GetFileName(destinationPath)}");
            if (FailMove is { } e) throw e;
            if (!_files.TryGetValue(sourcePath, out var b)) throw new FileNotFoundException(sourcePath);
            if (!overwrite && _files.ContainsKey(destinationPath)) throw new IOException($"'{destinationPath}' already exists");
            _files.Remove(sourcePath);
            _files[destinationPath] = b;
            if (_times.Remove(sourcePath, out var t)) _times[destinationPath] = t;
            after = ThrowAfterNextMove;
            ThrowAfterNextMove = null;
        }
        if (after != null) throw after;
    }

    public void Delete(string path)
    {
        Hook?.Invoke("delete", path);
        lock (_lock)
        {
            _operations.Add($"delete {Path.GetFileName(path)}");
            _files.Remove(path);
            _times.Remove(path);
        }
    }

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern)
    {
        Hook?.Invoke("enumerate", directory);
        return FilesIn(directory);
    }
}

/// <summary>
/// A target file system that passes through, throws, or blocks (a hung network share) until released. Every
/// operation goes through the gate, so a blocked attempt is stuck in its first call.
/// </summary>
internal sealed class GatedFileSystem(IFileSystem inner) : IFileSystem, IDisposable
{
    private readonly object _lock = new();
    private ManualResetEventSlim _release = new(true);
    private Exception? _throw;
    private int _entered;

    /// <summary>Signalled when an operation is waiting at a closed gate.</summary>
    public SemaphoreSlim Blocked { get; } = new(0);

    /// <summary>Operations that reached the gate.</summary>
    public int Calls => Volatile.Read(ref _entered);

    /// <summary>Closed: operations block until <see cref="Open"/>, then fail with <paramref name="thenThrow"/> (or pass if null).</summary>
    public void Close(Exception? thenThrow = null)
    {
        lock (_lock)
        {
            _release = new ManualResetEventSlim(false);
            _throw = thenThrow;
        }
    }

    public void Open(Exception? fail = null)
    {
        lock (_lock)
        {
            _throw = fail;
            _release.Set();
        }
    }

    /// <summary>Operations throw immediately (an unreachable share that fails fast).</summary>
    public void Fail(Exception e)
    {
        lock (_lock)
        {
            _throw = e;
            _release.Set();
        }
    }

    public void Dispose()
    {
        Open();
        Blocked.Dispose();
    }

    private void Gate()
    {
        Interlocked.Increment(ref _entered);
        ManualResetEventSlim gate;
        lock (_lock) gate = _release;
        if (!gate.IsSet)
        {
            Blocked.Release();
            gate.Wait(TimeSpan.FromSeconds(30));
        }
        Exception? e;
        lock (_lock) e = _throw;
        if (e != null) throw e;
    }

    public bool FileExists(string path)
    {
        Gate();
        return inner.FileExists(path);
    }

    public bool DirectoryExists(string path)
    {
        Gate();
        return inner.DirectoryExists(path);
    }

    public void CreateDirectory(string path)
    {
        Gate();
        inner.CreateDirectory(path);
    }

    public byte[] ReadAllBytes(string path)
    {
        Gate();
        return inner.ReadAllBytes(path);
    }

    public long GetLength(string path)
    {
        Gate();
        return inner.GetLength(path);
    }

    public DateTimeOffset GetLastWriteTimeUtc(string path)
    {
        Gate();
        return inner.GetLastWriteTimeUtc(path);
    }

    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        var copy = data.ToArray();
        Gate();
        inner.WriteAllBytes(path, copy);
    }

    public void Move(string sourcePath, string destinationPath, bool overwrite)
    {
        Gate();
        inner.Move(sourcePath, destinationPath, overwrite);
    }

    public void Delete(string path)
    {
        Gate();
        inner.Delete(path);
    }

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern)
    {
        Gate();
        return inner.EnumerateFiles(directory, searchPattern);
    }
}

internal sealed class FakeClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset Now { get; set; } = now;
}
