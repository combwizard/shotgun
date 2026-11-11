using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Shotgun.App.Settings.Pages;
using Shotgun.Core.Editor;
using Shotgun.Core.Imaging;

namespace Shotgun.App.Settings.Controls;

/// <summary>
/// The editor's default colour (docs/SETTINGS.md 4.2, 4.3): the editor palette as swatches in a list (one Tab stop,
/// arrows move and select), the selected one ringed. The "accent" swatch shows the fixed accent, the colour an
/// "accent" annotation is exported in. A colour that is not in the palette (a hand-edited #RRGGBB) selects nothing.
/// </summary>
internal sealed class PaletteField : IRowEditor<string>
{
    private readonly IRowBinding<string> _binding;
    private bool _showing;

    public PaletteField(IRowBinding<string> binding, Color fixedAccent)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        List = new ListBox
        {
            Classes = { "palette" },
            SelectionMode = SelectionMode.Single,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 }),
        };
        Avalonia.Automation.AutomationProperties.SetName(List, binding.Descriptor.Name);
        for (int i = 0; i < EditorPalette.Keys.Count; i++)
        {
            var key = EditorPalette.Keys[i];
            var fill = new Ellipse { Width = 20, Height = 20, StrokeThickness = 1 };
            fill.Bind(Shape.StrokeProperty, fill.GetResourceObservable("SwatchStroke"));
            if (key == EditorPalette.AccentKey) fill.Fill = new SolidColorBrush(fixedAccent);
            else if (Argb.TryParse(key, out var c)) fill.Fill = new SolidColorBrush(Color.FromUInt32(c.Value));
            var ring = new Ellipse { Width = 28, Height = 28, StrokeThickness = 2, Classes = { "swatchRing" } };
            var item = new ListBoxItem { Content = new Grid { Width = 28, Height = 28, Children = { ring, fill } } };
            ToolTip.SetTip(item, EditorPalette.Names[i]);
            Avalonia.Automation.AutomationProperties.SetName(item, EditorPalette.Names[i]);
            List.Items.Add(item);
        }
        Show(binding.Value);
        List.SelectionChanged += async (_, _) =>
        {
            if (_showing || List.SelectedIndex < 0) return;
            var r = await _binding.CommitAsync(EditorPalette.Keys[List.SelectedIndex]);
            if (!r.Applied) Show(_binding.Value);
        };
    }

    public ListBox List { get; }

    public Control View => List;

    public Control FocusTarget => List;

    public bool BelowText => false;

    public string? SelectedKey => List.SelectedIndex >= 0 ? EditorPalette.Keys[List.SelectedIndex] : null;

    public void Show(string value)
    {
        _showing = true;
        try
        {
            List.SelectedIndex = IndexOf(value);
        }
        finally
        {
            _showing = false;
        }
    }

    public void Drive(string value) => List.SelectedIndex = IndexOf(value);

    private static int IndexOf(string value)
    {
        var key = EditorPalette.Normalize(value);
        for (int i = 0; i < EditorPalette.Keys.Count; i++)
        {
            if (string.Equals(EditorPalette.Keys[i], key, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }
}
