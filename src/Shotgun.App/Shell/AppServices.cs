using System.Reflection;
using Avalonia.Controls;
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
        Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";
        StackVersions = $"Avalonia {typeof(Window).Assembly.GetName().Version?.ToString(3) ?? "?"} · .NET {Environment.Version.ToString(3)}";
    }

    /// <summary>"0.1.0".</summary>
    public string Version { get; }

    /// <summary>"Avalonia 12.1.6 · .NET 10.0.0".</summary>
    public string StackVersions { get; }

    public AttentionHub Attention => _host.Attention;

    /// <summary>The fixed accent (the overlay frame's and the "accent" annotation colour, docs/SETTINGS.md 5.1).</summary>
    public static Color FixedAccent => AppHost.Accent;

    public bool ReducedMotion => _host.ReducedMotion;

    public bool IsAutomated => _host.Options.IsAutomated;

    // ---- capture

    public string CaptureBackendName => _host.CaptureBackend.Name;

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

    // ---- launch at sign-in

    /// <summary>The HKCU Run key, or the profile-file fake in any isolated profile (CLAUDE.md rule 5).</summary>
    public IStartupRegistration StartupRegistration => _host.StartupRegistration;

    public string StartupLocation => _host.StartupRegistration.Location;
}
