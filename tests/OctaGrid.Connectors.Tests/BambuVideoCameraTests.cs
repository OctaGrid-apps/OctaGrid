using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Testing;

namespace OctaGrid.Connectors.Tests;

/// <summary>The video camera of the X1, P2 and H2: the RTSP session, and that only the known printer is signed in to.</summary>
public sealed class BambuVideoCameraTests : IDisposable
{
    private const string AccessCode = "12345678";
    private const string Description = """
        v=0
        m=audio 0 RTP/AVP 97
        a=control:track2
        m=video 0 RTP/AVP 96
        a=rtpmap:96 H264/90000
        a=fmtp:96 packetization-mode=1;profile-level-id=640028;sprop-parameter-sets=Z0E=,aEI=
        a=control:track1
        """;

    private static readonly byte[] ParameterSets = [0, 0, 0, 1, 0x67, 0x41, 0, 0, 0, 1, 0x68, 0x42];

    private readonly X509Certificate2 _certificate = FakeBambuPrinter.CreateCertificate();
    private readonly BambuCertificates _certificates = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ManualTimeProvider _time = new();

    public BambuVideoCameraTests()
    {
        _listener.Start();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _listener.Dispose();
        _certificate.Dispose();
    }

    [Fact]
    public async Task The_video_plays_after_a_digest_sign_in_that_does_not_send_the_access_code()
    {
        await TrustAsync();
        var printer = ServeAsync(async session =>
        {
            await session.SignInAsync();
            await session.SendAsync(Packet([0x65, 1, 2], marker: true, time: 1));
            await session.SendAsync(Packet([0x41, 3], marker: true, time: 2));
        });

        await using var pictures = Watch().GetAsyncEnumerator(Ct);
        Assert.True(await pictures.MoveNextAsync());
        Assert.Equal([.. ParameterSets, 0, 0, 0, 1, 0x65, 1, 2], pictures.Current);
        _time.Advance(BambuVideoCamera.PictureInterval);
        Assert.True(await pictures.MoveNextAsync());
        Assert.Equal([0, 0, 0, 1, 0x41, 3], pictures.Current);

        var requests = (await printer).Requests;
        Assert.Equal(["DESCRIBE", "DESCRIBE", "SETUP", "PLAY"], requests.Select(r => r.Split(' ')[0]));
        Assert.StartsWith("DESCRIBE rtsps://10.0.0.9:322/streaming/live/1 RTSP/1.0\r\n", requests[0], StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", requests[0], StringComparison.Ordinal);
        Assert.StartsWith("SETUP rtsps://10.0.0.9:322/streaming/live/1/track1 RTSP/1.0\r\n", requests[2], StringComparison.Ordinal);
        Assert.Contains("Session: 7F\r\n", requests[3], StringComparison.Ordinal);
        Assert.All(requests, r => Assert.DoesNotContain(AccessCode, r, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Video_that_starts_before_the_answer_to_play_is_not_lost()
    {
        await TrustAsync();
        _ = ServeAsync(session => session.SignInAsync(beforePlayAnswer: Packet([0x65, 1], marker: true, time: 1)));

        Assert.Equal([.. ParameterSets, 0, 0, 0, 1, 0x65, 1], await FirstAsync(Watch()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_certificate_the_printer_is_not_known_by_gets_no_request(bool knowsAnother)
    {
        if (knowsAnother)
        {
            using var other = FakeBambuPrinter.CreateCertificate();
            await _certificates.RememberFirstAsync(BambuCertificates.KeyOf(other)!, Ct);
        }

        var received = 0;
        var printer = ServeAsync(async session => received = (await session.ReadRequestAsync()).Length);

        await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Watch()));

        await Record.ExceptionAsync(() => printer);
        Assert.Equal(0, received);
    }

    [Fact]
    public async Task A_wrong_access_code_is_tried_once_and_reported()
    {
        await TrustAsync();
        var printer = ServeAsync(async session =>
        {
            await session.ReadRequestAsync();
            await session.AnswerAsync("401 Unauthorized", Session.Challenge);
            await session.ReadRequestAsync();
            await session.AnswerAsync("401 Unauthorized", Session.Challenge);
        });

        var error = await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Watch()));

        Assert.Equal("The printer's camera refused the LAN access code.", error.Message);
        Assert.Equal(2, (await printer).Requests.Count);
    }

    [Fact]
    public async Task A_sign_in_that_would_send_the_access_code_itself_is_refused()
    {
        await TrustAsync();
        var printer = ServeAsync(async session =>
        {
            await session.ReadRequestAsync();
            await session.AnswerAsync("401 Unauthorized", "WWW-Authenticate: Basic realm=\"x\"\r\n");
        });

        await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Watch()));

        Assert.Single((await printer).Requests);
    }

    [Fact]
    public async Task A_session_the_printer_ends_goes_on_in_a_new_one_unless_that_shows_nothing()
    {
        await TrustAsync();
        var printer = Task.Run(async () =>
        {
            await ServeAsync(async session =>
            {
                await session.SignInAsync();
                await session.SendAsync(Packet([0x65, 1], marker: true, time: 1));
            });
            await ServeAsync(async session =>
            {
                await session.SignInAsync();
                await session.SendAsync(Packet([0x65, 2], marker: true, time: 1));
            });
            await ServeAsync(session => session.SignInAsync());
        }, Ct);

        await using var pictures = Watch().GetAsyncEnumerator(Ct);
        Assert.True(await pictures.MoveNextAsync());
        Assert.True(await NextSessionAsync());
        Assert.Equal(2, pictures.Current[^1]);
        var error = await Assert.ThrowsAsync<CameraUnavailableException>(NextSessionAsync);
        Assert.Equal("The printer closed the camera connection.", error.Message);
        await printer;

        async Task<bool> NextSessionAsync()
        {
            var pausing = _time.NextTimerCreated();
            var next = pictures.MoveNextAsync().AsTask();
            await pausing.WaitAsync(Ct);
            _time.Advance(BambuVideoCamera.ReconnectDelay);
            return await next;
        }
    }

    [Fact]
    public void A_challenge_with_quality_of_protection_is_answered_with_a_counted_digest()
    {
        var challenge = RtspVideo.ReadChallenge("Digest realm=\"r\", qop=\"auth,auth-int\", nonce=\"n\", opaque=\"o\"")!;

        var answer = RtspVideo.ReadChallenge(RtspVideo.Authorize(challenge, "PLAY", "rtsps://p/", AccessCode, count: 10))!;

        Assert.Equal(("0000000a", "auth", "o"), (answer["nc"], answer["qop"], answer["opaque"]));
        var expected = Hash($"{Hash($"bblp:r:{AccessCode}")}:n:0000000a:{answer["cnonce"]}:auth:{Hash("PLAY:rtsps://p/")}");
        Assert.Equal(expected, answer["response"]);

        static string Hash(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.ASCII.GetBytes(text)));
    }

    [Fact]
    public async Task Pictures_between_two_shown_ones_are_decoded_but_not_shown()
    {
        await TrustAsync();
        _ = ServeAsync(async session =>
        {
            await session.SignInAsync();
            for (byte i = 1; i <= 3; i++)
            {
                await session.SendAsync(Packet([0x65, i], marker: true, time: i));
            }

            await Task.Delay(Timeout.Infinite, Ct);
        });
        var decoder = new FakeDecoder();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var pictures = Watch(decoder, stop.Token).GetAsyncEnumerator(Ct);
        Assert.True(await pictures.MoveNextAsync());

        var next = pictures.MoveNextAsync().AsTask();
        for (var i = 0; i < 3; i++)
        {
            await decoder.Decoded.Reader.ReadAsync(Ct);
        }

        Assert.False(next.IsCompleted);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
    }

    [Fact]
    public async Task A_camera_without_a_picture_fails_in_time_although_it_sends_video()
    {
        await TrustAsync();
        _ = ServeAsync(async session =>
        {
            await session.SignInAsync();
            await session.SendAsync(Packet([0x41, 1], marker: true, time: 1));
            await Task.Delay(Timeout.Infinite, Ct);
        });
        var decoder = new FakeDecoder { ShowsNothing = true };
        var first = FirstAsync(Watch(decoder));
        await decoder.Decoded.Reader.ReadAsync(Ct);

        _time.Advance(BambuCamera.Stall);

        await Assert.ThrowsAsync<CameraUnavailableException>(() => first);
    }

    [Fact]
    public async Task The_session_is_kept_alive_and_the_answer_does_not_disturb_the_video()
    {
        await TrustAsync();
        var kept = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = ServeAsync(async session =>
        {
            await session.SignInAsync(sessionTimeout: 20);
            await session.SendAsync(Packet([0x65, 1], marker: true, time: 1));
            kept.SetResult(await session.ReadRequestAsync());
            await session.AnswerAsync("200 OK", "Public: OPTIONS\r\n");
            await session.SendAsync(Packet([0x65, 2], marker: true, time: 2));
        });
        await using var pictures = Watch().GetAsyncEnumerator(Ct);
        Assert.True(await pictures.MoveNextAsync());

        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await pictures.MoveNextAsync());

        Assert.Equal(2, pictures.Current[^1]);
        Assert.StartsWith("OPTIONS ", await kept.Task, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\n\r\n")]
    [InlineData("RTSP/1.0 200 OK\r\nContent-Length: 9999999\r\n\r\n")]
    [InlineData("RTSP/1.0 200 OK\r\nno colon\r\n\r\n")]
    [InlineData("RTSP/1.0 404 Not Found\r\n\r\n")]
    [InlineData("RTSP/1.0 200 OK\r\nContent-Length: 0\r\n\r\n")]
    public async Task An_answer_that_makes_no_sense_is_reported(string answer)
    {
        await TrustAsync();
        _ = ServeAsync(async session =>
        {
            await session.ReadRequestAsync();
            await session.SendAsync(Encoding.ASCII.GetBytes(answer));
        });

        await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Watch()));
    }

