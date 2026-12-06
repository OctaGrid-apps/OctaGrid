using System.Text.Json;
using OctaGrid.Connectors.BambuLab;

namespace OctaGrid.Connectors.Tests;

/// <summary>What the Bambu connector reads from the printer's report.</summary>
public class BambuFileMetadataTests
{
    [Theory]
    [InlineData("""{ "sdcard": false }""", false)]
    [InlineData("""{ "sdcard": true }""", true)]
    [InlineData("""{ "nozzle_temper": 210 }""", null)]
    public void The_report_says_whether_the_printer_has_an_SD_card(string print, bool? expected)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());

        mapper.Apply(JsonDocument.Parse(print).RootElement);

        Assert.Equal(expected, mapper.HasSdCard);
    }

    [Fact]
    public void A_partial_report_keeps_what_an_earlier_one_said_about_the_SD_card()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());

        mapper.Apply(JsonDocument.Parse("""{ "sdcard": false }""").RootElement);
        mapper.Apply(JsonDocument.Parse("""{ "mc_percent": 50 }""").RootElement);

        Assert.False(mapper.HasSdCard);
    }
}
