using System.Text;
using Shotgun.Core.IO;

namespace Shotgun.Core.Settings;

/// <summary>What "Launch at sign-in" currently looks like.</summary>
/// <param name="Command">The registered command line, if any.</param>
/// <param name="ForThisExe">The registered command starts this executable.</param>
/// <param name="DisabledInTaskManager">Registered, but turned off in Task Manager's Startup apps (Windows ignores it).</param>
public sealed record StartupState(string? Command, bool ForThisExe, bool DisabledInTaskManager)
{
    public bool Registered => Command != null;

    /// <summary>Windows will start this executable at sign-in.</summary>
    public bool Effective => ForThisExe && !DisabledInTaskManager;
}

/// <summary>
/// "Launch at sign-in" (V1.md 1.1). Real use: the HKCU Run key (Shotgun.Platform.Windows). Every run with an
/// isolated profile, automated or not, uses <see cref="ProfileStartupRegistration"/>, which keeps the value in a file
/// inside the profile: no test ever writes the real Run key (CLAUDE.md rule 5).
/// </summary>
public interface IStartupRegistration
{
    /// <summary>Where the value lives, for logs and Settings ("HKCU Run key", "isolated profile file").</summary>
    string Location { get; }

    StartupState Query(string exePath);

    /// <summary>Registers <c>"exePath"</c> (quoted) or removes the value.</summary>
    void SetEnabled(bool enabled, string exePath);

    /// <summary>The command line Windows would run: the quoted executable path.</summary>
    static string CommandFor(string exePath) => "\"" + exePath + "\"";

    /// <summary>True if <paramref name="command"/> starts <paramref name="exePath"/> (quoted or not, case-insensitive).</summary>
    static bool IsCommandFor(string? command, string exePath)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        var c = command.Trim();
        string exe;
        if (c.StartsWith('"'))
        {
            int close = c.IndexOf('"', 1);
            exe = close > 0 ? c[1..close] : c.Trim('"');
        }
        else
        {
            int space = c.IndexOf(' ', StringComparison.Ordinal);
            exe = space > 0 ? c[..space] : c;
        }
        return string.Equals(Path.GetFullPath(exe), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>The fake for isolated profiles: the "Run key value" is a text file in the profile.</summary>
public sealed class ProfileStartupRegistration : IStartupRegistration
{
    private readonly IFileSystem _fs;

    public ProfileStartupRegistration(string file, IFileSystem fileSystem)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        File = file;
        _fs = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    }

    public string File { get; }

    public string Location => "isolated profile file " + File;

    public StartupState Query(string exePath)
    {
        if (!_fs.FileExists(File)) return new StartupState(null, false, false);
        var command = Encoding.UTF8.GetString(_fs.ReadAllBytes(File)).Trim();
        return command.Length == 0 ? new StartupState(null, false, false) : new StartupState(command, IStartupRegistration.IsCommandFor(command, exePath), false);
    }

    public void SetEnabled(bool enabled, string exePath)
    {
        if (!enabled)
        {
            _fs.Delete(File);
            return;
        }
        var dir = Path.GetDirectoryName(File);
        if (!string.IsNullOrEmpty(dir)) _fs.CreateDirectory(dir);
        AtomicFile.Write(_fs, File, Encoding.UTF8.GetBytes(IStartupRegistration.CommandFor(exePath)));
    }
}
