using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Settings.Rendering;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Settings.Editors;

/// <summary>
/// A number with a range (docs/SETTINGS.md 6): a slider that applies while it moves, a number box (72 px, mono,
/// right-aligned) and the unit in small secondary text. One undo entry per slider drag (thumb drag start to end). The
/// box commits on Enter or when it loses focus: empty or non-numeric restores the current value; a value is snapped
/// to the step and clamped, and a clamped value shows "Kept within 1 to 120" under the box for 2 s.
/// </summary>
internal sealed class SliderWithBox<T> : IRowEditor<T>
{
    public static readonly TimeSpan KeptWithinShownFor = TimeSpan.FromSeconds(2);

    private readonly IRowBinding<T> _binding;
    private readonly NumberRange _range;
    private readonly Grid _view;
    private readonly TextBlock _hint;
    private readonly DispatcherTimer _hintTimer;
    private object? _dragGroup;
    private bool _showing;

    public SliderWithBox(IRowBinding<T> binding)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _range = binding.Descriptor.Range ?? throw new InvalidOperationException($"{binding.Descriptor.Key} is a number without a range");
        if (typeof(T) != typeof(int) && typeof(T) != typeof(decimal) && typeof(T) != typeof(double))
            throw new InvalidOperationException($"{binding.Descriptor.Key}: a number editor needs int, decimal or double, not {typeof(T).Name}");

        Slider = new Slider
        {
            Minimum = (double)_range.Min,
            Maximum = (double)_range.Max,
            SmallChange = (double)_range.Step,
            LargeChange = (double)Math.Max(_range.Step, (_range.Max - _range.Min) / 10),
            TickFrequency = (double)_range.Step,
            IsSnapToTickEnabled = true,
            Width = 132,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(Slider, binding.Descriptor.Name);
        Box = new TextBox
        {
            Classes = { "number" },
            Width = 72,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        Avalonia.Automation.AutomationProperties.SetName(Box, binding.Descriptor.Name);
        var unit = Ui.Text(_range.Unit, 12, FontWeight.Normal, "TextSecondary");
        unit.VerticalAlignment = VerticalAlignment.Center;
        unit.Margin = new Thickness(8, 0, 0, 0);
        unit.IsVisible = !string.IsNullOrEmpty(_range.Unit);
        _hint = Ui.Text(KeptWithinText, 12, FontWeight.Normal, "WarningText");
        _hint.FontStyle = FontStyle.Italic;
        _hint.HorizontalAlignment = HorizontalAlignment.Right;
        _hint.Margin = new Thickness(0, 4, 0, 0);
        _hint.IsVisible = false;

        _view = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _view.Children.Add(Slider);
        Grid.SetColumn(Box, 1);
        _view.Children.Add(Box);
        Grid.SetColumn(unit, 2);
        _view.Children.Add(unit);
        Grid.SetRow(_hint, 1);
        Grid.SetColumn(_hint, 0);
        Grid.SetColumnSpan(_hint, 3);
        _view.Children.Add(_hint);

        _hintTimer = new DispatcherTimer { Interval = KeptWithinShownFor };
        _hintTimer.Tick += (_, _) =>
        {
            _hintTimer.Stop();
            _hint.IsVisible = false;
        };

        Show(binding.Value);
        // Thumb drags are routed events: one history group per drag, opened and closed on the slider.
        Slider.AddHandler(Thumb.DragStartedEvent, (_, _) => _dragGroup = new object());
        Slider.AddHandler(Thumb.DragCompletedEvent, (_, _) => _dragGroup = null);
        Slider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_showing) _ = CommitSliderAsync();
        };
        Box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _ = CommitBoxAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                ShowText(_binding.Value);
                e.Handled = true;
            }
        };
        Box.LostFocus += (_, _) => _ = CommitBoxAsync();
    }

    public Slider Slider { get; }

    public TextBox Box { get; }

    public Control View => _view;

    public Control FocusTarget => Slider;

    public bool BelowText => false;

    /// <summary>"Kept within 1 to 120"; shown under the box after a clamped entry.</summary>
    public string KeptWithinText => $"Kept within {Format(_range.Min)} to {Format(_range.Max)}";

    public bool IsKeptWithinShown => _hint.IsVisible;

    /// <summary>The group of the slider drag in progress (harness: one undo entry per drag).</summary>
    public object? DragGroup => _dragGroup;

    public void Show(T value)
    {
        _showing = true;
        try
        {
            Slider.Value = (double)ToDecimal(value);
            ShowText(value);
        }
        finally
        {
            _showing = false;
        }
    }

    public void Drive(T value) => Slider.Value = (double)ToDecimal(value);

    /// <summary>The box's commit (Enter, losing focus, and the harness): parse, snap, clamp, commit.</summary>
    public Task CommitBoxAsync() => CommitTextAsync(Box.Text);

    private async Task CommitTextAsync(string? text)
    {
        var parsed = Parse(text);
        if (parsed == null)
        {
            ShowText(_binding.Value);
            return;
        }
        var snapped = Snap(parsed.Value, out bool clamped);
        if (clamped)
        {
            _hint.IsVisible = true;
            _hintTimer.Stop();
            _hintTimer.Start();
        }
        var value = FromDecimal(snapped);
        if (EqualityComparer<T>.Default.Equals(value, _binding.Value))
        {
            ShowText(value);
            return;
        }
        var r = await _binding.CommitAsync(value);
        Show(r.Applied ? value : _binding.Value);
    }

    private async Task CommitSliderAsync()
    {
        var value = FromDecimal(Snap((decimal)Slider.Value, out _));
        ShowText(value);
        if (EqualityComparer<T>.Default.Equals(value, _binding.Value)) return;
        var r = await _binding.CommitAsync(value, _dragGroup);
        if (!r.Applied) Show(_binding.Value);
    }

    private void ShowText(T value) => Box.Text = Format(ToDecimal(value));

    private static decimal? Parse(string? text) => NumberEntry.Parse(text, CultureInfo.CurrentCulture);

    private decimal Snap(decimal v, out bool clamped)
    {
        clamped = v < _range.Min || v > _range.Max;
        var c = Math.Clamp(v, _range.Min, _range.Max);
        if (_range.Step > 0) c = _range.Min + Math.Round((c - _range.Min) / _range.Step, MidpointRounding.AwayFromZero) * _range.Step;
        return Math.Clamp(c, _range.Min, _range.Max);
    }

    private static string Format(decimal d) => d.ToString("0.##", CultureInfo.CurrentCulture);

    private static decimal ToDecimal(T value) => value switch
    {
        int i => i,
        decimal d => d,
        double x => (decimal)x,
        _ => 0,
    };

    private static T FromDecimal(decimal d)
    {
        if (typeof(T) == typeof(int)) return (T)(object)(int)Math.Round(d);
        if (typeof(T) == typeof(double)) return (T)(object)(double)d;
        return (T)(object)d;
    }
}

/// <summary>What the number box accepts (docs/SETTINGS.md 6).</summary>
internal static class NumberEntry
{
    /// <summary>
    /// A number as typed in <paramref name="culture"/>: a sign and that culture's decimal separator, no thousands
    /// separators (in de-DE "12.4" is not 124: a group separator would turn a mistyped decimal into a much larger number).
    /// Null for anything else, which restores the current value.
    /// </summary>
    public static decimal? Parse(string? text, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        if (string.IsNullOrWhiteSpace(text)) return null;
        const NumberStyles style = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        return decimal.TryParse(text.Trim(), style, culture, out var v) ? v : null;
    }
}