using System.Globalization;
using Avalonia.Data.Converters;

namespace OctaGrid.Client.Converters;

/// <summary>Shows a <see cref="TimeSpan"/> as a clock, "01:23:45", with the days in front from a day on: "1d 01:23:45".</summary>
public sealed class ElapsedTimeConverter : IValueConverter
{
    public static readonly ElapsedTimeConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not TimeSpan time)
        {
            return value;
        }

        var clock = time.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
        return time.Days > 0 ? $"{time.Days}d {clock}" : clock;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
