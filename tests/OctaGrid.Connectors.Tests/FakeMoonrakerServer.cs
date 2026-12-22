using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StreamJsonRpc;
using StreamJsonRpc.Protocol;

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
    private readonly SemaphoreSlim _subscribeArrived = new(0);
    private readonly SemaphoreSlim _subscribeAnswers;
    private readonly TaskCompletionSource _drop = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _accepting;
    private volatile JsonRpc? _rpc;
    private int _subscribeCount;
    private volatile bool _cancelSubscribes;

    /// <param name="redirectTo">When set, requests are redirected to the same path on this server.</param>
    /// <param name="redirectWebSockets">Whether <paramref name="redirectTo"/> covers websockets too, or only HTTP requests.</param>
    /// <param name="holdSubscribes">Whether each subscribe waits for <see cref="AnswerSubscribe"/> before it is answered.</param>
    public FakeMoonrakerServer(FakeMoonrakerServer? redirectTo = null, bool redirectWebSockets = true, bool holdSubscribes = false)
    {
        _subscribeAnswers = new SemaphoreSlim(holdSubscribes ? 0 : int.MaxValue);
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

    public int SubscribeCount => Volatile.Read(ref _subscribeCount);

    /// <summary>Completes when the next subscribe has arrived, before it is answered.</summary>
    public Task SubscribeArrivedAsync(CancellationToken cancellationToken) => _subscribeArrived.WaitAsync(cancellationToken);

    /// <summary>Answers one held subscribe.</summary>
    public void AnswerSubscribe() => _subscribeAnswers.Release();

    /// <summary>Whether subscribes are answered with JSON-RPC's error for a cancelled request.</summary>
    public bool CancelSubscribes
    {
        get => _cancelSubscribes;
        set => _cancelSubscribes = value;
    }

    /// <summary>Tells the connected client that Klipper is ready.</summary>
    public Task NotifyReadyAsync(CancellationToken cancellationToken) =>
        _rpc!.NotifyAsync("notify_klippy_ready").WaitAsync(cancellationToken);

    /// <summary>
    /// Exchanges enough messages with the connected client for a subscribe it had started, with the queries before it,
    /// to have arrived.
    /// </summary>
    public async Task SettleAsync(CancellationToken cancellationToken)
    {
        for (var i = 0; i < 20; i++)
        {
            try
            {
                await _rpc!.InvokeWithCancellationAsync("octagrid.test.unknown", cancellationToken: cancellationToken);
            }
            catch (RemoteMethodNotFoundException)
            {
                // The answer is all that is needed.
            }
        }
    }

    /// <summary>Closes the open websockets without a closing handshake.</summary>
    public void DropConnections() => _drop.TrySetResult();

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
        catch (Exception ex) when (_stop.IsCancellationRequested && ex is (OperationCanceledException or SocketException or InvalidOperationException))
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
        _rpc = rpc;
        rpc.StartListening();
        await await Task.WhenAny(rpc.Completion, _drop.Task).WaitAsync(_stop.Token);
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
        public static object Query(JsonElement query) => new { status = new { configfile = new { config = new { } } } };

        [JsonRpcMethod("printer.objects.subscribe", UseSingleObjectParameterDeserialization = true)]
        public async Task<object> SubscribeAsync(JsonElement objects)
        {
            Interlocked.Increment(ref _server._subscribeCount);
            _server.Subscribed.TrySetResult();
            _server._subscribeArrived.Release();
            await _server._subscribeAnswers.WaitAsync(_server._stop.Token);
            if (_server.CancelSubscribes)
            {
                throw new LocalRpcException("Cancelled.") { ErrorCode = (int)JsonRpcErrorCode.RequestCanceled };
            }

            return new { status = new { } };
        }

        [JsonRpcMethod("server.files.metadata", UseSingleObjectParameterDeserialization = true)]
        public static object Metadata(JsonElement file) => new
        {
            thumbnails = new[] { new { width = 32, height = 32, relative_path = ".thumbs/part.png" } },
        };
    }
}
