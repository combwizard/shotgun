namespace Shotgun.Core.Profiles;

/// <summary>
/// Where Shotgun keeps its files. The real profile follows V1.md (settings in %APPDATA%\Shotgun, logs and spool in
/// %LOCALAPPDATA%\Shotgun, images in Pictures\Shotgun). An isolated profile (<c>--profile-dir</c>, mandatory for
/// every automated run) puts all four under one directory, so tests never touch the user's real folders.
/// </summary>
public sealed record ProfilePaths(string SettingsFile, string LogsDirectory, string SpoolDirectory, string DefaultSaveFolder, string? IsolatedRoot)
{
    public const string AppFolderName = "Shotgun";

    public bool IsIsolated => IsolatedRoot != null;

    /// <summary>Window state (docs/SETTINGS.md 3.5): <c>%LOCALAPPDATA%\Shotgun\state.json</c>, or
    /// <c>DIR\local\Shotgun\state.json</c> in an isolated profile; next to the logs folder in both.</summary>
    public string StateFile => Path.Combine(Path.GetDirectoryName(LogsDirectory) ?? LogsDirectory, "state.json");

    /// <summary>The licence texts, written when About opens them; next to <see cref="StateFile"/>.</summary>
    public string LicencesFile => Path.Combine(Path.GetDirectoryName(LogsDirectory) ?? LogsDirectory, "licences.txt");

    public static ProfilePaths ForUser(string roamingAppData, string localAppData, string pictures) => new(
        Path.Combine(roamingAppData, AppFolderName, "settings.json"),
        Path.Combine(localAppData, AppFolderName, "logs"),
        Path.Combine(localAppData, AppFolderName, "spool"),
        Path.Combine(pictures, AppFolderName),
        null);

    public static ProfilePaths Isolated(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        var full = Path.GetFullPath(root);
        return new(
            Path.Combine(full, "roaming", AppFolderName, "settings.json"),
            Path.Combine(full, "local", AppFolderName, "logs"),
            Path.Combine(full, "local", AppFolderName, "spool"),
            Path.Combine(full, "pictures", AppFolderName),
            full);
    }

    /// <summary>The folder images are saved to: the configured one, else the default.</summary>
    public string SaveFolder(string? configured) => string.IsNullOrWhiteSpace(configured) ? DefaultSaveFolder : configured;
}
