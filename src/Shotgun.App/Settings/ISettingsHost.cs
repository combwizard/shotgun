using Shotgun.Core.Output;
using Shotgun.Core.Output.Spool;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Settings;

/// <summary>Result of a reachability check of the save folder (always run on a worker, bounded).</summary>
internal enum FolderStatus
{
    Checking,
    Reachable,
    WillBeCreated,
    Unreachable,
    Invalid,
}

/// <summary>
/// Everything the Settings window needs from the app. Every change applies immediately and is persisted atomically
/// by the host; nothing here touches a network path on the calling (UI) thread.
/// </summary>
internal interface ISettingsHost
{
    AppSettings Settings { get; }

    /// <summary>Applies and persists a change (atomic write, coalesced, off the UI thread).</summary>
    void UpdateSettings(Func<AppSettings, AppSettings> change, string what);

    /// <summary>Raised on the UI thread after any settings change (from Settings, the editor, the counter).</summary>
    event Action? SettingsChanged;

    // ---- capture shortcut

    /// <summary>The capture hotkey's registration; null when not registered (automated runs).</summary>
    HotkeyRegistration? HotkeyStatus { get; }

    event Action? HotkeyStatusChanged;

    /// <summary>
    /// Makes <paramref name="chord"/> the capture hotkey through the settings service and its hotkey gate: registered
    /// first; on failure the previous one stays registered. Completes at once when no other gated change is running.
    /// </summary>
    Task<HotkeyRegistration> ApplyHotkeyAsync(HotkeyChord chord);

    /// <summary>While the recorder listens, the capture hotkey is released so its keys reach the recorder.</summary>
    void SuspendHotkey();

    void ResumeHotkey();

    // ---- output

    /// <summary>The folder images go to now (the configured one, else the default).</summary>
    string SaveFolder { get; }

    string DefaultSaveFolder { get; }

    /// <summary>The base name an image captured now would get.</summary>
    SanitizedName PreviewFileName(string pattern);

    Task<FolderStatus> CheckFolderAsync(string folder);

    IReadOnlyList<SpoolItemInfo> PendingItems { get; }

    /// <summary>Raised on the UI thread for every spool change.</summary>
    event Action<SpoolEvent>? SpoolChanged;

    Task<IReadOnlyList<SpoolAttemptResult>> RetryNowAsync();

    void OpenSaveFolder();

    void OpenSpoolFolder();

    void OpenLogsFolder();

    // ---- general

    string StartupLocation { get; }

    Task<StartupState> QueryStartupAsync();

    Task<StartupState> SetLaunchAtSignInAsync(bool enabled);

    void ApplyTheme(ThemePreference theme);

    Avalonia.Media.Color Accent { get; }
}
