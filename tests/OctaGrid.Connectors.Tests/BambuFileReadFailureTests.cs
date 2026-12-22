using System.IO.Compression;
using System.Text;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// What a session remembers of a file it could not read: a damaged file is not read again until it changes, while a
/// file the printer did not deliver is.
/// </summary>
public class BambuFileReadFailureTests
{
    private static readonly byte[] Picture = [0x89, 0x50, 0x4E, 0x47];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MqttClient Session(FakeFtpServer server) =>
        new(
            new PrinterProfile(
                Guid.NewGuid(), BambuLabConnector.Id, new Dictionary<string, string> { ["url"] = "127.0.0.1", ["apiKey"] = "12345678" }),
            createFtpClient: server.CreateClient);

    private static byte[] SlicedFile()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "Metadata/slice_info.config", Encoding.UTF8.GetBytes(
                """<config><plate><metadata key="index" value="1"/><filament id="1" type="PLA"/></plate></config>"""));
            Write(archive, "Metadata/plate_1.png", Picture);
        }

        return stream.ToArray();

        static void Write(ZipArchive archive, string name, byte[] content)
        {
            using var entry = archive.CreateEntry(name).Open();
            entry.Write(content);
        }
    }

    [Fact]
    public async Task A_file_the_connection_was_lost_for_is_read_when_the_printer_is_back()
    {
        await using var server = new FakeFtpServer(SlicedFile()) { LosesConnections = true };
        await using var session = Session(server);
        Assert.True(Assert.Single(await session.ListFilesAsync(Ct)).DetailsPending);

        Assert.Empty(await session.GetFileDetailsAsync([FakeFtpServer.FileName], Ct));
        Assert.Null(await session.GetThumbnailAsync(FakeFtpServer.FileName, Ct));

        server.LosesConnections = false;
        Assert.True(Assert.Single(await session.ListFilesAsync(Ct)).DetailsPending);
        Assert.Equal("PLA", Assert.Single(await session.GetFileDetailsAsync([FakeFtpServer.FileName], Ct)).MaterialType);
        Assert.Equal(Picture, (await session.GetThumbnailAsync(FakeFtpServer.FileName, Ct))?.Data);
    }

    [Fact]
    public async Task A_damaged_file_is_not_read_again()
    {
        await using var server = new FakeFtpServer(new byte[500]);
        await using var session = Session(server);
        await session.ListFilesAsync(Ct);

        var details = Assert.Single(await session.GetFileDetailsAsync([FakeFtpServer.FileName], Ct));

        Assert.False(details.DetailsPending);
        Assert.Null(details.MaterialType);
        Assert.False(Assert.Single(await session.ListFilesAsync(Ct)).DetailsPending);
        Assert.Null(await session.GetThumbnailAsync(FakeFtpServer.FileName, Ct));
        Assert.Equal(1, server.Transfers);
    }
}
