using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace OctaGrid.Client.Converters;

/// <summary>A colour as "#RRGGBB" to a brush; anything else to no brush.</summary>
public sealed class HexColorBrushConverter : IValueConverter
{
    public static readonly HexColorBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text && Color.TryParse(text, out var color) ? new SolidColorBrush(color) : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
