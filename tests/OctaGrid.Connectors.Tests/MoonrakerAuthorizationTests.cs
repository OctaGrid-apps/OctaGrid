using System.Collections.Concurrent;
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

        public void Send(PrinterTelemetry telemetry)
        {
            if (telemetry.State == UniversalPrinterState.Offline)
            {
                Offline.TrySetResult();
            }
        }
    }

    private sealed class RecordingLoggers : ILoggerFactory, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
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
    public async Task A_printer_without_a_key_still_follows_a_redirect(string call, string path)
    {
        await using var other = new FakeMoonrakerServer();
        await using var server = new FakeMoonrakerServer(redirectTo: other);
        await using var client = Client(server, apiKey: null);

        await CallAsync(call, client, other);

        Assert.Equal(new FakeMoonrakerServer.Request(path, null), Assert.Single(other.Requests));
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
