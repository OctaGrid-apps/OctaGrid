using System.Globalization;
using OctaGrid.Client.Converters;

namespace OctaGrid.Client.Tests;

public class ElapsedTimeConverterTests
{
    [Theory]
    [InlineData(0, "00:00:00")]
    [InlineData(5025, "01:23:45")]
    [InlineData(90000, "1d 01:00:00")]
    [InlineData(266400.9, "3d 02:00:00")]
    public void An_elapsed_time_shows_as_a_clock_with_the_days_in_front(double seconds, string expected)
    {
        var text = ElapsedTimeConverter.Instance.Convert(TimeSpan.FromSeconds(seconds), typeof(string), null, CultureInfo.InvariantCulture);

        Assert.Equal(expected, text);
    }
}
