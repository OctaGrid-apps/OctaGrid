using System.Globalization;
using OctaGrid.Client.Converters;

namespace OctaGrid.Client.ViewModels;

/// <summary>Formats print history values for the page, in the current culture.</summary>
public static class PrintHistoryText
{
    /// <summary>Marks a value worked out from the plan rather than measured.</summary>
    public const string EstimatePrefix = "~";

    /// <summary>Stands for a figure that is not known.</summary>
    public const string NotKnown = "—";

    /// <summary>A duration such as "1h 5m"; null when unknown.</summary>
    public static string? Duration(TimeSpan? duration) =>
        duration is { } value
            ? SecondsToReadableTimeConverter.Instance.Convert(value, typeof(string), null, CultureInfo.CurrentCulture) as string
            : null;

    /// <summary>A filament length in metres, such as "2.6 m"; null when unknown.</summary>
    public static string? Length(double? millimetres) =>
        millimetres is > 0 ? $"{(millimetres.Value / 1000).ToString("0.#", CultureInfo.CurrentCulture)} m" : null;

    /// <summary>A filament weight, in kilograms from 1 kg on, such as "152 g" or "1.25 kg"; null when there is none.</summary>
    public static string? Weight(double grams) =>
        grams switch
        {
            <= 0 => null,
            >= 1000 => $"{(grams / 1000).ToString("0.##", CultureInfo.CurrentCulture)} kg",
            _ => ViewModels.PrintFileText.Weight(grams),
        };

    /// <summary>A share such as "62%".</summary>
    public static string Percent(double share) => share.ToString("P0", CultureInfo.CurrentCulture);

    /// <summary>A moment in local time, such as "09/12/2026 14:05".</summary>
    public static string Moment(DateTimeOffset at) => at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}
