using System.IO.Compression;
using System.Text;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// Finding the file of a print started at the printer, which reports the project title stored in the file rather than
/// the file name.
/// </summary>
public class BambuJobTitleTests
{
    private static readonly byte[] Picture = [0x89, 0x50, 0x4E, 0x47];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MqttClient Session(FakeFtpServer server) =>
        new(
            new PrinterProfile(
                Guid.NewGuid(), BambuLabConnector.Id, new Dictionary<string, string> { ["url"] = "127.0.0.1", ["apiKey"] = "12345678" }),
            createFtpClient: server.CreateClient);

    private static byte[] TitledFile(string titleXml)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "3D/3dmodel.model", Encoding.UTF8.GetBytes(
                $"""<model xmlns="http://schemas.microsoft.com/3dmanufacturing/core/2015/02"><metadata name="Title">{titleXml}</metadata></model>"""));
            Write(archive, "Metadata/plate_1.png", Picture);
        }

        return stream.ToArray();

        static void Write(ZipArchive archive, string name, byte[] content)
        {
            using var entry = archive.CreateEntry(name).Open();
            entry.Write(content);
        }
    }

    [Theory]
    [InlineData("Switch2", "Switch2")]
    [InlineData("Nut &amp; Bolt", "Nut &amp; Bolt")]
    public async Task A_job_named_by_its_title_shows_that_files_picture(string titleXml, string jobName)
    {
        await using var server = new FakeFtpServer(TitledFile(titleXml));
        await using var session = Session(server);

        Assert.Equal(Picture, (await session.GetThumbnailAsync(jobName, Ct))?.Data);
    }

    [Fact]
    public async Task A_title_that_does_not_match_is_read_once()
    {
        await using var server = new FakeFtpServer(TitledFile("Other"));
        await using var session = Session(server);

        Assert.Null(await session.GetThumbnailAsync("Switch2", Ct));
        Assert.Null(await session.GetThumbnailAsync("Switch2", Ct));
        Assert.Equal(1, server.Transfers);
    }

    [Fact]
    public async Task The_newest_file_with_the_title_wins_and_older_ones_are_not_read()
    {
        await using var server = new FakeFtpServer(TitledFile("Switch2"))
        {
            Files = [("old.gcode.3mf", "Jan 01 2025"), ("new.gcode.3mf", "Jan 02 2025")],
        };
        await using var session = Session(server);

        Assert.NotNull(await session.GetThumbnailAsync("Switch2", Ct));
        // One transfer for the newest file's title and one for its picture.
        Assert.Equal(2, server.Requested.Count);
        Assert.All(server.Requested, path => Assert.EndsWith("new.gcode.3mf", path));
    }

    [Fact]
    public async Task A_title_the_connection_was_lost_for_is_read_when_the_printer_is_back()
    {
        await using var server = new FakeFtpServer(TitledFile("Switch2")) { LosesConnections = true };
        await using var session = Session(server);
        Assert.Null(await session.GetThumbnailAsync("Switch2", Ct));

        server.LosesConnections = false;

        Assert.Equal(Picture, (await session.GetThumbnailAsync("Switch2", Ct))?.Data);
    }

    [Fact]
    public async Task A_file_the_printer_will_not_send_does_not_hide_an_older_one()
    {
        await using var server = new FakeFtpServer(TitledFile("Switch2"))
        {
            Files = [("new.gcode.3mf", "Jan 02 2025"), ("old.gcode.3mf", "Jan 01 2025")],
            RefusedFile = "new.gcode.3mf",
        };
        await using var session = Session(server);

        Assert.Equal(Picture, (await session.GetThumbnailAsync("Switch2", Ct))?.Data);
    }

    [Fact]
    public async Task A_file_larger_than_listed_does_not_stop_the_search()
    {
        await using var server = new FakeFtpServer(new byte[2 * 1024 * 1024], listedBytes: 100)
        {
            Files = [("new.gcode.3mf", "Jan 02 2025"), ("old.gcode.3mf", "Jan 01 2025")],
        };
        await using var session = Session(server);

        Assert.Null(await session.GetThumbnailAsync("Switch2", Ct));
        Assert.Equal(2, server.Transfers);
    }

    [Fact]
    public async Task Two_files_of_one_date_with_the_title_show_no_picture()
    {
        await using var server = new FakeFtpServer(TitledFile("Switch2"))
        {
            Files = [("a.gcode.3mf", "Jan 01 2025"), ("b.gcode.3mf", "Jan 01 2025")],
        };
        await using var session = Session(server);

        Assert.Null(await session.GetThumbnailAsync("Switch2", Ct));
    }
}
