using Avalonia.Controls;
using Avalonia.Layout;
using Shotgun.App.Settings.Pages;

namespace Shotgun.App.Settings.Editors;

/// <summary>
/// The switch row's control (docs/SETTINGS.md 6): Fluent's switch (40 x 20, re-coloured), right-aligned. A refused
/// change puts the switch back; the reason shows under the row.
/// </summary>
internal sealed class ToggleEditor : IRowEditor<bool>
{
    private readonly IRowBinding<bool> _binding;
    private readonly ToggleSwitch _switch;
    private bool _showing;

    public ToggleEditor(IRowBinding<bool> binding)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _switch = new ToggleSwitch
        {
            OnContent = null,
            OffContent = null,
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(_switch, binding.Descriptor.Name);
        Show(binding.Value);
        _switch.IsCheckedChanged += async (_, _) =>
        {
            if (_showing) return;
            var r = await _binding.CommitAsync(_switch.IsChecked == true);
            if (!r.Applied) Show(_binding.Value);
        };
    }

    public Control View => _switch;

    public Control FocusTarget => _switch;

    public bool BelowText => false;

    public ToggleSwitch Switch => _switch;

    public void Show(bool value)
    {
        _showing = true;
        try
        {
            _switch.IsChecked = value;
        }
        finally
        {
            _showing = false;
        }
    }

    public void Drive(bool value) => _switch.IsChecked = value;
}
