using Microsoft.Win32;
using Shotgun.Core.Settings;

namespace Shotgun.Platform.Windows;

/// <summary>
/// "Launch at sign-in" through <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>, value <c>Shotgun</c>
/// (V1.md 1.1). Used in real use only: every run with an isolated profile uses the profile-file fake instead, and
/// this class refuses to write unless it was created with <c>allowWrites</c> (CLAUDE.md rule 5: no test may change
/// the Run key). Also reads Task Manager's Startup apps switch (<c>StartupApproved\Run</c>), read-only.
/// </summary>
public sealed class RunKeyStartupRegistration : IStartupRegistration
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    public const string ValueName = "Shotgun";

    private readonly bool _allowWrites;

    public RunKeyStartupRegistration(bool allowWrites) => _allowWrites = allowWrites;

    public string Location => @"HKCU\" + RunKeyPath + " (" + ValueName + ")";

    public StartupState Query(string exePath)
    {
        var command = ReadValue();
        return new StartupState(command, IStartupRegistration.IsCommandFor(command, exePath), command != null && IsDisabledInTaskManager());
    }

    public void SetEnabled(bool enabled, string exePath)
    {
        if (!_allowWrites) throw new InvalidOperationException("the Run key is read-only in this process (isolated profile or test run)");
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        if (enabled) key.SetValue(ValueName, IStartupRegistration.CommandFor(exePath), RegistryValueKind.String);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>The real Run key's Shotgun value, read-only (also the harness's before / after check).</summary>
    public static string? ReadValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) as string;
    }

    /// <summary>Task Manager stores a 12-byte value per entry; an odd first byte means "disabled".</summary>
    private static bool IsDisabledInTaskManager()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, writable: false);
        return key?.GetValue(ValueName) is byte[] { Length: > 0 } b && (b[0] & 1) == 1;
    }
}
