using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Tests;

/// <summary>What a Bambu printer refuses to download before it opens a connection to the SD card.</summary>
public class BambuDownloadTests
{
    private static MqttClient Client(bool withAccessCode)
    {
        var settings = new Dictionary<string, string> { ["url"] = "10.0.0.5" };
        if (withAccessCode)
        {
            settings["apiKey"] = "12345678";
        }

        return new MqttClient(new PrinterProfile(Guid.NewGuid(), BambuLabConnector.Id, settings));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("cache/benchy.gcode.3mf")]
    [InlineData("..\\benchy.gcode.3mf")]
    [InlineData("bench\ny.gcode.3mf")]
    public async Task Only_a_file_in_the_cards_root_can_be_downloaded(string fileName)
    {
        await using var client = Client(withAccessCode: true);

        await Assert.ThrowsAsync<ValidationException>(
            () => client.DownloadFileAsync(fileName, Stream.Null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_printer_without_an_access_code_cannot_download()
    {
        await using var client = Client(withAccessCode: false);

        await Assert.ThrowsAsync<NotFoundException>(
            () => client.DownloadFileAsync("benchy.gcode.3mf", Stream.Null, TestContext.Current.CancellationToken));
    }
}
