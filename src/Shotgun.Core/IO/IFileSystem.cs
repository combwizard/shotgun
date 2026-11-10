namespace Shotgun.Core.IO;

/// <summary>
/// The file operations Core needs, so settings and the output spool can be tested with a fake file system (and the
/// spool's target swapped for a blocking or failing one in the harness). Paths are absolute. Implementations throw <see cref="IOException"/> subclasses on failure, like
/// <see cref="File"/> does; <see cref="Move"/> without overwrite throws <see cref="IOException"/> if the target exists.
/// </summary>
public interface IFileSystem
{
    bool FileExists(string path);

    bool DirectoryExists(string path);

    void CreateDirectory(string path);

    byte[] ReadAllBytes(string path);

    /// <summary>Size of a file in bytes; throws <see cref="FileNotFoundException"/> if it does not exist.</summary>
    long GetLength(string path);

    /// <summary>Last write time of a file (UTC); throws <see cref="FileNotFoundException"/> if it does not exist.</summary>
    DateTimeOffset GetLastWriteTimeUtc(string path);

    /// <summary>Creates or truncates the file, writes the bytes and flushes them to disk before returning.</summary>
    void WriteAllBytes(string path, ReadOnlySpan<byte> data);

    /// <summary>Renames a file. Atomic on the same volume.</summary>
    void Move(string sourcePath, string destinationPath, bool overwrite);

    /// <summary>Deletes a file; no error if it does not exist.</summary>
    void Delete(string path);

    IEnumerable<string> EnumerateFiles(string directory, string searchPattern);
}

/// <summary>The real file system.</summary>
public sealed class PhysicalFileSystem : IFileSystem
{
    public static PhysicalFileSystem Instance { get; } = new();

    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);

    public long GetLength(string path) => new FileInfo(path).Length;

    public DateTimeOffset GetLastWriteTimeUtc(string path)
    {
        // File.GetLastWriteTimeUtc returns 1601-01-01 for a missing file instead of throwing.
        var fi = new FileInfo(path);
        if (!fi.Exists) throw new FileNotFoundException("file not found", path);
        return new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);
    }

    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.None);
        fs.Write(data);
        fs.Flush(flushToDisk: true);
    }

    public void Move(string sourcePath, string destinationPath, bool overwrite) => File.Move(sourcePath, destinationPath, overwrite);

    public void Delete(string path) => File.Delete(path);

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern) =>
        Directory.Exists(directory) ? Directory.EnumerateFiles(directory, searchPattern) : [];
}
