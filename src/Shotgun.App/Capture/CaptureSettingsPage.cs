using Shotgun.App.Settings.Controls;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Shell;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Capture;

/// <summary>
/// The Capture page (docs/SETTINGS.md 4.3): the capture shortcut and where the annotation tools are. Its descriptors
/// are declared once here; the row, reset, undo, deep links, the self-test and the coverage test all come from them.
/// A change of the shortcut, from any writer, goes through the <see cref="HotkeyGate"/>.
/// </summary>
internal static class CaptureSettingsPage
{
    public const string Id = "capture";

    public static readonly SettingDescriptor<HotkeyChord> Hotkey = new(
        new("capture.hotkey"), "Capture shortcut",
        "Press it anywhere in Windows to pick a region of the screen. It needs Ctrl, Alt, Shift or Win, except PrtScn and F1 to F24.",
        EditorHint.Custom,
        new(s => s.Capture.Hotkey, (s, v) => s with { Capture = s.Capture with { Hotkey = v } }),
        HotkeyChord.Default)
    {
        Validate = v => v.Problem is { } p ? new Validation(Severity.Error, p + ".") : null,
        Keywords = ["hotkey", "shortcut", "key", "keyboard", "print screen", "prtscn"],
    };

    public static readonly SettingDescriptor<AnnotateMode> Annotate = new(
        new("capture.annotate"), "Where the tools are",
        "Where you draw boxes, arrows and text after you pick a region.",
        EditorHint.Choice,
        new(s => s.Capture.Annotate, (s, v) => s with { Capture = s.Capture with { Annotate = v } }),
        AnnotateMode.Window)
    {
        Choices =
        [
            new(AnnotateMode.Window, "In the editor window", "Pick a region, then annotate it in a window"),
            new(AnnotateMode.OnScreen, "On the screen", "Annotate on the frozen screen, then pick what to keep"),
            new(AnnotateMode.Off, "Off", "The region is copied and saved right away"),
        ],
        Keywords = ["annotate", "editor", "draw", "markup", "tools"],
    };

    /// <summary>The deep link to the shortcut row (<c>capture#capture.hotkey</c>): where "Shortcut unavailable" sends you.</summary>
    public static string ShortcutLink => SettingsLink.To(Id, Hotkey.Key.Path);

    /// <summary>
    /// The start-up toast when the shortcut could not be registered (V1.md 1.2). Its action opens Settings at the
    /// shortcut row, through <paramref name="openSettings"/> (the host's one way of opening Settings, with a deep link).
    /// </summary>
    public static ToastContent ShortcutUnavailableToast(HotkeyRegistration registration, Action<string> openSettings)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(openSettings);
        return new ToastContent(ToastKind.Warning, "Shortcut unavailable",
            // Only the conflict sentence needs a conclusion; the other one already says it could not be registered.
            registration.Describe() + (registration.IsConflict ? ", so Shotgun could not register it." : "."),
            "Use Capture region in the tray menu, or pick another shortcut in Settings.", null,
            [new ToastAction("Open Settings", () => openSettings(ShortcutLink))], TimeSpan.FromSeconds(8), IsOutput: false);
    }

    public static SettingsPage Build() => new(Id, "Capture", "Shortcut and annotation",
        "How a capture starts and where you mark it up. Every change applies at once; Undo takes it back while this window is open.",
        "", // Camera
        [
            new SettingsSection("shortcut", "Shortcut", "Starts a capture from anywhere",
            [
                SettingRow.WithSource(Hotkey, ctx => new CaptureHotkeySource(ctx.Settings, ctx.Services))
                    with
                    {
                        CustomEditor = ctx => new HotkeyField(ctx.Binding<HotkeyChord>(), ctx.Services.SuspendCaptureHotkey),
                        Status = ctx => new HotkeyStatusProvider(ctx.Services),
                    },
            ]),
            new SettingsSection("annotate", "Annotate", "After you pick a region", [new SettingRow(Annotate)]),
        ]);
}

/// <summary>
/// The capture shortcut row's value source: the setting through the settings service (so through the hotkey gate), and
/// the same chord recorded again (no settings change) retries a registration that failed or is paused.
/// </summary>
internal sealed class CaptureHotkeySource : IValueSource<HotkeyChord>
{
    private readonly SettingsService _settings;
    private readonly AppServices _services;
    private readonly SettingValueSource<HotkeyChord> _inner;

    public CaptureHotkeySource(SettingsService settings, AppServices services)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _inner = CaptureSettingsPage.Hotkey.SourceIn(settings);
    }

    public HotkeyChord Current => _inner.Current;

    public event Action? Changed
    {
        add => _inner.Changed += value;
        remove => _inner.Changed -= value;
    }

    public ValueTask<CommitResult> CommitAsync(HotkeyChord value, ChangeOrigin origin) =>
        value == _settings.Current.Capture.Hotkey ? new ValueTask<CommitResult>(_services.RetryCaptureHotkey(value)) : _inner.CommitAsync(value, origin);
}

/// <summary>
/// The capture shortcut's registration under its row (docs/SETTINGS.md 2.5): not registered (a conflict, an error) is
/// an error there and on the Shortcut entry of "On this page"; the hub's <c>capture</c> key puts the same on the rail.
/// Subscribed while the row exists, that is while the window is open.
/// </summary>
internal sealed class HotkeyStatusProvider : IStatusProvider
{
    private readonly AppServices _services;

    public HotkeyStatusProvider(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _services.HotkeyStatusChanged += OnStatusChanged;
    }

    public Validation? Message => _services.HotkeyStatus switch
    {
        null => new Validation(Severity.Info, "Not registered: test runs never take the global shortcut."),
        { Success: true } => null,
        { IsConflict: true } st => new Validation(Severity.Error, $"{st.Chord} does not work: another application already uses it. Record another shortcut."),
        var st => new Validation(Severity.Error, $"{st.Chord} does not work: Windows refused it (error {st.Win32Error}). Record another shortcut."),
    };

    public Attention Attention => _services.HotkeyStatus is { Success: false } st
        ? Shell.Attention.Error($"{st.Chord} could not be registered, so the shortcut does not work")
        : Shell.Attention.None;

    public event Action? Changed;

    public void Dispose() => _services.HotkeyStatusChanged -= OnStatusChanged;

    private void OnStatusChanged() => Changed?.Invoke();
}
