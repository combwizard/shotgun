using Avalonia.Controls;
using Avalonia.Layout;
using Shotgun.App.Settings;
using Shotgun.App.Settings.Pages;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Shell;

/// <summary>
/// The General page (docs/SETTINGS.md 4.3): the app theme, launch at sign-in and About. Its descriptors are declared
/// once here; the row, reset, undo, deep links, the self-test and the coverage test all come from them.
/// </summary>
internal static class GeneralSettingsPage
{
    public const string Id = "general";

    public static readonly SettingDescriptor<ThemePreference> Theme = new(
        new("general.theme"), "App theme",
        "The main window, the editor toolbar and notifications. The capture frame always keeps its own colours.",
        EditorHint.Choice,
        new(s => s.General.Theme, (s, v) => s with { General = s.General with { Theme = v } }),
        ThemePreference.Dark)
    {
        Choices =
        [
            new(ThemePreference.Dark, "Dark", "Dark surfaces, the default"),
            new(ThemePreference.Light, "Light", "Light surfaces"),
            new(ThemePreference.System, "Follow Windows", "Light or dark, as Windows is set"),
        ],
        Keywords = ["dark", "light", "appearance", "colour", "mode"],
    };

    public static readonly SettingDescriptor<bool> LaunchAtSignIn = new(
        new("general.launchAtSignIn"), "Launch at sign-in",
        "Start Shotgun in the tray when you sign in to Windows.",
        EditorHint.Toggle,
        new(s => s.General.LaunchAtSignIn, (s, v) => s with { General = s.General with { LaunchAtSignIn = v } }),
        false)
    {
        Keywords = ["startup", "start", "boot", "run"],
    };

    public static SettingsPage Build()
    {
        return new SettingsPage(Id, "General", "Look and start-up",
            "How Shotgun looks and when it starts. Every change applies at once; Undo takes it back while this window is open.",
            "",
            [
                new SettingsSection("theme", "Theme", "How the app looks", [new SettingRow(Theme)]),
                new SettingsSection("startup", "Start-up", null,
                [
                    SettingRow.WithSource(LaunchAtSignIn, ctx => new LaunchAtSignInSource(ctx.Settings, ctx.Services.StartupRegistration, AppServices.ExePath, ctx.Services.ReportStartupState))
                        with { Status = ctx => new StartupStatus(ctx) },
                ]),
                new SettingsSection("about", "About", null,
                [
                    new InfoRow("about.version", $"Shotgun {AppInfo.Version}", $"{AppInfo.Build} · {AppInfo.StackVersions}", OpenLogsButton),
                    new InfoRow("about.licences", "Licences", "Shotgun is free software under the MIT License. The software it includes has its own licences.", OpenLicencesButton),
                ]),
            ]);
    }

    private static Button OpenLogsButton(ScreenContext context)
    {
        var b = new Button { Content = "Open logs folder", Classes = { "text" }, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(b, "The log files are useful when something went wrong");
        b.Click += (_, _) => context.Services.OpenLogsFolder();
        return b;
    }

    private static Button OpenLicencesButton(ScreenContext context)
    {
        var b = new Button { Content = "Open licences", Classes = { "text" }, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(b, "Opens a text file with every licence");
        b.Click += (_, _) => context.Services.OpenLicences();
        return b;
    }

    /// <summary>The hub's key for launch at sign-in (the row's id): the host keeps it current from every read of the
    /// registration, also the one when the window opens, so the rail shows it before the General page is visited.</summary>
    public static string StartupAttentionKey => SettingsLink.To(Id, LaunchAtSignIn.Key.Path);

    /// <summary>The attention for a state of the registration: one Windows will not use (turned off in Task Manager,
    /// or for another copy) needs attention.</summary>
    public static Attention StartupAttention(StartupState? st) => st is { Registered: true, Effective: false }
        ? Shell.Attention.Warning(LaunchAtSignInSource.Describe(st))
        : Shell.Attention.None;

    /// <summary>A registration Windows will not use (turned off in Task Manager, or for another copy) shows a warning.</summary>
    private sealed class StartupStatus : IStatusProvider
    {
        private readonly LaunchAtSignInSource? _source;

        public StartupStatus(RowContext context)
        {
            _source = context.Binding<bool>().Source as LaunchAtSignInSource;
            if (_source != null) _source.StateChanged += OnStateChanged;
        }

        public Validation? Message => _source?.State is { Registered: true, Effective: false } st
            ? new Validation(Severity.Warning, LaunchAtSignInSource.Describe(st))
            : null;

        public Attention Attention => StartupAttention(_source?.State);

        public event Action? Changed;

        public void Dispose()
        {
            if (_source != null) _source.StateChanged -= OnStateChanged;
        }

        private void OnStateChanged() => Changed?.Invoke();
    }
}
