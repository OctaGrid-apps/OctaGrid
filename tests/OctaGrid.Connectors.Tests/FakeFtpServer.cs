using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentFTP;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// A plain FTP server on loopback that serves one content, for what only a real client shows: which reply it takes for which
/// command. When the client cuts a transfer off, the reply that ends it comes only with the next command, as from a
/// printer that is slow to notice.
/// </summary>
internal sealed class FakeFtpServer : IAsyncDisposable
{
    public const string FileName = "grown.gcode.3mf";

    private readonly byte[] _content;
    private readonly long _listedBytes;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private int _transfers;
    private volatile bool _losesConnections;
    private volatile string? _refusedListing;

    /// <param name="content">What the file sends.</param>
    /// <param name="listedBytes">The size its listing claims; the real one by default.</param>
    public FakeFtpServer(byte[] content, long? listedBytes = null)
    {
        _content = content;
        _listedBytes = listedBytes ?? content.Length;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = AcceptAsync();
    }

    public int Port { get; }

    /// <summary>The files a listing shows, each with its date; they all send the same content.</summary>
    public IReadOnlyList<(string Name, string Date)> Files { get; init; } = [(FileName, "Jan 01 2026")];

    /// <summary>A file the server lists but will not send.</summary>
    public string? RefusedFile { get; init; }

    /// <summary>How often the file was asked for.</summary>
    public int Transfers => Volatile.Read(ref _transfers);

    /// <summary>The path of each request for a file, as the client sent it.</summary>
    public ConcurrentQueue<string> Requested { get; } = new();

    /// <summary>While set, the connection is lost as soon as the file is asked for.</summary>
    public bool LosesConnections
    {
        get => _losesConnections;
        set => _losesConnections = value;
    }

    /// <summary>
    /// While set, the card cannot be read: a file is answered for as if it were missing, and a listing ends with this
    /// reply. One with a success code comes after an empty listing, as from vsftpd.
    /// </summary>
    public string? RefusedListing
    {
        get => _refusedListing;
        set => _refusedListing = value;
    }

    /// <summary>A client of this server, signed in with a printer's user name.</summary>
    public AsyncFtpClient CreateClient() =>
        new("127.0.0.1", "bblp", "12345678", Port, new FtpConfig { EncryptionMode = FtpEncryptionMode.None });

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
        TcpListener? data = null;
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                Task ReplyAsync(string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\r\n"), _stop.Token).AsTask();

                var isCutOff = false;
                await ReplyAsync("220 ready");
                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    if (isCutOff)
                    {
                        isCutOff = false;
                        await ReplyAsync("426 the transfer was cut off");
                    }

                    switch (line.Split(' ')[0])
                    {
                        case "USER":
                            await ReplyAsync("331 password");
                            break;
                        case "PASS":
                            await ReplyAsync("230 welcome");
                            break;
                        case "FEAT":
                            await ReplyAsync("211-Features:\r\n EPSV\r\n SIZE\r\n211 End");
                            break;
                        case "SYST":
                            await ReplyAsync("215 UNIX Type: L8");
                            break;
                        case "PWD":
                            await ReplyAsync("257 \"/\" is the current folder");
                            break;
                        case "SIZE" or "MDTM" when RefusedListing is not null:
                            await ReplyAsync("550 Could not get file size.");
                            break;
                        case "LIST" when RefusedListing is { } refusal:
                            if (refusal.StartsWith('2'))
                            {
                                await SendAsync(data!, ReplyAsync, []);
                            }

                            await ReplyAsync(refusal);
                            break;
                        case "SIZE":
                            await ReplyAsync($"213 {_listedBytes}");
                            break;
                        case "EPSV":
                            data?.Stop();
                            data = new TcpListener(IPAddress.Loopback, 0);
                            data.Start();
                            await ReplyAsync($"229 Extended passive mode (|||{((IPEndPoint)data.LocalEndpoint).Port}|)");
                            break;
                        case "LIST":
                            await SendAsync(data!, ReplyAsync, Encoding.ASCII.GetBytes(string.Concat(
                                Files.Select(f => $"-rw-rw-rw-    1 0        0        {_listedBytes} {f.Date} {f.Name}\r\n"))));
                            await ReplyAsync("226 done");
                            break;
                        case "RETR" when RefusedFile is { } refused && line.EndsWith(refused, StringComparison.Ordinal):
                            await ReplyAsync("550 Failed to open file.");
                            break;
                        case "RETR":
                            Interlocked.Increment(ref _transfers);
                            Requested.Enqueue(line["RETR ".Length..]);
                            if (LosesConnections)
                            {
                                // Reset rather than closed, so the client notices at once instead of after its timeout.
                                client.LingerState = new LingerOption(true, 0);
                                client.Client.Dispose();
                                return;
                            }

                            isCutOff = !await SendAsync(data!, ReplyAsync, _content);
                            if (!isCutOff)
                            {
                                await ReplyAsync("226 done");
                            }

                            break;
                        case "QUIT":
                            await ReplyAsync("221 bye");
                            return;
                        default:
                            await ReplyAsync("200 ok");
                            break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // The client went away, or the test is over.
        }
        finally
        {
            data?.Stop();
        }
    }

    /// <returns>Whether the client took everything.</returns>
    private async Task<bool> SendAsync(TcpListener data, Func<string, Task> replyAsync, byte[] content)
    {
        using var client = await data.AcceptTcpClientAsync(_stop.Token);
        await replyAsync("150 sending");
        try
        {
            foreach (var piece in content.Chunk(64 * 1024))
            {
                await client.GetStream().WriteAsync(piece, _stop.Token);
            }

            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
