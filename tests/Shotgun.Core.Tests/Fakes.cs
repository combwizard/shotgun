using System.Text;
using Shotgun.Core.IO;
using Shotgun.Core.Time;

namespace Shotgun.Core.Tests;

/// <summary>In-memory file system with fault injection. Paths are case-insensitive, like NTFS.</summary>
internal sealed class FakeFileSystem : IFileSystem
{
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Operations { get; } = [];

    /// <summary>Throw this from the next ReadAllBytes / Move, if set.</summary>
    public Exception? FailRead { get; set; }

    public Exception? FailMove { get; set; }

    public IReadOnlyCollection<string> Files => _files.Keys;

    public void Put(string path, string utf8) => _files[path] = Encoding.UTF8.GetBytes(utf8);

    public string Text(string path) => Encoding.UTF8.GetString(_files[path]);

    public bool FileExists(string path) => _files.ContainsKey(path);

    public bool DirectoryExists(string path) => _dirs.Contains(path);

    public void CreateDirectory(string path) => _dirs.Add(path);

    public byte[] ReadAllBytes(string path)
    {
        if (FailRead is { } e) throw e;
        return _files.TryGetValue(path, out var b) ? b.ToArray() : throw new FileNotFoundException(path);
    }

    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        Operations.Add($"write {Path.GetFileName(path)}");
        _files[path] = data.ToArray();
    }

    public void Move(string sourcePath, string destinationPath, bool overwrite)
    {
        Operations.Add($"move {Path.GetFileName(sourcePath)} -> {Path.GetFileName(destinationPath)}");
        if (FailMove is { } e) throw e;
        if (!_files.TryGetValue(sourcePath, out var b)) throw new FileNotFoundException(sourcePath);
        if (!overwrite && _files.ContainsKey(destinationPath)) throw new IOException($"'{destinationPath}' already exists");
        _files.Remove(sourcePath);
        _files[destinationPath] = b;
    }

    public void Delete(string path)
    {
        Operations.Add($"delete {Path.GetFileName(path)}");
        _files.Remove(path);
    }

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern) =>
        _files.Keys.Where(f => string.Equals(Path.GetDirectoryName(f), directory, StringComparison.OrdinalIgnoreCase)).ToList();
}

internal sealed class FakeClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset Now { get; set; } = now;
}
