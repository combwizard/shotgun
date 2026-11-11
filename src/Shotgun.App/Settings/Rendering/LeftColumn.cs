using Avalonia;
using Avalonia.Controls;

namespace Shotgun.App.Settings.Rendering;

/// <summary>
/// Holds its child at the left, as wide as the space allows up to <see cref="MaxChildWidth"/> (the page's content
/// width, docs/SETTINGS.md 2.1). A plain <c>MaxWidth</c> with left alignment would size the content to its own
/// desired width instead of filling the column, and with stretch alignment it would centre it.
/// </summary>
internal sealed class LeftColumn : Decorator
{
    public double MaxChildWidth { get; set; } = double.PositiveInfinity;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child == null) return default;
        Child.Measure(availableSize.WithWidth(Math.Min(availableSize.Width, MaxChildWidth)));
        return Child.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(0, 0, Math.Min(finalSize.Width, MaxChildWidth), finalSize.Height));
        return finalSize;
    }
}
