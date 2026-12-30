using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace OctaGrid.Client.Controls;

/// <summary>
/// Rows of equal columns. A child spans one column or several and is as tall as the tallest of its row; when the next
/// one does not fit, the children of a row share the columns it would leave empty.
/// </summary>
public class CardRowsPanel : Panel
{
    public static readonly StyledProperty<int> ColumnsProperty =
        AvaloniaProperty.Register<CardRowsPanel, int>(nameof(Columns), 1);

    public static readonly StyledProperty<double> ColumnSpacingProperty =
        AvaloniaProperty.Register<CardRowsPanel, double>(nameof(ColumnSpacing));

    public static readonly StyledProperty<double> RowSpacingProperty =
        AvaloniaProperty.Register<CardRowsPanel, double>(nameof(RowSpacing));

    public static readonly AttachedProperty<int> SpanProperty =
        AvaloniaProperty.RegisterAttached<CardRowsPanel, Control, int>("Span", 1);

    /// <summary>Where a child goes: lower first, equal ones in the order of the children.</summary>
    public static readonly AttachedProperty<int> OrderProperty =
        AvaloniaProperty.RegisterAttached<CardRowsPanel, Control, int>("Order");

    static CardRowsPanel()
    {
        AffectsMeasure<CardRowsPanel>(ColumnsProperty, ColumnSpacingProperty, RowSpacingProperty);
        AffectsParentMeasure<CardRowsPanel>(SpanProperty, OrderProperty);
    }

    public int Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public double ColumnSpacing
    {
        get => GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    public double RowSpacing
    {
        get => GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    public static int GetSpan(Control child) => child.GetValue(SpanProperty);

    public static void SetSpan(Control child, int span) => child.SetValue(SpanProperty, span);

    public static int GetOrder(Control child) => child.GetValue(OrderProperty);

    public static void SetOrder(Control child, int order) => child.SetValue(OrderProperty, order);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = 0d;
        var height = 0d;
        foreach (var row in Rows())
        {
            foreach (var (child, childWidth) in Widths(row, availableSize.Width))
            {
                child.Measure(new Size(childWidth, double.PositiveInfinity));
            }

            width = Math.Max(width, row.Sum(c => c.DesiredSize.Width) + ColumnSpacing * (row.Count - 1));
            height += (height > 0 ? RowSpacing : 0) + row.Max(c => c.DesiredSize.Height);
        }

        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = 0d;
        var scale = LayoutHelper.GetLayoutScale(this);
        foreach (var row in Rows())
        {
            var x = 0d;
            var height = row.Max(c => c.DesiredSize.Height);
            foreach (var (child, width) in Widths(row, finalSize.Width))
            {
                // Both edges are rounded here: layout rounding would round a fractional width up and push the last card
                // of a row past the panel.
                var left = LayoutHelper.RoundLayoutValue(x, scale);
                child.Arrange(new Rect(left, y, LayoutHelper.RoundLayoutValue(x + width, scale) - left, height));
                x += width + ColumnSpacing;
            }

            y += height + RowSpacing;
        }

        return finalSize;
    }

    private int Count => Math.Max(1, Columns);

    private int SpanOf(Control child) => Math.Clamp(GetSpan(child), 1, Count);

    private IEnumerable<List<Control>> Rows()
    {
        var row = new List<Control>();
        var used = 0;
        foreach (var child in Children.Where(c => c.IsVisible).OrderBy(GetOrder))
        {
            var span = SpanOf(child);
            if (used + span > Count)
            {
                yield return row;
                row = [];
                used = 0;
            }

            row.Add(child);
            used += span;
        }

        if (row.Count > 0)
        {
            yield return row;
        }
    }

    // A full row follows the column grid, so that it lines up with the rows around it.
    private IEnumerable<(Control Child, double Width)> Widths(List<Control> row, double width)
    {
        var used = row.Sum(SpanOf);
        var column = Math.Max(0, (width - ColumnSpacing * (Count - 1)) / Count);
        var shared = Math.Max(0, width - ColumnSpacing * (row.Count - 1));
        return row.Select(child => (child, used == Count
            ? column * SpanOf(child) + ColumnSpacing * (SpanOf(child) - 1)
            : shared * SpanOf(child) / used));
    }
}