    [Fact]
    public async Task An_endless_answer_is_refused()
    {
        await TrustAsync();
        _ = ServeAsync(async session =>
        {
            await session.ReadRequestAsync();
            await session.SendAsync(Encoding.ASCII.GetBytes("RTSP/1.0 200 " + new string('x', 100_000)));
            await Task.Delay(Timeout.Infinite, Ct);
        });

        await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Watch()));
    }

    [Fact]
    public void Other_video_than_h264_is_refused() =>
        Assert.Throws<CameraUnavailableException>(() => RtspVideo.ReadDescription(Description.Replace("H264", "H265", StringComparison.Ordinal)));

    [Theory]
    [InlineData("Bambu Lab X1-Carbon", true)]
    [InlineData("Bambu Lab P2S", true)]
    [InlineData("Bambu Lab H2S", true)]
    [InlineData("Bambu Lab H2D", true)]
    [InlineData("Bambu Lab A1", false)]
    [InlineData("Bambu Lab P1S", false)]
    [InlineData("Bambu Lab A2L", false)]
    [InlineData("Bambu Lab Z9", false)]
    public void Only_known_models_are_asked_for_video(string productName, bool expected)
    {
        Assert.Equal(expected, BambuModel.HasVideoCamera(productName));
        Assert.False(BambuModel.HasVideoCamera(productName) && BambuModel.HasPictureCamera(productName));
    }

    internal static byte[] Packet(byte[] payload, bool marker, uint time)
    {
        var packet = new byte[12 + payload.Length];
        packet[0] = 0x80;
        packet[1] = (byte)(marker ? 0xE0 : 0x60);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), time);
        payload.CopyTo(packet, 12);
        return [(byte)'$', 0, (byte)(packet.Length >> 8), (byte)packet.Length, .. packet];
    }

    private static async Task<byte[]?> FirstAsync(IAsyncEnumerable<byte[]> pictures)
    {
        await foreach (var picture in pictures)
        {
            return picture;
        }

        return null;
    }

    private Task TrustAsync() => _certificates.RememberFirstAsync(BambuCertificates.KeyOf(_certificate)!, Ct);

    private IAsyncEnumerable<byte[]> Watch(FakeDecoder? decoder = null, CancellationToken? cancellationToken = null) =>
        BambuVideoCamera.StreamAsync(
            "10.0.0.9",
            async token =>
            {
                var client = new TcpClient();
                await client.ConnectAsync((IPEndPoint)_listener.LocalEndpoint, token);
                return client.GetStream();
            },
            _certificates, AccessCode, () => decoder ?? new FakeDecoder(), _time, NullLogger.Instance, cancellationToken ?? Ct);

    private async Task<Session> ServeAsync(Func<Session, Task> serve)
    {
        using var connection = await _listener.AcceptTcpClientAsync(Ct);
        await using var stream = new SslStream(connection.GetStream());
        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, Ct);
        var session = new Session(stream);
        await serve(session);
        return session;
    }

    /// <summary>Returns each access unit unchanged as a picture.</summary>
    private sealed class FakeDecoder : IVideoDecoder
    {
        public Channel<byte[]> Decoded { get; } = Channel.CreateUnbounded<byte[]>();

        public bool ShowsNothing { get; init; }

        public byte[]? Decode(ReadOnlySpan<byte> accessUnit, bool wantsPicture)
        {
            var picture = accessUnit.ToArray();
            Decoded.Writer.TryWrite(picture);
            return wantsPicture && !ShowsNothing ? picture : null;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>The printer's side of one session.</summary>
    private sealed class Session
    {
        public const string Challenge = "WWW-Authenticate: Digest realm=\"Bambu, camera\", nonce=\"abc=\", algorithm=MD5\r\n";

        private readonly Stream _stream;

        public Session(Stream stream)
        {
            _stream = stream;
        }

        public List<string> Requests { get; } = [];

        public async Task<string> ReadRequestAsync()
        {
            var request = new StringBuilder();
            var next = new byte[1];
            while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (await _stream.ReadAsync(next, Ct) == 0)
                {
                    return request.ToString();
                }

                request.Append((char)next[0]);
            }

            Requests.Add(request.ToString());
            return request.ToString();
        }

        public Task AnswerAsync(string status, string headers = "", string body = "") =>
            SendAsync(Encoding.ASCII.GetBytes($"RTSP/1.0 {status}\r\nCSeq: {Requests.Count}\r\n{headers}{(body.Length > 0 ? $"Content-Length: {body.Length}\r\n" : "")}\r\n{body}"));

        public Task SendAsync(byte[] data) => _stream.WriteAsync(data, Ct).AsTask();

        public async Task SignInAsync(byte[]? beforePlayAnswer = null, int sessionTimeout = 60)
        {
            await ReadRequestAsync();
            await AnswerAsync("401 Unauthorized", Challenge);
            RequireDigest(await ReadRequestAsync());
            await AnswerAsync("200 OK", "Content-Type: application/sdp\r\n", Description);
            RequireDigest(await ReadRequestAsync());
            await AnswerAsync("200 OK", $"Session: 7F;timeout={sessionTimeout}\r\nTransport: RTP/AVP/TCP;unicast;interleaved=0-1\r\n");
            RequireDigest(await ReadRequestAsync());
            await SendAsync(beforePlayAnswer ?? []);
            await AnswerAsync("200 OK");
        }

        private static void RequireDigest(string request)
        {
            var line = request.Split("\r\n")[0].Split(' ');
            var response = Hash($"{Hash($"bblp:Bambu, camera:{AccessCode}")}:abc=:{Hash($"{line[0]}:{line[1]}")}");
            Assert.Contains(
                $"Authorization: Digest username=\"bblp\", realm=\"Bambu, camera\", nonce=\"abc=\", uri=\"{line[1]}\", response=\"{response}\"\r\n",
                request, StringComparison.Ordinal);
        }

        private static string Hash(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.ASCII.GetBytes(text)));
    }
}
