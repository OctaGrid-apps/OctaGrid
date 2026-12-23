using System.Globalization;
using OctaGrid.Client.Converters;

namespace OctaGrid.Client.Tests;

public class SecondsToReadableTimeConverterTests
{
    private static object? Convert(object? value) =>
        SecondsToReadableTimeConverter.Instance.Convert(value, typeof(string), null, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.NaN)]
    [InlineData(1e300)]
    [InlineData(-1e300)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(long.MaxValue)]
    public void Seconds_no_duration_can_hold_show_as_unknown(object seconds)
    {
        Assert.Null(Convert(seconds));
    }

    [Theory]
    [InlineData(0d, "0m")]
    [InlineData(-5d, "0m")]
    [InlineData(45d, "45s")]
    [InlineData(5400, "1h 30m")]
    [InlineData(93900L, "1d 2h 5m")]
    public void Ordinary_seconds_show_as_days_hours_and_minutes(object seconds, string expected)
    {
        Assert.Equal(expected, Convert(seconds));
    }

    [Fact]
    public void A_duration_shows_like_its_seconds()
    {
        Assert.Equal("1h 30m", Convert(TimeSpan.FromMinutes(90)));
    }

    [Fact]
    public void An_unknown_time_stays_unknown()
    {
        Assert.Null(Convert(null));
    }
}
