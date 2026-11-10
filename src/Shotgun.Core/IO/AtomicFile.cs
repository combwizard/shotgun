namespace Shotgun.Core.IO;

/// <summary>Write-to-temp-then-rename helpers: readers never see a half-written file.</summary>
public static partial class AtomicFile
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
        var tmp = UniqueTempPath(directory, baseName);
        try
        {
            fs.WriteAllBytes(tmp, data);
        }
        catch
        {
            TryDelete(fs, tmp);
            throw;
        }
        return MoveUnique(fs, tmp, directory, baseName, extension, maxAttempts);
    }

    /// <summary>A temporary name next to the final one: <c>.baseName.&lt;guid&gt;.tmp</c> (same folder, so the rename is atomic).</summary>
    public static string UniqueTempPath(string directory, string baseName) => Path.Combine(directory, $".{baseName}.{Guid.NewGuid():N}.tmp");

    /// <summary>
    /// True for exactly the names this class gives temp files (<see cref="UniqueTempPath"/> and <see cref="Write"/>):
    /// a dot, a non-empty name, a dot, 32 lower-case hex digits (<c>Guid.ToString("N")</c>), <c>.tmp</c>. Clean-up of
    /// leftovers in a shared folder deletes nothing else.
    /// </summary>
    public static bool IsUniqueTempName(string fileName) => fileName != null && TempName().IsMatch(fileName);

    /// <summary>The file a temp name was made for (<c>.shot~1a2b.png.&lt;guid&gt;.tmp</c> -> <c>shot~1a2b.png</c>), or null.</summary>
    public static string? TempFileFor(string fileName)
    {
        var m = fileName == null ? null : TempName().Match(fileName);
        return m is { Success: true } ? m.Groups["name"].Value : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\.(?<name>[^\\/]+)\.[0-9a-f]{32}\.tmp$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex TempName();

    /// <summary>
    /// Renames the complete file <paramref name="tempPath"/> (already in <paramref name="directory"/>) to
    /// <c>baseName + extension</c>, or <c>baseName-1</c>, <c>-2</c>... if taken. Never overwrites. The temp file is
    /// deleted if no name could be taken. Returns the final path.
    /// </summary>
    public static string MoveUnique(IFileSystem fs, string tempPath, string directory, string baseName, string extension, int maxAttempts = 1000)
    {
        ArgumentNullException.ThrowIfNull(fs);
        try
        {
            for (int i = 0; i < maxAttempts; i++)
            {
                var candidate = Path.Combine(directory, CandidateName(baseName, extension, i));
                if (fs.FileExists(candidate)) continue;
                try
                {
                    fs.Move(tempPath, candidate, overwrite: false);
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
            TryDelete(fs, tempPath);
            throw;
        }
    }

    /// <summary><c>name.png</c>, <c>name-1.png</c>, <c>name-2.png</c>...</summary>
    public static string CandidateName(string baseName, string extension, int index) =>
        (index == 0 ? baseName : $"{baseName}-{index.ToString(System.Globalization.CultureInfo.InvariantCulture)}") + extension;

    private static string TempPathFor(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

    /// <summary>Deletes a file, ignoring I/O and access errors.</summary>
    public static void TryDelete(IFileSystem fs, string path)
    {
        try
        {
            fs.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort.
        }
    }
}
