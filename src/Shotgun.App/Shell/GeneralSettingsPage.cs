using System.Reflection;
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

    public static IReadOnlyList<SettingDescriptor> Descriptors { get; } = [Theme, LaunchAtSignIn];

    public static SettingsPage Build()
    {
        var version = typeof(GeneralSettingsPage).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        return new SettingsPage(Id, "General", "Look and start-up",
            "How Shotgun looks and when it starts. Every change applies at once; Undo takes it back while this window is open.",
            "",
            [
                new SettingsSection("theme", "Theme", "How the app looks", [new SettingRow(Theme)]),
                new SettingsSection("startup", "Start-up", null,
                [
                    SettingRow.WithSource(LaunchAtSignIn, ctx => new LaunchAtSignInSource(ctx.Settings, ctx.Services.StartupRegistration, Environment.ProcessPath ?? "Shotgun.exe"))
                        with { Status = ctx => new StartupStatus(ctx) },
                ]),
                new SettingsSection("about", "About", null,
                [
                    new InfoRow("about.version", $"Shotgun {version}", StackVersions(), OpenLogsButton),
                ]),
            ]);
    }

    private static string StackVersions() =>
        $"Avalonia {typeof(Window).Assembly.GetName().Version?.ToString(3) ?? "?"} · .NET {Environment.Version.ToString(3)}";

    private static Button OpenLogsButton(ScreenContext context)
    {
        var b = new Button { Content = "Open logs folder", Classes = { "text" }, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(b, "The log files are useful when something went wrong");
        b.Click += (_, _) => context.Services.OpenLogsFolder();
        return b;
    }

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

        public Attention Attention => Message == null ? Shell.Attention.None : Shell.Attention.Warning(Message.Message);

        public event Action? Changed;

        public void Dispose()
        {
            if (_source != null) _source.StateChanged -= OnStateChanged;
        }

        private void OnStateChanged() => Changed?.Invoke();
    }
}
