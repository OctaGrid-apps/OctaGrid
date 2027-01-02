using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// A Bambu printer on loopback: TLS with a certificate the test chooses, a login it can refuse, and one report for each
/// MQTT subscription. It serves either MQTT or, with <c>files</c>, the login of implicit FTPS.
/// </summary>
internal sealed class FakeBambuPrinter : IAsyncDisposable
{
    public const string AccessCode = "12345678";
    public const string Serial = "22E8BJ620700748";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly TaskCompletionSource _disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly bool _files;
    private int _handshakes;
    private int _logins;
    private volatile X509Certificate2 _certificate;

    public FakeBambuPrinter(X509Certificate2 certificate, bool files = false)
    {
        _files = files;
        _certificate = certificate;
        _listener.Start();
        Address = _listener.LocalEndpoint.ToString()!;
        _accepting = AcceptAsync();
    }

    public string Address { get; }

    /// <summary>What new connections are shown.</summary>
    public X509Certificate2 Certificate
    {
        get => _certificate;
        set => _certificate = value;
    }

    public bool RefusesLogin { get; set; }

    public bool RefusesSubscription { get; set; }

    public bool IgnoresSubscription { get; set; }

    /// <summary>The model the printer names before its first report, or null when it does not say.</summary>
    public string? ProductName { get; init; }

    /// <summary>Whether the printer names its model only after its first report.</summary>
    public bool NamesModelLate { get; init; }

    /// <summary>The <c>print</c> object of the first report, in place of the idle one.</summary>
    public string? FirstReport { get; init; }

    /// <summary>The command the printer refuses; null when it takes all.</summary>
    public string? RefusedCommand { get; init; }

    /// <summary>The <c>print</c> commands that arrived, each of which was answered.</summary>
    public ChannelReader<JsonElement> Commands => _commands.Reader;

    private readonly Channel<JsonElement> _commands = Channel.CreateUnbounded<JsonElement>();

    /// <summary>The address of the live view the printer reports, or "disable".</summary>
    public string LiveView { get; init; } = "disable";

    /// <summary>
    /// Whether the first report leaves out what the printer does and the answer to the first request for the full state
    /// is lost, so only a repeated request tells.
    /// </summary>
    public bool LosesFirstFullState { get; init; }

    /// <summary>Set once a client that signed in said goodbye.</summary>
    public Task Disconnected => _disconnected.Task;

