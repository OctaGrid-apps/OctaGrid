using Microsoft.Extensions.Logging;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// Moonraker takes its API key in the <c>X-Api-Key</c> header of every HTTP request and of the websocket upgrade. The key
/// belongs to the server it was entered for, so it goes nowhere else.
/// </summary>
public class MoonrakerAuthorizationTests
{
    private const string ApiKey = "a1b2c3-test-key";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class OfflineSink : ITelemetrySink
    {
        /// <summary>Completes when the session reported that it could not connect.</summary>
        public TaskCompletionSource Offline { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>What the session said about why it is offline.</summary>
        public IReadOnlyList<PrinterCondition> Conditions { get; private set; } = [];

        public void Send(PrinterTelemetry telemetry)
        {
            if (telemetry.State == UniversalPrinterState.Offline)
            {
                Conditions = telemetry.Conditions;
                Offline.TrySetResult();
            }
        }
    }

    public static TheoryData<string, string> Calls => new()
    {
        { "session", "/websocket" },
        { "test", "/websocket" },
        { "upload", "/server/files/upload" },
        { "download", "/server/files/gcodes/part.gcode" },
        { "thumbnail", "/server/files/gcodes/.thumbs/part.png" },
    };

    private static MoonrakerClient Client(FakeMoonrakerServer server, string? apiKey, ILoggerFactory? loggers = null)
    {
        var settings = new Dictionary<string, string> { ["url"] = server.Address };
        if (apiKey is not null)
        {
            settings["apiKey"] = apiKey;
        }

        return new MoonrakerClient(new PrinterProfile(Guid.NewGuid(), MoonrakerConnector.Id, settings), loggers);
    }

    /// <param name="server">The server that answers in the end, after any redirect.</param>
    private static async Task CallAsync(string call, MoonrakerClient client, FakeMoonrakerServer server)
    {
        switch (call)
        {
            case "session":
                await InSessionAsync(client, server.Subscribed.Task, () => Task.CompletedTask);
                break;
            case "test":
                await client.TestConnectionAsync(Ct);
                break;
            case "upload":
                await client.UploadFileAsync(new MemoryStream([1]), "part.gcode", Ct);
                break;
            case "download":
                await client.DownloadFileAsync("part.gcode", Stream.Null, Ct);
                break;
            default:
                await InSessionAsync(client, server.Subscribed.Task, () => client.GetThumbnailAsync("part.gcode", Ct));
                break;
        }
    }

    private static async Task InSessionAsync(MoonrakerClient client, Task ready, Func<Task> action)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var sink = new OfflineSink();
        var session = client.RunAsync(sink, stop.Token);
        try
        {
            await Task.WhenAny(ready, sink.Offline.Task).WaitAsync(Ct);
            await action();
        }
        finally
        {
            await stop.CancelAsync();
            await session;
        }
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task Every_request_carries_the_api_key_of_the_printer(string call, string path)
    {
        await using var server = new FakeMoonrakerServer();
        await using var client = Client(server, $" {ApiKey}\n");

        await CallAsync(call, client, server);

        Assert.Contains(server.Requests, r => r.Path == path);
        Assert.All(server.Requests, r => Assert.Equal(ApiKey, r.ApiKey));
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task A_printer_without_a_key_is_asked_without_the_header(string call, string path)
    {
        await using var server = new FakeMoonrakerServer();
        await using var keyed = Client(server, ApiKey);
        await using var keyless = Client(server, apiKey: null);
        await keyed.UploadFileAsync(new MemoryStream([1]), "other.gcode", Ct);
        await keyed.DownloadFileAsync("other.gcode", Stream.Null, Ct);
        var before = server.Requests.Count;

        await CallAsync(call, keyless, server);

        var requests = server.Requests.Skip(before).ToList();
        Assert.Contains(requests, r => r.Path == path);
        Assert.All(requests, r => Assert.Null(r.ApiKey));
    }

    [Theory]
    [InlineData("session")]
    [InlineData("test")]
    [InlineData("upload")]
    [InlineData("download")]
    [InlineData("thumbnail")]
    public async Task A_redirect_does_not_take_the_api_key_to_another_server(string call)
    {
        await using var other = new FakeMoonrakerServer();
        await using var server = new FakeMoonrakerServer(redirectTo: other, redirectWebSockets: call != "thumbnail");
        await using var client = Client(server, ApiKey);

        // The websocket is redirected too, except for the thumbnail, which needs a session to be asked for.
        var error = await Record.ExceptionAsync(() => CallAsync(call, client, call == "thumbnail" ? server : other));

        Assert.Empty(other.Requests);
        Assert.Equal(call is "upload" or "download", error is StorageUnavailableException);
        Assert.Equal(call == "thumbnail" ? 2 : 1, server.Requests.Count);
        Assert.All(server.Requests, r => Assert.Equal(ApiKey, r.ApiKey));
    }

    [Theory]
    [InlineData("session", "/websocket")]
    [InlineData("test", "/websocket")]
    [InlineData("upload", "/server/files/upload")]
    [InlineData("download", "/server/files/gcodes/part.gcode")]
    [InlineData("thumbnail", "/server/files/gcodes/.thumbs/part.png")]
    public async Task A_printer_without_a_key_does_not_follow_a_redirect_either(string call, string path)
    {
        await using var other = new FakeMoonrakerServer();
        await using var server = new FakeMoonrakerServer(redirectTo: other, redirectWebSockets: call != "thumbnail");
        await using var client = Client(server, apiKey: null);

        var error = await Record.ExceptionAsync(() => CallAsync(call, client, call == "thumbnail" ? server : other));

        Assert.Empty(other.Requests);
        Assert.Equal(call is "upload" or "download", error is StorageUnavailableException);
        Assert.Equal(path, server.Requests[^1].Path);
        Assert.Equal(call == "thumbnail" ? 2 : 1, server.Requests.Count);
    }

    [Fact]
    public async Task A_redirect_asks_for_the_final_address_without_repeating_where_it_leads()
    {
        await using var other = new FakeMoonrakerServer();
        await using var server = new FakeMoonrakerServer(redirectTo: other);
        var loggers = new RecordingLoggers();
        await using var client = Client(server, apiKey: null, loggers);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var sink = new OfflineSink();

        var test = await client.TestConnectionAsync(Ct);
        var upload = await Assert.ThrowsAsync<StorageUnavailableException>(() => client.UploadFileAsync(new MemoryStream([1]), "part.gcode", Ct));
        var download = await Assert.ThrowsAsync<StorageUnavailableException>(() => client.DownloadFileAsync("part.gcode", Stream.Null, Ct));
        var session = client.RunAsync(sink, stop.Token);
        await sink.Offline.Task.WaitAsync(Ct);
        await stop.CancelAsync();
        await session;

        Assert.False(test.Success);
        var condition = Assert.Single(sink.Conditions);
        Assert.Equal("connection.failed", condition.Code);
        Assert.All([test.Error, upload.Message, download.Message, condition.Message], text => Assert.Contains("redirects to another", text));
        Assert.DoesNotContain(other.Address, $"{test.Error} {upload} {download} {condition.Message} {string.Join('\n', loggers.Lines)}");
    }

    [Theory]
    [InlineData("a1b2c3-test\nkey")]
    [InlineData("a1b2c3-test\r\nX-Other: key")]
    [InlineData("a1b2c3-test-ключ")]
    public async Task A_key_that_cannot_be_sent_is_refused_and_never_logged(string apiKey)
    {
        await using var server = new FakeMoonrakerServer();
        var loggers = new RecordingLoggers();
        await using var client = Client(server, apiKey, loggers);

        var sink = new OfflineSink();

        var test = await client.TestConnectionAsync(Ct);
        var upload = await Assert.ThrowsAsync<ValidationException>(() => client.UploadFileAsync(new MemoryStream([1]), "part.gcode", Ct));
        var download = await Assert.ThrowsAsync<ValidationException>(() => client.DownloadFileAsync("part.gcode", Stream.Null, Ct));
        await client.RunAsync(sink, Ct);

        Assert.Empty(server.Requests);
        Assert.False(test.Success);
        Assert.True(sink.Offline.Task.IsCompleted);
        Assert.NotEmpty(loggers.Lines);
        Assert.DoesNotContain("a1b2c3", $"{test.Error} {upload} {download} {string.Join('\n', loggers.Lines)}");
    }
}
