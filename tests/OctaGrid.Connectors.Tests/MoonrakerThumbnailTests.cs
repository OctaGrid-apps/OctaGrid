using System.Net;
using OctaGrid.Connectors.Moonraker;

namespace OctaGrid.Connectors.Tests;

/// <summary>How much of a thumbnail a Moonraker printer sends is kept.</summary>
public class MoonrakerThumbnailTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MoonrakerFileClient Client(HttpContent content, TimeSpan? stall = null) =>
        new(
            new Uri("http://printer.local:7125/"),
            downloads: new HttpClient(new FakeHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content }))),
            downloadStall: stall);

    /// <summary>A body of unknown length, as a printer that does not declare it sends.</summary>
    private sealed class UndeclaredStream : MemoryStream
    {
        public UndeclaredStream(byte[] content)
            : base(content)
        {
        }

        public override bool CanSeek => false;
    }

    private sealed class SilentStream : MemoryStream
    {
        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);
    }

    [Theory]
    [InlineData(MoonrakerFileClient.MaxThumbnailBytes, true, true)]
    [InlineData(MoonrakerFileClient.MaxThumbnailBytes, false, true)]
    [InlineData(MoonrakerFileClient.MaxThumbnailBytes + 1, true, false)]
    [InlineData(MoonrakerFileClient.MaxThumbnailBytes + 1, false, false)]
    public async Task A_thumbnail_over_the_limit_is_left_out(int bytes, bool declaresLength, bool isKept)
    {
        HttpContent content = declaresLength ? new ByteArrayContent(new byte[bytes]) : new StreamContent(new UndeclaredStream(new byte[bytes]));

        var thumbnail = await Client(content).DownloadBestThumbnailAsync("benchy.gcode", ".thumbs/benchy.png", Ct);

        Assert.Equal(isKept ? bytes : null, thumbnail?.Data.Length);
    }

    [Fact]
    public async Task A_thumbnail_that_stops_arriving_is_given_up()
    {
        // No wait in the test: the time is over before the first read.
        var client = Client(new StreamContent(new SilentStream()), stall: TimeSpan.Zero);

        Assert.Null(await client.DownloadBestThumbnailAsync("benchy.gcode", ".thumbs/benchy.png", Ct));
    }
}
