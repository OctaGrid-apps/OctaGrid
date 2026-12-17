using System.Text.Json;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>How the Bambu connector tells from an upload that the printer's clock is wrong.</summary>
public class BambuClockTests
{
    // Recorded: an H2S stamped a file uploaded at 13:40:54 UTC on 17 December with 5 July 17:47:38 (MDTM).
    private static readonly DateTime StampedByH2S = new(2026, 7, 5, 17, 47, 38);
    private static readonly DateTimeOffset UploadedAt = new(2026, 12, 17, 13, 40, 54, TimeSpan.Zero);

    [Fact]
    public void A_file_stamped_months_before_its_upload_shows_the_clock_is_behind()
    {
        var offset = BambuClock.Offset(StampedByH2S, UploadedAt);

        Assert.Equal(
            new PrinterCondition("clock.wrong", PrinterSeverity.Warning, "The printer's clock is about 165 days behind, so files it stores get wrong dates."),
            BambuClock.Condition(offset));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-14)]
    public void A_clock_within_a_day_is_right(int hours)
    {
        var stamped = UploadedAt.UtcDateTime.AddHours(hours);

        Assert.Equal(TimeSpan.Zero, BambuClock.Offset(stamped, UploadedAt));
        Assert.Null(BambuClock.Condition(TimeSpan.Zero));
    }

    [Fact]
    public void A_clock_ahead_says_so()
    {
        var offset = BambuClock.Offset(UploadedAt.UtcDateTime.AddDays(3), UploadedAt);

        Assert.Equal("The printer's clock is about 3 days ahead, so files it stores get wrong dates.", BambuClock.Condition(offset)?.Message);
    }

    [Fact]
    public void The_next_report_carries_the_clock_warning_until_the_clock_is_right_again()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(JsonDocument.Parse("""{ "gcode_state": "IDLE" }""").RootElement);

        mapper.ClockOffset = BambuClock.Offset(StampedByH2S, UploadedAt);
        Assert.True(mapper.Apply(JsonDocument.Parse("""{ "nozzle_temper": 25 }""").RootElement));
        Assert.Equal(["clock.wrong"], mapper.Snapshot().Conditions.Select(c => c.Code));

        mapper.ClockOffset = TimeSpan.Zero;
        Assert.True(mapper.Apply(JsonDocument.Parse("""{ "nozzle_temper": 25 }""").RootElement));
        Assert.Empty(mapper.Snapshot().Conditions);
    }
}
