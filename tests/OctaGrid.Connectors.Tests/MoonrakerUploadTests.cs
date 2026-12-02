using System.Net;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Tests;

/// <summary>Uploading a file to a Moonraker printer: what is sent, and how a failed upload reaches the user.</summary>
public class MoonrakerUploadTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _answer;

        public FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
        {
            _answer = answer;
        }

        public List<(HttpMethod Method, Uri? Uri, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri, body));
            return await _answer(request, cancellationToken);
        }
    }

    private static MoonrakerFileClient Client(FakeHandler handler) =>
        new("printer.local:7125", uploads: new HttpClient(handler));

    private static Task<HttpResponseMessage> Answer(HttpStatusCode status) => Task.FromResult(new HttpResponseMessage(status));

    [Fact]
    public async Task The_file_is_posted_to_the_upload_endpoint_under_its_name()
    {
        var handler = new FakeHandler((_, _) => Answer(HttpStatusCode.Created));

        await Client(handler).UploadFileAsync(new MemoryStream("G28"u8.ToArray()), "part.gcode", CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://printer.local:7125/server/files/upload", request.Uri?.ToString());
        Assert.Contains("filename=part.gcode", request.Body);
        Assert.Contains("G28", request.Body);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("unreachable")]
    [InlineData("timed out")]
    public async Task A_failed_upload_is_an_error_the_user_can_read(string failure)
    {
        var client = Client(new FakeHandler((_, _) => failure switch
        {
            "refused" => Answer(HttpStatusCode.BadRequest),
            "unreachable" => Task.FromException<HttpResponseMessage>(new HttpRequestException("No route to host")),
            _ => Task.FromException<HttpResponseMessage>(new TaskCanceledException("timeout", new TimeoutException())),
        }));

        var error = await Assert.ThrowsAsync<StorageUnavailableException>(
            () => client.UploadFileAsync(new MemoryStream([1]), "part.gcode", CancellationToken.None));

        Assert.Contains("part.gcode", error.Message);
    }

    [Fact]
    public async Task A_cancelled_upload_stays_a_cancellation()
    {
        using var cancel = new CancellationTokenSource();
        var client = Client(new FakeHandler(async (_, ct) =>
        {
            await cancel.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new HttpResponseMessage(HttpStatusCode.Created);
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.UploadFileAsync(new MemoryStream([1]), "part.gcode", cancel.Token));
    }
}
