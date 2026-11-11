namespace Shotgun.Core.Output;

/// <summary>
/// What a save folder must be, as far as can be told from the text alone (no file system): a full path, without
/// wildcards, invalid characters or a colon past the drive (no alternate data streams). The Output page's folder row
/// refuses anything else, and loading settings.json repairs a stored folder that breaks it (a relative path would
/// otherwise resolve against whatever the working directory is). Whether the folder is reachable is a separate,
/// bounded check on a worker.
/// </summary>
public static class SaveFolderPath
{
    public static bool IsUsable(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.Contains('*', StringComparison.Ordinal) || path.Contains('?', StringComparison.Ordinal)) return false;
        if (!Path.IsPathFullyQualified(path)) return false;
        return path.LastIndexOf(':') <= 1;
    }
}
