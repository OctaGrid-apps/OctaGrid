using Avalonia;
using Avalonia.Controls;

namespace OctaGrid.Client.Controls;

/// <summary>
/// Children side by side in rows, by their <see cref="OrderProperty" /> instead of their place in the list. A new order
/// then only moves them; an ItemsControl would build the view of each moved item again.
/// </summary>
public class SortedWrapPanel : Panel
{
    public static readonly AttachedProperty<int> OrderProperty =
        AvaloniaProperty.RegisterAttached<SortedWrapPanel, Control, int>("Order");

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<SortedWrapPanel, double>(nameof(Spacing));

    private readonly List<(Control Child, Rect Bounds)> _places = [];

    static SortedWrapPanel()
    {
        AffectsMeasure<SortedWrapPanel>(SpacingProperty);
        AffectsParentMeasure<SortedWrapPanel>(OrderProperty);
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public static int GetOrder(Control control) => control.GetValue(OrderProperty);

    public static void SetOrder(Control control, int value) => control.SetValue(OrderProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        _places.Clear();
        var x = 0d;
        var y = 0d;
        var width = 0d;
        var rowHeight = 0d;
        foreach (var child in Children)
        {
            child.Measure(availableSize);
        }

        foreach (var child in Children.Where(c => c.IsVisible).OrderBy(GetOrder))
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > availableSize.Width)
            {
                x = 0;
                y += rowHeight + Spacing;
                rowHeight = 0;
            }

            _places.Add((child, new Rect(new Point(x, y), size)));
            width = Math.Max(width, x + size.Width);
            rowHeight = Math.Max(rowHeight, size.Height);
            x += size.Width + Spacing;
        }

        return new Size(width, y + rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (child, bounds) in _places)
        {
            child.Arrange(bounds);
        }

        return finalSize;
    }
}
