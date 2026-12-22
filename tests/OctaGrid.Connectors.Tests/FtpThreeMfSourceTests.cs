using FluentFTP;
using OctaGrid.Connectors.BambuLab;

namespace OctaGrid.Connectors.Tests;

/// <summary>What a download that is cut off leaves behind for the next use of the printer's connections.</summary>
public class FtpThreeMfSourceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_next_command_after_a_download_that_is_cut_off_gets_its_own_reply()
    {
        await using var server = new FakeFtpServer(new byte[8 * 1024 * 1024], listedBytes: 1_000);
        await using var pool = BambuFtpPool.Create(server.CreateClient);
        var listed = Assert.Single(await pool.RunAsync(ftp => ftp.GetListing("/", Ct), Ct));

        var read = await pool.RunAsync(
            ftp => TailThreeMfFtpReader.ExtractFromTailAsync(new FtpThreeMfSource(ftp), listed, cancellationToken: Ct), Ct);
        var after = await pool.RunAsync(ftp => ftp.GetListing("/", Ct), Ct);

        Assert.Null(read);
        Assert.Equal(FakeFtpServer.FileName, Assert.Single(after).Name);
    }
}
