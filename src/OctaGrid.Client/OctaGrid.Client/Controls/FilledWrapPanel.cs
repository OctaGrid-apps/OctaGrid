using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace OctaGrid.Client.Controls;

/// <summary>
/// Children side by side, each at least as wide as it wants to be. A full row shares the room that is left, so that all
/// rows end at the same edge. A last row with room for another child is not stretched to that edge: it lines up with
/// the row above if its children are as wide as the ones there, and keeps its widths otherwise.
/// </summary>
public class FilledWrapPanel : Panel
{
    public static readonly StyledProperty<double> ItemSpacingProperty =
        AvaloniaProperty.Register<FilledWrapPanel, double>(nameof(ItemSpacing));

    public static readonly StyledProperty<double> LineSpacingProperty =
        AvaloniaProperty.Register<FilledWrapPanel, double>(nameof(LineSpacing));

    private List<List<(Control Child, double Width)>> _rows = [];

    static FilledWrapPanel()
    {
        AffectsMeasure<FilledWrapPanel>(ItemSpacingProperty, LineSpacingProperty);
    }

    public double ItemSpacing
    {
        get => GetValue(ItemSpacingProperty);
        set => SetValue(ItemSpacingProperty, value);
    }

    public double LineSpacing
    {
        get => GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        }

        _rows = Rows(availableSize.Width);
        var width = 0d;
        var height = 0d;
        foreach (var row in _rows)
        {
            width = Math.Max(width, WidthOf(row));
            height += (height > 0 ? LineSpacing : 0) + row.Max(c => c.Child.DesiredSize.Height);
        }

        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = 0d;
        var scale = LayoutHelper.GetLayoutScale(this);
        foreach (var row in _rows)
        {
            var x = 0d;
            var height = row.Max(c => c.Child.DesiredSize.Height);
            foreach (var (child, width) in row)
            {
                // Both edges are rounded here: layout rounding would round a fractional width up, past the edge.
                var left = LayoutHelper.RoundLayoutValue(x, scale);
                child.Arrange(new Rect(left, y, LayoutHelper.RoundLayoutValue(x + width, scale) - left, height));
                x += width + ItemSpacing;
            }

            y += height + LineSpacing;
        }

        return finalSize;
    }

    private List<List<(Control Child, double Width)>> Rows(double available)
    {
        var rows = new List<List<(Control Child, double Width)>>();
        foreach (var child in Children.Where(c => c.IsVisible))
        {
            var width = child.DesiredSize.Width;
            if (rows.Count == 0 || WidthOf(rows[^1]) + ItemSpacing + width > available)
            {
                rows.Add([]);
            }

            rows[^1].Add((child, width));
        }

        if (!double.IsFinite(available))
        {
            return rows;
        }

        var extra = 0d;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var left = Math.Max(0, available - WidthOf(row));
            var isFull = i < rows.Count - 1 || left < row.Min(c => c.Width) + ItemSpacing;
            extra = isFull ? left / row.Count : i > 0 && LinesUp(row, rows[i - 1], extra) ? extra : 0;
            rows[i] = row.ConvertAll(c => (c.Child, c.Width + extra));
        }

        return rows;
    }

    private static bool LinesUp(
        List<(Control Child, double Width)> row,
        List<(Control Child, double Width)> above,
        double extra) =>
        row.Count <= above.Count && row.Zip(above).All(p => Math.Abs(p.First.Width + extra - p.Second.Width) < 0.5);

    private double WidthOf(List<(Control Child, double Width)> row) => row.Sum(c => c.Width) + ItemSpacing * (row.Count - 1);
}
