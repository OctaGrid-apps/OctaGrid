using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Testing;

namespace OctaGrid.Connectors.Tests;

/// <summary>Which webcam of a Klipper printer is shown, where its pictures are read, and what is never sent there.</summary>
public class MoonrakerCameraTests
{
    private static readonly byte[] Picture = [0xFF, 0xD8, 7, 0xFF, 0xD9];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MoonrakerWebcam? Find(string webcams, string moonraker = "http://192.168.1.20:7125/") =>
        MoonrakerWebcam.FirstShowable(JsonElement.Parse($$"""{ "webcams": [{{webcams}}] }"""), new Uri(moonraker));

    [Fact]
    public void The_first_enabled_webcam_is_shown_with_its_flips_and_rotation()
    {
        var webcam = Find("""
            { "name": "off", "enabled": false, "service": "mjpegstreamer", "stream_url": "/webcam1/?action=stream" },
            { "name": "nozzle", "enabled": true, "service": "mjpegstreamer-adaptive", "stream_url": "/webcam2/?action=stream",
              "snapshot_url": "/webcam2/?action=snapshot", "flip_horizontal": true, "flip_vertical": false, "rotation": 270 },
            { "name": "bed", "enabled": true, "service": "mjpegstreamer", "stream_url": "/webcam3/?action=stream" }
            """);

        Assert.Equal(new PrinterCamera { FlipHorizontal = true, Rotation = 270 }, webcam?.Camera);
        Assert.Equal("http://192.168.1.20/webcam2/?action=stream", webcam?.Url.ToString());
        Assert.False(webcam?.IsSnapshot);
    }

    [Theory]
    [InlineData("http://192.168.1.20:7125/", "/webcam/", "http://192.168.1.20/webcam/")]
    [InlineData("https://printer.local:7130/", "/webcam/", "https://printer.local/webcam/")]
    [InlineData("http://printer.local:8080/", "/webcam/", "http://printer.local:8080/webcam/")]
    [InlineData("https://proxy.example/voron/", "/webcam/", "https://proxy.example/webcam/")]
    [InlineData("https://proxy.example/voron/", "webcam/?action=stream", "https://proxy.example/voron/webcam/?action=stream")]
    [InlineData("http://192.168.1.20:7125/", "http://192.168.1.30:8080/stream", "http://192.168.1.30:8080/stream")]
    public void A_relative_address_belongs_to_the_web_server_in_front_of_moonraker(string moonraker, string address, string expected) =>
        Assert.Equal(expected, Find($$"""{ "service": "mjpegstreamer", "stream_url": "{{address}}" }""", moonraker)?.Url.ToString());

    [Fact]
    public void A_webcam_that_streams_in_another_way_is_shown_by_its_snapshots()
    {
        var webcam = Find("""{ "service": "webrtc-camerastreamer", "stream_url": "/webcam/webrtc", "snapshot_url": "/webcam/snapshot" }""");

        Assert.Equal("http://192.168.1.20/webcam/snapshot", webcam?.Url.ToString());
        Assert.True(webcam?.IsSnapshot);
    }

    [Theory]
    [InlineData("")]
    [InlineData("""{ "service": "webrtc-go2rtc", "stream_url": "/webrtc", "snapshot_url": "" }""")]
    [InlineData("""{ "service": "mjpegstreamer", "stream_url": "file:///etc/passwd" }""")]
    [InlineData("""{ "service": "mjpegstreamer", "stream_url": "rtsp://192.168.1.20/live" }""")]
    [InlineData("""{ "service": 5, "stream_url": [] }, 7""")]
    public void A_printer_without_a_webcam_that_can_be_shown_has_none(string webcams) => Assert.Null(Find(webcams));

