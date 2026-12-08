using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using OctaGrid.Client.Models;

namespace OctaGrid.Client.Controls;

/// <summary>
/// The colour of a chart line, from the theme: <c>Chart.Series.&lt;key&gt;</c> for keys with their own colour, otherwise
/// <c>Chart.Palette.&lt;n&gt;</c> for the line's <see cref="ChartLine.Colour" />, starting over after the last one.
/// </summary>
public static class ChartSeriesBrushes
{
    private const int PaletteSize = 9;

    /// <summary>The brush of a line, or null when the theme defines none.</summary>
    public static IBrush? For(ChartLine line)
    {
        var app = Application.Current;
        if (app is null)
        {
            return null;
        }

        var theme = app.ActualThemeVariant;
        if (app.TryFindResource($"Chart.Series.{line.Key}", theme, out var own) && own is IBrush brush)
        {
            return brush;
        }

        var index = (line.Colour % PaletteSize + PaletteSize) % PaletteSize;
        return app.TryFindResource($"Chart.Palette.{index}", theme, out var fallback) ? fallback as IBrush : null;
    }

    /// <summary>For the legend: turns a <see cref="ChartLine" /> into its brush.</summary>
    public static IValueConverter Converter { get; } = new LineConverter();

    private sealed class LineConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is ChartLine line ? For(line) ?? AvaloniaProperty.UnsetValue : AvaloniaProperty.UnsetValue;

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
