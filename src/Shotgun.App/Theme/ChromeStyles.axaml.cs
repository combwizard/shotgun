using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace Shotgun.App.Theme;

/// <summary>The editor toolbar's and the toast's styles (docs/SETTINGS.md 5.4); see ChromeStyles.axaml.</summary>
public sealed partial class ChromeStyles : Styles
{
    public ChromeStyles() => AvaloniaXamlLoader.Load(this);
}
