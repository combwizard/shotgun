using Avalonia.Media;
using Shotgun.App.Settings;
using Shotgun.Core.Output;
using Shotgun.Core.Output.Spool;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Shell;

/// <summary>
/// What the main window's screens and rows may use of the app (docs/SETTINGS.md 2.3), as one narrow façade over the
/// composition root: screens never see <see cref="AppHost"/> itself. Nothing here touches a network path on the UI
/// thread. Events are the host's own, raised on the UI thread; a subscriber unsubscribes when its window closes.
/// </summary>
internal sealed class AppServices
{
    private readonly AppHost _host;

    public AppServices(AppHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    /// <summary>"0.1.0" (<see cref="AppInfo.Version"/>).</summary>
#pragma warning disable CA1822 // a member of the façade, like the rest: screens read the app through it
    public string Version => AppInfo.Version;

    /// <summary>"Build 2026-11-12 14:03" (<see cref="AppInfo.Build"/>).</summary>
    public string Build => AppInfo.Build;

    /// <summary>"Avalonia 12.1.6 · .NET 10.0.0" (<see cref="AppInfo.StackVersions"/>).</summary>
    public string StackVersions => AppInfo.StackVersions;
#pragma warning restore CA1822

    public AttentionHub Attention => _host.Attention;

    // ---- settings file

    /// <summary>Why settings are not saved this session (a newer or unreadable file), or null.</summary>
    public string? SettingsSavingDisabledReason => _host.SettingsService.SavingDisabledReason;

    /// <summary>Why the last write of settings.json failed, or null.</summary>
    public string? SettingsSaveError => _host.SettingsService.LastSaveError;

    public string SettingsFile => _host.Presented.SettingsFile ?? _host.SettingsStore.Path;

    /// <summary>The settings file's save state changed (raised on the UI thread).</summary>
    public event Action? SettingsSaveStatusChanged
    {
        add => _host.SettingsSaveStatusChanged += value;
        remove => _host.SettingsSaveStatusChanged -= value;
    }

    /// <summary>The fixed accent (the overlay frame's and the "accent" annotation colour, docs/SETTINGS.md 5.1).</summary>
    public static Color FixedAccent => AppHost.Accent;

    public bool ReducedMotion => _host.ReducedMotion;

    // ---- capture

    public string CaptureBackendName => _host.CaptureBackend.Name;

    /// <summary>
    /// The backend asked for and, when they differ, the one that read the last frame (the start-up warm-up counts):
    /// "GDI", "auto, the last capture used DXGI", "auto, nothing captured yet". A field read, no capture.
    /// </summary>
    public string CaptureBackendDescription => _host.Presented.CaptureBackend ?? DescribeBackend(_host.CaptureBackend.Name, _host.CaptureBackend.LastUsed);

    /// <summary><see cref="CaptureBackendDescription"/> for a requested backend and the one last used (pure, tested).</summary>
    public static string DescribeBackend(string requested, string? lastUsed)
    {
        static string Word(string b) => b switch
        {
            "gdi" => "GDI",
            "dxgi" => "DXGI",
            "mixed" => "DXGI and GDI",
            _ => b,
        };
        if (lastUsed == null) return $"{requested}, nothing captured yet";
        return string.Equals(requested, lastUsed, StringComparison.OrdinalIgnoreCase) ? Word(lastUsed) : $"{requested}, the last capture used {Word(lastUsed)}";
    }

    /// <summary>The capture hotkey's registration; null when not registered (automated runs).</summary>
    public HotkeyRegistration? HotkeyStatus => _host.HotkeyStatus;

    public event Action? HotkeyStatusChanged
    {
        add => _host.HotkeyStatusChanged += value;
        remove => _host.HotkeyStatusChanged -= value;
    }

    /// <summary>
    /// Pauses the capture hotkey while a shortcut field records, so its keys reach the field (docs/SETTINGS.md 6).
    /// Dispose the token when the recording ends, however it ends.
    /// </summary>
    public IDisposable SuspendCaptureHotkey() => _host.CaptureHotkey.Suspend(() => _host.Settings.Capture.Hotkey);

    /// <summary>The same chord recorded again: a registration that failed or is paused is tried again (no settings change).</summary>
    public CommitResult RetryCaptureHotkey(HotkeyChord chord) => _host.CaptureHotkey.Retry(chord);

    // ---- output

    /// <summary>The folder images go to now (the configured one, else the default).</summary>
    public string SaveFolder => _host.SaveFolder;

    public string DefaultSaveFolder => _host.DefaultSaveFolder;

    /// <summary>The base name (no extension) an image captured now would get with <paramref name="pattern"/>.</summary>
    public SanitizedName PreviewFileName(string pattern) => _host.PreviewFileName(pattern);

    /// <summary>On a worker, bounded (the folder may be a share).</summary>
    public Task<FolderStatus> CheckFolderAsync(string folder) => _host.CheckFolderAsync(folder);

    public IReadOnlyList<SpoolItemInfo> PendingItems => _host.PendingItems;

    public event Action<SpoolEvent>? SpoolChanged
    {
        add => _host.SpoolChanged += value;
        remove => _host.SpoolChanged -= value;
    }

    public Task<IReadOnlyList<SpoolAttemptResult>> RetryNowAsync() => _host.RetryNowAsync();

    public void OpenSaveFolder() => _host.OpenSaveFolder();

    public void OpenSpoolFolder() => _host.OpenSpoolFolder();

    public void OpenLogsFolder() => _host.OpenLogsFolder();

    /// <summary>Writes the licence texts to the profile and opens the file in the app for text files.</summary>
    public void OpenLicences() => _host.OpenLicences();

    // ---- launch at sign-in

    /// <summary>The HKCU Run key, or the profile-file fake in any isolated profile (CLAUDE.md rule 5).</summary>
    public IStartupRegistration StartupRegistration => _host.StartupRegistration;

    /// <summary>The executable launch at sign-in registers.</summary>
    public static string ExePath => Environment.ProcessPath ?? "Shotgun.exe";

    /// <summary>A state just read from the registration: the host keeps the hub's launch-at-sign-in entry current.</summary>
    public void ReportStartupState(StartupState state) => _host.ReportStartupState(state);
}
