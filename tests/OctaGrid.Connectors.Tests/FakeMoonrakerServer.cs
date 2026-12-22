using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StreamJsonRpc;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// A Moonraker server on loopback, for what only the real HTTP and websocket handlers show: the headers on the wire and
/// whether a redirect is followed.
/// </summary>
internal sealed class FakeMoonrakerServer : IAsyncDisposable
{
    private readonly ConcurrentQueue<Request> _requests = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Uri? _redirectTo;
    private readonly bool _redirectWebSockets;
    private readonly Task _accepting;

    /// <param name="redirectTo">When set, requests are redirected to the same path on this server.</param>
    /// <param name="redirectWebSockets">Whether <paramref name="redirectTo"/> covers websockets too, or only HTTP requests.</param>
    public FakeMoonrakerServer(FakeMoonrakerServer? redirectTo = null, bool redirectWebSockets = true)
    {
        _redirectWebSockets = redirectWebSockets;
        _redirectTo = redirectTo is null ? null : new Uri($"http://{redirectTo.Address}/");
        _listener.Start();
        Address = _listener.LocalEndpoint.ToString()!;
        _accepting = AcceptAsync();
    }

    /// <param name="Path">The path that was asked for.</param>
    /// <param name="ApiKey">The <c>X-Api-Key</c> header, or null when the request had none.</param>
    public sealed record Request(string Path, string? ApiKey);

    public string Address { get; }

    public IReadOnlyList<Request> Requests => [.. _requests];

    /// <summary>Completes when a client subscribed over the websocket, so its session is open.</summary>
    public TaskCompletionSource Subscribed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        var connections = new List<Task>();
        try
        {
            while (true)
            {
                connections.Add(ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token)));
            }
        }
        catch (Exception ex) when (_stop.IsCancellationRequested && ex is (OperationCanceledException or SocketException or ObjectDisposedException))
        {
            await Task.WhenAll(connections);
        }
    }

    private async Task ServeAsync(TcpClient connection)
    {
        using (connection)
        {
            try
            {
                await AnswerAsync(connection.GetStream());
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or WebSocketException)
            {
                // The client closed the connection or the test ended.
            }
        }
    }

    private async Task AnswerAsync(NetworkStream stream)
    {
        var head = await ReadHeadAsync(stream);
        var path = head[0].Split(' ')[1];
        var headers = head.Skip(1)
            .Select(line => line.Split(':', 2))
            .ToDictionary(parts => parts[0], parts => parts[1].Trim(), StringComparer.OrdinalIgnoreCase);
        if (headers.TryGetValue("Content-Length", out var length))
        {
            await stream.ReadExactlyAsync(new byte[int.Parse(length, CultureInfo.InvariantCulture)], _stop.Token);
        }

        _requests.Enqueue(new Request(path, headers.GetValueOrDefault("X-Api-Key")));

        var isWebSocket = headers.TryGetValue("Sec-WebSocket-Key", out var key);
        if (_redirectTo is not null && (_redirectWebSockets || !isWebSocket))
        {
            await WriteAsync(stream, $"HTTP/1.1 307 Temporary Redirect\r\nLocation: {new Uri(_redirectTo, path)}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        }
        else if (isWebSocket)
        {
            await ServeRpcAsync(stream, key!);
        }
        else
        {
            await WriteAsync(stream, "HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
        }
    }

    private async Task<string[]> ReadHeadAsync(NetworkStream stream)
    {
        var head = new StringBuilder();
        var next = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            await stream.ReadExactlyAsync(next, _stop.Token);
            head.Append((char)next[0]);
        }

        return head.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }

    private async Task ServeRpcAsync(NetworkStream stream, string key)
    {
        // The handshake answer RFC 6455 prescribes; it is not used for security.
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes($"{key}258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await WriteAsync(stream, $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n");

        using var webSocket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });
        using var rpc = new JsonRpc(new WebSocketMessageHandler(webSocket, new SystemTextJsonFormatter()), new Rpc(this));
        rpc.StartListening();
        await rpc.Completion.WaitAsync(_stop.Token);
    }

    private Task WriteAsync(NetworkStream stream, string text) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(text), _stop.Token).AsTask();

    private sealed class Rpc
    {
        private readonly FakeMoonrakerServer _server;

        public Rpc(FakeMoonrakerServer server)
        {
            _server = server;
        }

        [JsonRpcMethod("server.info")]
        public static object Info() => new { klippy_state = "ready" };

        [JsonRpcMethod("printer.objects.query", UseSingleObjectParameterDeserialization = true)]
        public static object Query(JsonElement query) => new { status = new { } };

        [JsonRpcMethod("printer.objects.subscribe", UseSingleObjectParameterDeserialization = true)]
        public object Subscribe(JsonElement objects)
        {
            _server.Subscribed.TrySetResult();
            return new { status = new { } };
        }

        [JsonRpcMethod("server.files.metadata", UseSingleObjectParameterDeserialization = true)]
        public static object Metadata(JsonElement file) => new
        {
            thumbnails = new[] { new { width = 32, height = 32, relative_path = ".thumbs/part.png" } },
        };
    }
}
