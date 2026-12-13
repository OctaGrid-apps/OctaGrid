using System.Net;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Tests;

/// <summary>Downloading a file from a Moonraker printer: what is asked for, what is written, and how a failure reaches the user.</summary>
public class MoonrakerDownloadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MoonrakerFileClient Client(FakeHttpHandler handler, TimeSpan? stall = null) =>
        new(new Uri("http://printer.local:7125/"), downloads: new HttpClient(handler), downloadStall: stall);

    private static Task<HttpResponseMessage> Body(Stream content) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(content) });

    /// <summary>A body that sends one byte and then breaks, as a connection that is reset halfway.</summary>
    private sealed class BreakingStream : MemoryStream
    {
        private bool _sent;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent)
            {
                throw new IOException("The connection was reset.");
            }

            _sent = true;
            buffer.Span[0] = 7;
            return ValueTask.FromResult(1);
        }
    }

    /// <summary>A body that never sends anything until it is cancelled, as a printer that stopped answering.</summary>
    private sealed class SilentStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public async Task The_file_is_fetched_from_the_gcodes_folder_and_written_unchanged()
    {
        var content = Enumerable.Range(0, 200_000).Select(i => (byte)i).ToArray();
        var handler = new FakeHttpHandler((_, _) => Body(new MemoryStream(content)));
        using var destination = new MemoryStream();

        await Client(handler).DownloadFileAsync("parts/my benchy.gcode", destination, Ct);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("http://printer.local:7125/server/files/gcodes/parts/my%20benchy.gcode", request.Uri?.AbsoluteUri);
        Assert.Equal(content, destination.ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("../moonraker.conf")]
    [InlineData("parts/../../moonraker.conf")]
    [InlineData("/etc/passwd")]
    [InlineData("parts//benchy.gcode")]
    [InlineData("parts\\benchy.gcode")]
    [InlineData("./benchy.gcode")]
    [InlineData("bench\ny.gcode")]
    public async Task A_name_outside_the_gcodes_folder_is_refused_before_anything_is_sent(string fileName)
    {
        var handler = new FakeHttpHandler((_, _) => Body(new MemoryStream([1])));

        await Assert.ThrowsAsync<ValidationException>(() => Client(handler).DownloadFileAsync(fileName, Stream.Null, Ct));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_file_the_printer_does_not_have_is_not_found()
    {
        var handler = new FakeHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));

        await Assert.ThrowsAsync<NotFoundException>(() => Client(handler).DownloadFileAsync("benchy.gcode", Stream.Null, Ct));
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("unreachable")]
    [InlineData("broken halfway")]
    [InlineData("silent")]
    public async Task A_failed_download_is_an_error_the_user_can_read(string failure)
    {
        var client = Client(
            new FakeHttpHandler((_, _) => failure switch
            {
                "refused" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
                "unreachable" => Task.FromException<HttpResponseMessage>(new HttpRequestException("No route to host")),
                "broken halfway" => Body(new BreakingStream()),
                _ => Body(new SilentStream()),
            }),
            // No wait in the test: the stall is over before the first read.
            stall: failure == "silent" ? TimeSpan.Zero : null);

        var error = await Assert.ThrowsAsync<StorageUnavailableException>(
            () => client.DownloadFileAsync("benchy.gcode", Stream.Null, Ct));

        Assert.Contains("benchy.gcode", error.Message);
    }

    [Fact]
    public async Task A_cancelled_download_stays_a_cancellation()
    {
        using var cancel = new CancellationTokenSource();
        var client = Client(new FakeHttpHandler(async (_, ct) =>
        {
            await cancel.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.DownloadFileAsync("benchy.gcode", Stream.Null, cancel.Token));
    }
}
