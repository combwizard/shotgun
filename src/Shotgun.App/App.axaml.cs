using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Shotgun.App;

public sealed partial class App : Application
{
    /// <summary>The composition root, created once the framework is up.</summary>
    internal static AppHost Host { get; private set; } = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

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
