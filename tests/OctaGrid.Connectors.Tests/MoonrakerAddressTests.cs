using System.Net;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// The printer address as people type it: the help text asks for host:port, but the field is a URL field, so a scheme,
/// a trailing slash or the address Mainsail shows in the browser must reach the same Moonraker server.
/// </summary>
public class MoonrakerAddressTests
{
    private sealed class RecordingSink : ITelemetrySink
    {
        public List<PrinterTelemetry> Sent { get; } = [];

        public void Send(PrinterTelemetry telemetry) => Sent.Add(telemetry);
    }

    public static TheoryData<string, string, string> Addresses => new()
    {
        { "printer.local", "ws://printer.local/websocket", "http://printer.local/" },
        { "192.168.1.20:7125", "ws://192.168.1.20:7125/websocket", "http://192.168.1.20:7125/" },
        { " 192.168.1.20:7125 ", "ws://192.168.1.20:7125/websocket", "http://192.168.1.20:7125/" },
        { "192.168.1.20:7125/", "ws://192.168.1.20:7125/websocket", "http://192.168.1.20:7125/" },
        { "http://192.168.1.20:7125", "ws://192.168.1.20:7125/websocket", "http://192.168.1.20:7125/" },
        { "http://192.168.1.20:7125/", "ws://192.168.1.20:7125/websocket", "http://192.168.1.20:7125/" },
        { "HTTP://Printer.local:7125", "ws://printer.local:7125/websocket", "http://printer.local:7125/" },
        { "http://printer.local/#/", "ws://printer.local/websocket", "http://printer.local/" },
        { "https://printer.example.com", "wss://printer.example.com/websocket", "https://printer.example.com/" },
        { "https://printer.example.com:7130/", "wss://printer.example.com:7130/websocket", "https://printer.example.com:7130/" },
        { "ws://192.168.1.20:7125/", "ws://192.168.1.20:7125/websocket", "http://192.168.1.20:7125/" },
        { "wss://printer.example.com", "wss://printer.example.com/websocket", "https://printer.example.com/" },
        { "[fd00::20]:7125", "ws://[fd00::20]:7125/websocket", "http://[fd00::20]:7125/" },
        { "ws://192.168.1.20:7125/websocket", "ws://192.168.1.20:7125/websocket", "http://192.168.1.20:7125/" },
        { "printer.lan/moonraker", "ws://printer.lan/moonraker/websocket", "http://printer.lan/moonraker/" },
        { "https://printer.example.com/moonraker/", "wss://printer.example.com/moonraker/websocket", "https://printer.example.com/moonraker/" },
        { "wss://printer.example.com/moonraker/websocket/", "wss://printer.example.com/moonraker/websocket", "https://printer.example.com/moonraker/" },
    };

    public static TheoryData<string> UnusableAddresses =>
    [
        "", "   ", "http://", "ftp://printer.local", "printer.local:port", "http://printer.local/?x=1",
        "https://user:secret@printer.example.com", "user@printer.local:7125",
    ];

    private static MoonrakerClient Client(string url, HttpMessageHandler? webSockets = null) =>
        new(new PrinterProfile(Guid.NewGuid(), MoonrakerConnector.Id, new Dictionary<string, string> { ["url"] = url }),
            webSockets: webSockets is null ? null : new HttpMessageInvoker(webSockets));

    [Theory]
    [MemberData(nameof(Addresses))]
    public void An_address_names_the_websocket_and_the_file_api_of_one_server(string typed, string webSocket, string files)
    {
        Assert.True(MoonrakerAddress.TryParse(typed, out var address));
        Assert.Equal(webSocket, address.WebSocket.AbsoluteUri);
        Assert.Equal(files, address.Http.AbsoluteUri);
    }

    [Theory]
    [MemberData(nameof(UnusableAddresses))]
    public void An_address_that_names_no_moonraker_server_is_not_used(string typed)
    {
        Assert.False(MoonrakerAddress.TryParse(typed, out _));
    }

    [Fact]
    public async Task A_connection_test_with_a_scheme_opens_the_websocket_of_that_host()
    {
        var handler = new FakeHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        await using var client = Client("http://192.168.1.20:7125/", handler);

        var result = await client.TestConnectionAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("192.168.1.20:7125", request.Uri?.Authority);
        Assert.Equal("/websocket", request.Uri?.AbsolutePath);
        Assert.False(result.Success);
        Assert.Contains("404", result.Error);
    }

    [Fact]
    public async Task A_connection_test_with_an_unusable_address_says_what_to_enter()
    {
        var handler = new FakeHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        await using var client = Client("ftp://192.168.1.20", handler);

        var result = await client.TestConnectionAsync(TestContext.Current.CancellationToken);

        Assert.Empty(handler.Requests);
        Assert.False(result.Success);
        Assert.Equal(MoonrakerAddress.Unusable, result.Error);
    }

    [Fact]
    public async Task An_upload_to_a_printer_with_an_unusable_address_says_what_to_enter()
    {
        await using var client = Client("ftp://192.168.1.20");

        var error = await Assert.ThrowsAsync<StorageUnavailableException>(
            () => client.UploadFileAsync(new MemoryStream([1]), "part.gcode", TestContext.Current.CancellationToken));

        Assert.Equal(MoonrakerAddress.Unusable, error.Message);
    }

    [Fact]
    public async Task A_printer_with_an_unusable_address_is_offline_with_the_reason_and_not_retried()
    {
        var sink = new RecordingSink();
        await using var client = Client("http://");

        await client.RunAsync(sink, TestContext.Current.CancellationToken);

        var telemetry = Assert.Single(sink.Sent);
        Assert.Equal(UniversalPrinterState.Offline, telemetry.State);
        var condition = Assert.Single(telemetry.Conditions);
        Assert.Equal("connection.failed", condition.Code);
        Assert.Equal(MoonrakerAddress.Unusable, condition.Message);
    }
}
