namespace Shotgun.App.Output;

/// <summary>What the folder box's text means (docs/SETTINGS.md 6): a folder, the default folder (empty), or an error.</summary>
/// <param name="Folder">The folder to store, or null for the default folder; meaningless when <see cref="Error"/> is set.</param>
internal readonly record struct SaveFolderParse(string? Folder, string? Error)
{
    public bool IsValid => Error == null;
}

/// <summary>
/// The save folder as typed, picked or stored: parsing and checks that touch no disk (the reachability check is
/// <c>AppHost.CheckFolderAsync</c>, on a worker), and the folder picker's safe start location. Shared by the folder
/// field of the main window and the old Settings window.
/// </summary>
internal static class SaveFolderEntry
{
    public const string FullPathError = @"Enter a full path, like D:\Screenshots or \\server\share\Screenshots. The folder in use stays as it is.";

    /// <summary>
    /// The box's text: surrounding spaces and quotes are dropped (a path pasted from Explorer's "Copy as path"), empty
    /// means the default folder, a trailing separator is removed; anything that is not a full, usable folder path is an
    /// error and changes nothing.
    /// </summary>
    public static SaveFolderParse Parse(string? text)
    {
        var t = (text ?? "").Trim().Trim('"').Trim();
        if (t.Length == 0) return new SaveFolderParse(null, null);
        if (!IsUsablePath(t)) return new SaveFolderParse(null, FullPathError);
        var trimmed = Path.TrimEndingDirectorySeparator(t);
        // "D:\" stays "D:\" (TrimEndingDirectorySeparator keeps a root's separator).
        return new SaveFolderParse(trimmed, null);
    }

    /// <summary>A stored value is valid when it is null (the default) or a usable full path.</summary>
    public static string? Problem(string? stored) => stored == null || IsUsablePath(stored) ? null : FullPathError;

    /// <summary>A full path without wildcards, invalid characters or a colon past the drive (no alternate data streams).</summary>
    public static bool IsUsablePath(string p)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (p.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || p.Contains('*', StringComparison.Ordinal) || p.Contains('?', StringComparison.Ordinal)) return false;
        if (!Path.IsPathFullyQualified(p)) return false;
        return p.LastIndexOf(':') <= 1;
    }

    /// <summary>A share (<c>\\server\share</c>): saved on this PC first and moved there in the background.</summary>
    public static bool IsNetworkPath(string folder) =>
        folder != null && (folder.StartsWith(@"\\", StringComparison.Ordinal) || folder.StartsWith("//", StringComparison.Ordinal));

    /// <summary>
    /// The folder picker's start location: the current folder only when it is local (a fixed or removable drive,
    /// checked on a worker, bounded). A share, a mapped network drive or anything unknown gives null and the picker
    /// starts in Pictures: Windows would resolve the start folder on the UI thread (CLAUDE.md: never touch a network
    /// path there).
    /// </summary>
    public static async Task<string?> SafePickerStartAsync(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || IsNetworkPath(folder) || !Path.IsPathFullyQualified(folder)) return null;
        var check = Task.Run(() =>
        {
            var root = Path.GetPathRoot(folder);
            if (string.IsNullOrEmpty(root)) return null;
            var type = new DriveInfo(root).DriveType;
            if (type is not (DriveType.Fixed or DriveType.Removable)) return null;
            return Directory.Exists(folder) ? folder : null;
        });
        try
        {
            return await check.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
