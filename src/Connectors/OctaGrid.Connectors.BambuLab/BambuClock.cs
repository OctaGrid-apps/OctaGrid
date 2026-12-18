using System.Globalization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Tells from a file OctaGrid has just uploaded whether the printer's clock is wrong. The printer stamps every file it
/// writes with its own clock, and a printer that lost its time stamps them months off; the upload is the one moment
/// OctaGrid knows the true time of a file on the card.
/// </summary>
internal static class BambuClock
{
    // Wide enough that a printer whose FTP server writes local time instead of UTC is not mistaken for a wrong clock.
    private static readonly TimeSpan Tolerance = TimeSpan.FromDays(1);

    /// <summary>
    /// How far the printer's clock is off, or <see cref="TimeSpan.Zero"/> when it is within a day of the truth.
    /// </summary>
    /// <param name="stamped">The time the printer gave the file, as UTC.</param>
    /// <param name="written">When the upload finished.</param>
    public static TimeSpan Offset(DateTime stamped, DateTimeOffset written)
    {
        var offset = new DateTimeOffset(DateTime.SpecifyKind(stamped, DateTimeKind.Utc)) - written;
        return offset.Duration() > Tolerance ? offset : TimeSpan.Zero;
    }

    /// <summary>The condition to report for a clock that is <paramref name="offset"/> off, or null when it is right.</summary>
    public static PrinterCondition? Condition(TimeSpan offset)
    {
        if (offset == TimeSpan.Zero)
        {
            return null;
        }

        var days = (int)Math.Round(offset.Duration().TotalDays);
        var direction = offset < TimeSpan.Zero ? "behind" : "ahead";
        return new PrinterCondition(
            "clock.wrong",
            PrinterSeverity.Warning,
            string.Create(CultureInfo.InvariantCulture, $"The printer's clock is about {days} days {direction}, so files it stores get wrong dates."));
    }
}
