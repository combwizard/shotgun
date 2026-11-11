using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Settings.Rendering;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Settings.Editors;

/// <summary>
/// A choice as a list (docs/SETTINGS.md 2.4, 6): one Tab stop, arrows move and select, Home and End jump (a
/// <see cref="ListBox"/> in Avalonia 12 has <c>KeyboardNavigation.TabNavigation</c> Once). Selecting commits; a
/// refusal selects the current value again.
/// </summary>
internal abstract class ChoiceEditor<T> : IRowEditor<T>
{
    private readonly IRowBinding<T> _binding;
    private readonly IReadOnlyList<Choice<T>> _choices;
    private bool _showing;

    protected ChoiceEditor(IRowBinding<T> binding, string listClass)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _choices = binding.Descriptor.Choices ?? throw new InvalidOperationException($"{binding.Descriptor.Key} is a choice without choices");
        List = new ListBox { Classes = { listClass }, SelectionMode = SelectionMode.Single };
        Avalonia.Automation.AutomationProperties.SetName(List, binding.Descriptor.Name);
        foreach (var c in _choices)
        {
            var item = new ListBoxItem { Content = ItemContent(c) };
            Avalonia.Automation.AutomationProperties.SetName(item, c.Label);
            if (!string.IsNullOrEmpty(c.Description)) Avalonia.Automation.AutomationProperties.SetHelpText(item, c.Description);
            List.Items.Add(item);
        }
        Show(binding.Value);
        List.SelectionChanged += async (_, _) =>
        {
            if (_showing || List.SelectedIndex < 0) return;
            var r = await _binding.CommitAsync(_choices[List.SelectedIndex].Value);
            if (!r.Applied) Show(_binding.Value);
        };
    }

    public ListBox List { get; }

    public IReadOnlyList<Choice<T>> Choices => _choices;

    public abstract Control View { get; }

    public Control FocusTarget => List;

    public abstract bool BelowText { get; }

    /// <summary>The item of a choice (harness and tests).</summary>
    public ListBoxItem ItemFor(T value) => (ListBoxItem)List.Items[IndexOf(value)]!;

    public void Show(T value)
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

    public void Drive(T value) => List.SelectedIndex = IndexOf(value);

    protected abstract Control ItemContent(Choice<T> choice);

    private int IndexOf(T value)
    {
        var eq = EqualityComparer<T>.Default;
        for (int i = 0; i < _choices.Count; i++)
        {
            if (eq.Equals(_choices[i].Value, value)) return i;
        }
        return -1;
    }
}

/// <summary>Choice cards (docs/SETTINGS.md 6): a grid of cards with a title and a one-line description, under the
/// row's text. Up to three per line. The selected card has a 2 px border and a check mark beside its title, not only
/// another hue (ShellStyles); each card's description is its automation help text.</summary>
internal sealed class ChoiceCards<T> : ChoiceEditor<T>
{
    public ChoiceCards(IRowBinding<T> binding) : base(binding, "choices")
    {
        int columns = Math.Min(3, Math.Max(1, Choices.Count));
        List.ItemsPanel = new FuncTemplate<Panel?>(() => new UniformGrid { Columns = columns });
        List.Margin = new Thickness(-5, 10, -5, 0); // the items' 5 px gutters line the cards up with the row text
    }

    public override Control View => List;

    public override bool BelowText => true;

    protected override Control ItemContent(Choice<T> choice)
    {
        var title = Ui.Text(choice.Label, 13, FontWeight.SemiBold, "TextPrimary");
        title.Classes.Add("choiceTitle");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        // The check mark always takes its space (only its opacity changes), so selecting moves nothing.
        var check = new TextBlock { Text = Ui.CheckGlyph, Classes = { "choiceCheck" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(check, Dock.Right);
        var head = new DockPanel { Children = { check, title } };
        var panel = new StackPanel { Spacing = 2, Children = { head } };
        if (!string.IsNullOrEmpty(choice.Description))
        {
            var d = Ui.Text(choice.Description, 11.5, FontWeight.Normal, "TextSecondary", wrap: true);
            panel.Children.Add(d);
        }
        return panel;
    }
}

/// <summary>A segmented control (docs/SETTINGS.md 4.2): short labels side by side in the control column.</summary>
internal sealed class Segments<T> : ChoiceEditor<T>
{
    private readonly Border _frame;

    public Segments(IRowBinding<T> binding) : base(binding, "segments")
    {
        List.ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 });
        _frame = new Border
        {
            Classes = { "segmentsFrame" },
            Child = List,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public override Control View => _frame;

    public override bool BelowText => false;

    protected override Control ItemContent(Choice<T> choice)
    {
        // No local foreground: the selected segment's accent text comes from the window's styles.
        return new TextBlock { Text = choice.Label, Classes = { "segmentText" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }
}
