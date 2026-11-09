namespace Shotgun.Core.IO;

/// <summary>Write-to-temp-then-rename helpers: readers never see a half-written file.</summary>
public static class AtomicFile
{
    /// <summary>Replaces (or creates) <paramref name="path"/> atomically.</summary>
    public static void Write(IFileSystem fs, string path, ReadOnlySpan<byte> data)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var tmp = TempPathFor(path);
        try
        {
            fs.WriteAllBytes(tmp, data);
            fs.Move(tmp, path, overwrite: true);
        }
        catch
        {
            TryDelete(fs, tmp);
            throw;
        }
    }

    /// <summary>
    /// Writes a new file named <c>baseName + extension</c> in <paramref name="directory"/>, or <c>baseName-1</c>,
    /// <c>-2</c>... if that name is taken. Never overwrites: the final rename fails if the target appeared
    /// meanwhile, and the next suffix is tried. Returns the final path.
    /// </summary>
    public static string WriteUnique(IFileSystem fs, string directory, string baseName, string extension, ReadOnlySpan<byte> data, int maxAttempts = 1000)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var tmp = Path.Combine(directory, $".{baseName}.{Guid.NewGuid():N}.tmp");
        fs.WriteAllBytes(tmp, data);
        try
        {
            for (int i = 0; i < maxAttempts; i++)
            {
                var candidate = Path.Combine(directory, (i == 0 ? baseName : $"{baseName}-{i}") + extension);
                if (fs.FileExists(candidate)) continue;
                try
                {
                    fs.Move(tmp, candidate, overwrite: false);
                    return candidate;
                }
                catch (IOException) when (fs.FileExists(candidate))
                {
                    // Lost a race for this name; try the next suffix.
                }
            }
            throw new IOException($"no free file name for '{baseName}{extension}' in '{directory}' after {maxAttempts} attempts");
        }
        catch
        {
            TryDelete(fs, tmp);
            throw;
        }
    }

    private static string TempPathFor(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

    private static void TryDelete(IFileSystem fs, string path)
    {
        try
        {
            fs.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
