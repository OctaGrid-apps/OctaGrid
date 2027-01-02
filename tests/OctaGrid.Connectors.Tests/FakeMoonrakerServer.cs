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
    private volatile TaskCompletionSource _drop = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _accepting;
    private volatile JsonRpc? _rpc;
    private int _subscribeCount;
    private volatile bool _cancelSubscribes;
    private volatile string? _subscribeRefusal;
    private volatile string? _commandRefusal;
    private volatile bool _holdCommands;
    private readonly ConcurrentQueue<string> _commands = new();
    private readonly ConcurrentQueue<string> _scripts = new();
    private readonly SemaphoreSlim _commandArrived = new(0);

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

    /// <summary>When set, subscribes are refused with this message.</summary>
    public string? SubscribeRefusal
    {
        get => _subscribeRefusal;
        set => _subscribeRefusal = value;
    }

    /// <summary>The status a subscribe is answered with.</summary>
    public object Status { get; init; } = new { };

    /// <summary>The status an object query is answered with; by default one that lists no heaters.</summary>
    public object QueryStatus { get; init; } = new { configfile = new { config = new { } } };

    /// <summary>The webcams the server lists.</summary>
    public IReadOnlyList<object> Webcams { get; init; } = [];

    /// <summary>When set, print and file commands are refused with this message.</summary>
    public string? CommandRefusal
    {
        get => _commandRefusal;
        set => _commandRefusal = value;
    }

    /// <summary>Whether print and file commands are never answered.</summary>
    public bool HoldCommands
    {
        get => _holdCommands;
        set => _holdCommands = value;
    }

    /// <summary>Whether only the first command is held or refused, and later ones are answered.</summary>
    public bool OnlyFirstCommandFails { get; init; }

    /// <summary>The error code of <see cref="CommandRefusal"/>.</summary>
    public int CommandRefusalCode { get; init; } = 400;

    /// <summary>The methods of the print and file commands that arrived.</summary>
    public IReadOnlyList<string> Commands => [.. _commands];

    /// <summary>The G-code scripts that arrived.</summary>
    public IReadOnlyList<string> Scripts => [.. _scripts];

    /// <summary>Completes when the next print or file command has arrived, before it is answered.</summary>
    public Task CommandArrivedAsync(CancellationToken cancellationToken) => _commandArrived.WaitAsync(cancellationToken);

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

    /// <summary>Tells the connected client a changed status.</summary>
    public Task NotifyStatusAsync(object status, CancellationToken cancellationToken) =>
        _rpc!.NotifyAsync("notify_status_update", status, 0d).WaitAsync(cancellationToken);

    /// <summary>Closes the open websockets without a closing handshake. The client can connect again.</summary>
    public void DropConnections()
    {
        var drop = _drop;
        _drop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        drop.TrySetResult();
    }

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
        public object Query(JsonElement query) => new { status = _server.QueryStatus };

        [JsonRpcMethod("server.webcams.list")]
        public object ListWebcams() => new { webcams = _server.Webcams };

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

            if (_server.SubscribeRefusal is { } refusal)
            {
                throw new LocalRpcException(refusal) { ErrorCode = 503 };
            }

            return new { status = _server.Status };
        }

        [JsonRpcMethod("printer.print.start", UseSingleObjectParameterDeserialization = true)]
        public Task<object> StartAsync(JsonElement file) => CommandAsync("printer.print.start", "ok");

        [JsonRpcMethod("printer.print.pause")]
        public Task<object> PauseAsync() => CommandAsync("printer.print.pause", "ok");

        [JsonRpcMethod("printer.print.resume")]
        public Task<object> ResumeAsync() => CommandAsync("printer.print.resume", "ok");

        [JsonRpcMethod("printer.print.cancel")]
        public Task<object> CancelAsync() => CommandAsync("printer.print.cancel", "ok");

        [JsonRpcMethod("printer.gcode.script", UseSingleObjectParameterDeserialization = true)]
        public Task<object> ScriptAsync(JsonElement script)
        {
            _server._scripts.Enqueue(script.GetProperty("script").GetString()!);
            return CommandAsync("printer.gcode.script", "ok");
        }

        [JsonRpcMethod("server.files.list")]
        public Task<object> ListAsync() => CommandAsync("server.files.list", Array.Empty<object>());

        [JsonRpcMethod("server.files.get_directory", UseSingleObjectParameterDeserialization = true)]
        public Task<object> DirectoryAsync(JsonElement folder) => CommandAsync("server.files.get_directory", new
        {
            dirs = Array.Empty<object>(),
            files = folder.GetProperty("path").GetString() == "gcodes"
                ? new[] { new { filename = "part.gcode", size = 2048 }, new { filename = "notes.txt", size = 12 } }
                : [],
        });

        [JsonRpcMethod("server.files.delete_file", UseSingleObjectParameterDeserialization = true)]
        public Task<object> DeleteAsync(JsonElement file) => CommandAsync("server.files.delete_file", new { });

        private async Task<object> CommandAsync(string method, object answer)
        {
            _server._commands.Enqueue(method);
            _server._commandArrived.Release();
            if (_server.OnlyFirstCommandFails && _server._commands.Count > 1)
            {
                return answer;
            }

            if (_server.HoldCommands)
            {
                await Task.Delay(Timeout.Infinite, _server._stop.Token);
            }

            return _server.CommandRefusal is { } refusal ? throw new LocalRpcException(refusal) { ErrorCode = _server.CommandRefusalCode } : answer;
        }

        [JsonRpcMethod("server.files.metadata", UseSingleObjectParameterDeserialization = true)]
        public static object Metadata(JsonElement file) => new
        {
            thumbnails = new[] { new { width = 32, height = 32, relative_path = ".thumbs/part.png" } },
        };
    }
}
