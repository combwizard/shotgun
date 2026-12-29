using Shotgun.App.Settings;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Harness;

/// <summary>
/// What the documentation pictures (<c>--docs-shots</c>, <see cref="DocsShots"/>) show in place of this machine's state,
/// read by the host where the real state is read. Every member is null in every other run, so nothing changes there.
/// Nothing here registers, opens or checks anything: the presented values never reach Windows or a disk.
/// </summary>
internal sealed class PresentedState
{
    /// <summary>The capture shortcut's registration as shown (an automated run never registers the real one).</summary>
    public HotkeyRegistration? HotkeyStatus { get; set; }

    /// <summary>Answers the save folder check instead of touching the (synthetic, unreachable) path.</summary>
    public Func<string, FolderStatus>? FolderCheck { get; set; }

    /// <summary>The settings file path as shown (the isolated profile's real path names this machine's user).</summary>
    public string? SettingsFile { get; set; }

    /// <summary>The capture backend as the Status screen describes it (the real one tells how this machine's outputs
    /// were read, HDR included).</summary>
    public string? CaptureBackend { get; set; }

    /// <summary>The time the file name preview uses (the real time would date the pictures).</summary>
    public DateTimeOffset? Now { get; set; }
}