    [Fact]
    public async Task A_connected_printer_lists_its_webcams_and_the_api_key_is_not_sent_to_them()
    {
        await using var server = new FakeMoonrakerServer
        {
            Webcams = [new { service = "mjpegstreamer", stream_url = "/webcam/?action=stream", rotation = 180 }],
        };
        var requests = new List<HttpRequestMessage>();
        var handler = new FakeHttpHandler((request, _) =>
        {
            requests.Add(request);
            return Task.FromResult(Mjpeg());
        });
        var profile = new PrinterProfile(
            Guid.NewGuid(), MoonrakerConnector.Id, new Dictionary<string, string> { ["url"] = server.Address, ["apiKey"] = "secret-key" });
        await using var client = new MoonrakerClient(profile, webcams: handler);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await Assert.ThrowsAsync<NotFoundException>(() => client.GetCameraAsync(Ct));
        var session = client.RunAsync(new NoTelemetry(), stop.Token);
        await server.Subscribed.Task.WaitAsync(Ct);

        Assert.Equal(new PrinterCamera { Rotation = 180 }, await client.GetCameraAsync(Ct));
        Assert.Empty(requests);
        Assert.Equal(Picture, await FirstAsync(client.StreamCameraAsync(Ct)));

        var sent = Assert.Single(requests);
        Assert.Equal($"http://{server.Address}/webcam/?action=stream", sent.RequestUri?.ToString());
        Assert.DoesNotContain(sent.Headers, h => h.Value.Any(v => v.Contains("secret-key", StringComparison.Ordinal)));
        await stop.CancelAsync();
        await Record.ExceptionAsync(() => session);
    }

    [Fact]
    public async Task Snapshots_are_asked_for_again_after_a_pause()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Picture) }));
        await using var pictures = Camera(handler, time).StreamAsync(Webcam(isSnapshot: true), Ct).GetAsyncEnumerator(Ct);
        Assert.True(await pictures.MoveNextAsync());

        var next = pictures.MoveNextAsync().AsTask();
        Assert.Single(handler.Requests);
        time.Advance(MoonrakerCamera.SnapshotInterval);

        Assert.True(await next);
        Assert.Equal(Picture, pictures.Current);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task A_webcam_that_refuses_is_reported(HttpStatusCode status)
    {
        var handler = new FakeHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(status)));

        await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Camera(handler).StreamAsync(Webcam(isSnapshot: false), Ct)));
        await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Camera(handler).StreamAsync(Webcam(isSnapshot: true), Ct)));
    }

    [Fact]
    public async Task A_page_instead_of_a_stream_is_reported()
    {
        var handler = new FakeHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage { Content = new StringContent("<html>") }));

        await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Camera(handler).StreamAsync(Webcam(isSnapshot: false), Ct)));
    }

    [Fact]
    public async Task A_snapshot_that_is_too_large_is_refused()
    {
        var handler = new FakeHttpHandler((_, _) => Task.FromResult(
            new HttpResponseMessage { Content = new ByteArrayContent(new byte[CameraFrameRules.MaxBytes + 1]) }));

        var error = await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Camera(handler).StreamAsync(Webcam(isSnapshot: true), Ct)));
        Assert.Equal(MjpegReader.TooLarge, error.Message);
    }

    [Fact]
    public async Task A_webcam_that_does_not_answer_fails_in_time()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeHttpHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage();
        });
        var first = FirstAsync(Camera(handler, time).StreamAsync(Webcam(isSnapshot: false), Ct));

        time.Advance(MoonrakerCamera.Stall);

        await Assert.ThrowsAsync<CameraUnavailableException>(() => first);
    }

    private static MoonrakerCamera Camera(HttpMessageHandler handler, TimeProvider? time = null) =>
        new(NullLogger.Instance, time ?? TimeProvider.System, handler);

    private static MoonrakerWebcam Webcam(bool isSnapshot) => new(new PrinterCamera(), new Uri("http://camera.test/"), isSnapshot);

    private static HttpResponseMessage Mjpeg()
    {
        var content = new ByteArrayContent([.. "--b\r\nContent-Length: 5\r\n\r\n"u8, .. Picture, .. "\r\n--b\r\n"u8]);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/x-mixed-replace; boundary=b");
        return new HttpResponseMessage { Content = content };
    }

    private static async Task<byte[]?> FirstAsync(IAsyncEnumerable<byte[]> pictures)
    {
        await foreach (var picture in pictures)
        {
            return picture;
        }

        return null;
    }

    private sealed class NoTelemetry : ITelemetrySink
    {
        public void Send(PrinterTelemetry telemetry)
        {
        }
    }
}
