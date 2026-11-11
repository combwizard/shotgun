using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Shotgun.App.Settings.Pages;

namespace Shotgun.App.Settings.Editors;

/// <summary>
/// A text setting (docs/SETTINGS.md 4.1, 6). Every valid edit applies at once; an invalid one stays in the box with
/// its message under the row while the setting keeps its last valid value. Typing while the focus stays in the box is
/// one undo entry. The box keeps its own undo (Ctrl+Z inside it is not the window's). A value that comes back from
/// another writer (an undo or redo, which also focuses the box) replaces the text.
/// </summary>
internal sealed class TextEditor : IRowEditor<string>
{
    private readonly IRowBinding<string> _binding;
    private object? _focusGroup;
    private bool _showing;

    public TextEditor(IRowBinding<string> binding)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        Box = new TextBox { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 230 };
        Avalonia.Automation.AutomationProperties.SetName(Box, binding.Descriptor.Name);
        Show(binding.Value);
        Box.GotFocus += (_, _) => _focusGroup = new object();
        Box.LostFocus += (_, _) =>
        {
            _focusGroup = null;
            // Leaving the box with an invalid entry: it stays visible with its message (the setting is unchanged).
        };
        // Not TextChanged: in Avalonia 12 it is raised asynchronously, after the new text has rendered (FRICTION P3-7).
        Box.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty && !_showing) _ = OnTypedAsync();
        };
        Box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Box.Text != _binding.Value)
            {
                Show(_binding.Value);
                _binding.ShowEntryMessage(null);
                e.Handled = true;
            }
        };
    }

    public TextBox Box { get; }

    public Control View => Box;

    public Control FocusTarget => Box;

    public bool BelowText => false;

    public void Show(string value)
    {
        // Typing commits on every valid keystroke, so the value that comes back equals the text and nothing moves. A
        // different value is another writer's: an undo or redo, which also focuses the box (it must show the value).
        if (Box.Text == value) return;
        _showing = true;
        try
        {
            bool focused = Box.IsKeyboardFocusWithin;
            Box.Text = value;
            if (focused) Box.CaretIndex = value.Length;
        }
        finally
        {
            _showing = false;
        }
    }

    public void Drive(string value) => Box.Text = value;

    private async Task OnTypedAsync()
    {
        var text = Box.Text ?? "";
        if (text == _binding.Value)
        {
            _binding.ShowEntryMessage(null);
            return;
        }
        await _binding.CommitAsync(text, _focusGroup);
    }
}
