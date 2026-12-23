using System.Globalization;
using Avalonia.Data.Converters;

namespace OctaGrid.Client.Converters;

/// <summary>Shows a duration, given in seconds or as a <see cref="TimeSpan"/>, as "1d 2h 5m"; null when no <see cref="TimeSpan"/> can hold the seconds.</summary>
public sealed class SecondsToReadableTimeConverter : IValueConverter
{
    public static readonly SecondsToReadableTimeConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is int or long or double or float or TimeSpan)
        {
            if (value is not TimeSpan time)
            {
                var seconds = System.Convert.ToDouble(value, CultureInfo.InvariantCulture);
                // False for infinity and NaN too.
                if (!(Math.Abs(seconds) < TimeSpan.MaxValue.TotalSeconds))
                {
                    return null;
                }

                time = TimeSpan.FromSeconds(seconds);
            }

            if (time.TotalSeconds <= 0)
            {
                return "0m";
            }

            List<string> parts = [];

            if (time.Days > 0)
            {
                parts.Add($"{time.Days}d");
            }

            if (time.Hours > 0)
            {
                parts.Add($"{time.Hours}h");
            }

            if (time.Minutes > 0)
            {
                parts.Add($"{time.Minutes}m");
            }

            if (time.TotalMinutes < 1 && time.Seconds > 0)
            {
                parts.Add($"{time.Seconds}s");
            }

            return string.Join(" ", parts);
        }

        return value;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
