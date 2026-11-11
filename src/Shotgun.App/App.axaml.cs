using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Shotgun.App.Theme;

namespace Shotgun.App;

public sealed partial class App : Application
{
    /// <summary>The composition root, created once the framework is up.</summary>
    internal static AppHost Host { get; private set; } = null!;

    /// <summary>Shotgun's palette and accent as application resources (docs/SETTINGS.md 5).</summary>
    internal static ShotgunTheme Theme { get; private set; } = null!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Theme = ShotgunTheme.Install(this, AccentCandidates.Default);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Host = new AppHost(this, desktop, Program.Startup);
            Host.Start();
        }
    }
}
