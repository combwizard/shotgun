using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace Shotgun.App.Shell;

/// <summary>The main window's own styles (docs/SETTINGS.md 5.4); see ShellStyles.axaml. Loaded by the window only.</summary>
public sealed partial class ShellStyles : Styles
{
    public ShellStyles() => AvaloniaXamlLoader.Load(this);
}
