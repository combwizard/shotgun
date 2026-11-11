using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Settings.Rendering;
using Shotgun.Core.Output;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Settings.Controls;

/// <summary>
/// The file name pattern (docs/SETTINGS.md 6), under the row's text across the row: a mono text box, the token chips
/// (a click inserts the token at the caret), the live preview of the name an image saved now would get, and a note
/// when the name had to be changed (characters Windows does not allow, a reserved device name, the length). Every valid
/// edit applies at once and typing while the focus stays in the box is one undo entry; an invalid pattern stays in the
/// box with its message under the row while the setting keeps its last valid value (the preview is dimmed then). Esc
/// puts the pattern in use back. As with the generic text editor, a value from another writer (an undo, which also
/// focuses the box) replaces the text, and the box's own undo stays the box's.
/// </summary>
internal sealed class PatternField : IRowEditor<string>
{
    private readonly IRowBinding<string> _binding;
    private readonly Func<string, SanitizedName> _preview;
    private readonly StackPanel _view;
    private readonly TextBlock _previewName;
    private readonly TextBlock _note;
    private object? _focusGroup;
    private bool _showing;

    public PatternField(IRowBinding<string> binding, Func<string, SanitizedName> preview)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _preview = preview ?? throw new ArgumentNullException(nameof(preview));
        Box = new TextBox { Classes = { "pattern" }, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(Box, binding.Descriptor.Name);

        Chips = new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var t in FileNamePattern.Tokens)
        {
            // Not focusable: a click leaves the focus (and the caret) in the box, so the token lands where the caret is and
            // typing goes on as one undo entry; twelve chips would also be twelve Tab stops. Tokens can be typed too.
            var chip = new Button { Classes = { "chip" }, Content = t.Token, Focusable = false, IsTabStop = false };
            ToolTip.SetTip(chip, $"{t.Token}: {t.Description}");
            Avalonia.Automation.AutomationProperties.SetName(chip, $"Insert {t.Token}, {t.Description}");
            chip.Click += (_, _) => InsertToken(t.Token);
            Chips.Children.Add(chip);
        }

        var label = Ui.Text("Preview", 12, FontWeight.Normal, "TextSecondary");
        label.VerticalAlignment = VerticalAlignment.Center;
        _previewName = Ui.Text("", 12, FontWeight.Normal, "TextPrimary");
        _previewName.FontFamily = Ui.MonoFont;
        _previewName.TextTrimming = TextTrimming.CharacterEllipsis;
        _previewName.VerticalAlignment = VerticalAlignment.Center;
        _previewName.Margin = new Thickness(8, 0, 0, 0);
        var previewLine = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { label, _previewName } };
        DockPanel.SetDock(label, Dock.Left);
        _note = Ui.Text(null, 12, FontWeight.Normal, "TextSecondary", wrap: true);
        _note.FontStyle = FontStyle.Italic;
        _note.Margin = new Thickness(0, 4, 0, 0);
        _note.IsVisible = false;

        _view = new StackPanel
        {
            // Under the row's text, ending where every control column ends (before the reset button's column).
            Margin = new Thickness(0, 10, RowView.ResetColumnWidth, 0),
            Children = { Box, Chips, previewLine, _note },
        };

        Show(binding.Value);
        Box.GotFocus += (_, _) => _focusGroup = new object();
        Box.LostFocus += (_, _) => _focusGroup = null;
        // Not TextChanged: in Avalonia 12 it is raised asynchronously, after the new text has rendered (FRICTION P3-7).
        Box.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            UpdatePreview();
            if (!_showing) Pending = OnTypedAsync();
        };
        // Tunnel: before the text box's own key handling.
        Box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && Box.Text != _binding.Value)
            {
                Show(_binding.Value);
                _binding.ShowEntryMessage(null);
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    public TextBox Box { get; }

    public WrapPanel Chips { get; }

    public Control View => _view;

    public Control FocusTarget => Box;

    public bool BelowText => true;

    /// <summary>The preview line: "2026-11-11_14-03-22.png" (harness).</summary>
    public string PreviewText => _previewName.Text ?? "";

    /// <summary>The note under the preview, or "" (harness).</summary>
    public string NoteText => _note.IsVisible ? _note.Text ?? "" : "";

    /// <summary>The preview is dimmed: the pattern in the box is not valid (harness).</summary>
    public bool PreviewDimmed => _previewName.Opacity < 1;

    /// <summary>Completes when the last edit was committed or refused (harness).</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    public void Show(string value)
    {
        // Typing commits on every valid keystroke, so the value that comes back equals the text and nothing moves. A
        // different value is another writer's (an undo or redo, which also focuses the box): it must show.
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
        UpdatePreview();
    }

    public void Drive(string value) => Box.Text = value;

    /// <summary>A token chip: inserts the token at the caret (the chips never take the focus, so the caret stays).</summary>
    public void InsertToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var text = Box.Text ?? "";
        int at = Math.Clamp(Box.CaretIndex, 0, text.Length);
        Box.Text = text.Insert(at, token);
        Box.CaretIndex = at + token.Length;
    }

    private async Task OnTypedAsync()
    {
        var text = Box.Text ?? "";
        if (text == _binding.Value)
        {
            _binding.ShowEntryMessage(null);
            return;
        }
        // An invalid pattern is not committed: the row validates it, shows why under the row and keeps the old one.
        await _binding.CommitAsync(text, _focusGroup);
    }

    private void UpdatePreview()
    {
        var text = Box.Text ?? "";
        // The pattern in use is what files get, even a stored one the row would refuse (an unknown token is written as
        // text): its preview is real, not dimmed. Only an entry that is not in use yet is dimmed.
        var real = FileNamePattern.Validate(text).IsValid || text == _binding.Value;
        var name = _preview(text);
        _previewName.Text = name.Name + ".png";
        ToolTip.SetTip(_previewName, name.Name + ".png");
        _previewName.Opacity = real ? 1 : 0.5;
        _note.IsVisible = real && name.Changed;
        _note.Text = real && name.Changed ? Capitalize(string.Join("; ", name.Changes)) + "." : null;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>
/// The file name row's line for a stored pattern the row would refuse (hand-edited, or from another version): it is the
/// pattern in use, made safe when it is used (docs/SETTINGS.md 3.1: an unknown token is written as text), so the row
/// says that, not that "the last valid pattern stays in use". Raises no attention: nothing is broken.
/// </summary>
internal sealed class StoredPatternStatus : IStatusProvider
{
    private readonly IRowBinding<string> _binding;

    public StoredPatternStatus(IRowBinding<string> binding)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _binding.ValueChanged += OnValueChanged;
    }

    public Validation? Message => Describe(_binding.Value);

    public Shell.Attention Attention => Shell.Attention.None;

    public event Action? Changed;

    /// <summary>The line for a pattern in use, or null when it is valid.</summary>
    public static Validation? Describe(string pattern)
    {
        var r = FileNamePattern.Validate(pattern);
        if (r.IsValid) return null;
        string what = r.UnknownTokens.Count switch
        {
            0 => "it leaves no usable name, so files are named with the default pattern",
            1 => $"Shotgun does not know {r.UnknownTokens[0]}, so it is written into file names as text",
            _ => $"Shotgun does not know {string.Join(", ", r.UnknownTokens.Distinct(StringComparer.Ordinal))}, so they are written into file names as text",
        };
        return new Validation(Severity.Warning, $"This saved pattern is the one in use: {what}. Edit it, or reset it to the default.");
    }

    public void Dispose() => _binding.ValueChanged -= OnValueChanged;

    private void OnValueChanged() => Changed?.Invoke();
}
