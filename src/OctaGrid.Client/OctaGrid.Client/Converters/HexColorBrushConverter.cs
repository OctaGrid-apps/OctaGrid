using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace OctaGrid.Client.Converters;

/// <summary>A colour as "#RRGGBB" (or "RRGGBB" with <see cref="WithHash"/>) to a brush; anything else to no brush.</summary>
public sealed class HexColorBrushConverter : IValueConverter
{
    public static readonly HexColorBrushConverter Instance = new(string.Empty);

    /// <summary>Accepts colours without a leading "#", the form telemetry carries.</summary>
    public static readonly HexColorBrushConverter WithHash = new("#");

    private readonly string _prefix;

    private HexColorBrushConverter(string prefix)
    {
        _prefix = prefix;
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text && Color.TryParse(_prefix + text, out var color) ? new SolidColorBrush(color) : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