    /// <summary>The topic of the last subscription.</summary>
    public string? Topic { get; private set; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>How many connections were made.</summary>
    public int Handshakes => Volatile.Read(ref _handshakes);

    /// <summary>How often the access code arrived.</summary>
    public int Logins => Volatile.Read(ref _logins);

    /// <summary>A self-signed certificate that names a serial number, with a new key unless one is given.</summary>
    public static X509Certificate2 CreateCertificate(string serial = Serial, RSA? key = null)
    {
        using var created = key is null ? RSA.Create(2048) : null;
        var request = new CertificateRequest($"CN={serial}", key ?? created!, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        // Windows serves TLS only with a key that was imported.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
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

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                Interlocked.Increment(ref _handshakes);
                await using var tls = new SslStream(client.GetStream());
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, _stop.Token);
                if (_files)
                {
                    await ServeFilesAsync(tls);
                    return;
                }

                var fullStateRequests = 0;
                while (true)
                {
                    var (type, body) = await ReadPacketAsync(tls);
                    switch (type >> 4)
                    {
                        case 1:
                            if (Encoding.UTF8.GetString(body).Contains(AccessCode, StringComparison.Ordinal))
                            {
                                Interlocked.Increment(ref _logins);
                            }

                            await tls.WriteAsync(new byte[] { 0x20, 2, 0, (byte)(RefusesLogin ? 5 : 0) }, _stop.Token);
                            break;
                        case 8:
                            Topic = Encoding.UTF8.GetString(body, 4, (body[2] << 8) | body[3]);
                            if (IgnoresSubscription)
                            {
                                break;
                            }

                            await tls.WriteAsync(new byte[] { 0x90, 3, body[0], body[1], (byte)(RefusesSubscription ? 0x80 : 0) }, _stop.Token);
                            if (ProductName is { } model && !NamesModelLate)
                            {
                                await tls.WriteAsync(ModelReport(model), _stop.Token);
                            }

                            if (LosesFirstFullState)
                            {
                                await tls.WriteAsync(Report("""{"print":{"bed_temper":30.0,"lights_report":[]}}"""), _stop.Token);
                                break;
                            }

                            await tls.WriteAsync(
                                FirstReport is { } first
                                    ? Report($$"""{"print":{{first}}}""")
                                    : Report($$$$"""{"print":{"gcode_state":"IDLE","lights_report":[],"ipcam":{"rtsp_url":"{{{{LiveView}}}}"}}}"""),
                                _stop.Token);
                            if (NamesModelLate && ProductName is { } late)
                            {
                                await tls.WriteAsync(ModelReport(late), _stop.Token);
                            }

                            break;
                        case 3 when LosesFirstFullState && Encoding.UTF8.GetString(body).Contains("pushall", StringComparison.Ordinal):
                            if (++fullStateRequests > 1)
                            {
                                await tls.WriteAsync(Report("""{"print":{"gcode_state":"RUNNING","lights_report":[]}}"""), _stop.Token);
                            }

                            break;
                        case 3:
                            // Published at QoS 0: the topic, then the payload.
                            using (var message = JsonDocument.Parse(body.AsMemory(2 + ((body[0] << 8) | body[1]))))
                            {
                                if (message.RootElement.TryGetProperty("print", out var print))
                                {
                                    _commands.Writer.TryWrite(print.Clone());
                                    await tls.WriteAsync(
                                        Report($$$"""{"print":{"command":"{{{print.GetProperty("command").GetString()}}}","sequence_id":"{{{print.GetProperty("sequence_id").GetString()}}}","result":"{{{(print.GetProperty("command").GetString() == RefusedCommand ? "fail" : "success")}}}"}}"""),
                                        _stop.Token);
                                }
                            }

                            break;
                        case 12:
                            await tls.WriteAsync(new byte[] { 0xD0, 0 }, _stop.Token);
                            break;
                        case 14:
                            _disconnected.TrySetResult();
                            return;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or AuthenticationException)
            {
                // The client refused the certificate or went away, or the test is over.
            }
        }
    }

    private async Task ServeFilesAsync(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII);
        Task ReplyAsync(string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\r\n"), _stop.Token).AsTask();
        await ReplyAsync("220 ready");
        while (await reader.ReadLineAsync(_stop.Token) is { } line)
        {
            if (line == $"PASS {AccessCode}")
            {
                Interlocked.Increment(ref _logins);
            }

            await ReplyAsync(line.Split(' ')[0] switch
            {
                "USER" => "331 password",
                "PASS" => "230 welcome",
                "FEAT" => "211-Features:\r\n SIZE\r\n211 End",
                "SYST" => "215 UNIX Type: L8",
                "PWD" => "257 \"/\" is the current folder",
                "QUIT" => "221 bye",
                _ => "200 ok",
            });
        }
    }

    private async Task<(byte Type, byte[] Body)> ReadPacketAsync(Stream stream)
    {
        var one = new byte[1];
        await stream.ReadExactlyAsync(one, _stop.Token);
        var type = one[0];
        var length = 0;
        var shift = 0;
        do
        {
            await stream.ReadExactlyAsync(one, _stop.Token);
            length |= (one[0] & 0x7F) << shift;
            shift += 7;
        }
        while ((one[0] & 0x80) != 0);

        var body = new byte[length];
        await stream.ReadExactlyAsync(body, _stop.Token);
        return (type, body);
    }

    private static byte[] ModelReport(string model) =>
        Report($$$"""{"info":{"command":"get_version","module":[{"name":"ota","product_name":"{{{model}}}"}]}}""");

    private static byte[] Report(string json)
    {
        var topic = Encoding.UTF8.GetBytes($"device/{Serial}/report");
        byte[] body = [0, (byte)topic.Length, .. topic, .. Encoding.UTF8.GetBytes(json)];
        byte[] length = body.Length < 0x80 ? [(byte)body.Length] : [(byte)((body.Length & 0x7F) | 0x80), (byte)(body.Length >> 7)];
        return [0x30, .. length, .. body];
    }
}
