using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Testing;

namespace OctaGrid.Connectors.Tests;

/// <summary>The A1 and P1 camera: the access code goes only to the known printer, and pictures are bounded.</summary>
public sealed class BambuCameraTests : IDisposable
{
    private const string AccessCode = "12345678";
    private static readonly byte[] Picture = [0xFF, 0xD8, 1, 2, 3, 0xFF, 0xD9];

    private readonly X509Certificate2 _certificate = FakeBambuPrinter.CreateCertificate();
    private readonly BambuCertificates _certificates = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public BambuCameraTests()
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
    public async Task The_login_is_sent_as_the_printer_expects_it_and_the_pictures_follow()
    {
        await _certificates.RememberFirstAsync(BambuCertificates.KeyOf(_certificate)!, Ct);
        var printer = ServeAsync(async stream =>
        {
            var login = new byte[80];
            await stream.ReadExactlyAsync(login, Ct);
            await stream.WriteAsync(Frame(Picture), Ct);
            await stream.WriteAsync(Frame([9]), Ct);
            return login;
        });

        await using var pictures = Watch().GetAsyncEnumerator(Ct);
        Assert.True(await pictures.MoveNextAsync());
        Assert.Equal(Picture, pictures.Current);
        Assert.True(await pictures.MoveNextAsync());
        Assert.Equal([9], pictures.Current);

        var sent = await printer;
        Assert.Equal([0x40, 0, 0, 0, 0, 0x30, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], sent[..16]);
        Assert.Equal("bblp".PadRight(32, '\0'), Encoding.ASCII.GetString(sent, 16, 32));
        Assert.Equal(AccessCode.PadRight(32, '\0'), Encoding.ASCII.GetString(sent, 48, 32));
        await Assert.ThrowsAsync<CameraUnavailableException>(() => pictures.MoveNextAsync().AsTask());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_certificate_the_printer_is_not_known_by_never_gets_the_access_code(bool knowsAnother)
    {
        if (knowsAnother)
        {
            using var other = FakeBambuPrinter.CreateCertificate();
            await _certificates.RememberFirstAsync(BambuCertificates.KeyOf(other)!, Ct);
        }

        var received = -1;
        var printer = ServeAsync(async stream =>
        {
            received = await stream.ReadAsync(new byte[80], Ct);
            return [];
        });

        await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Watch()));

        await Record.ExceptionAsync(() => printer);
        Assert.True(received <= 0);
        Assert.Empty(_certificates.Conditions);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(CameraFrameRules.MaxBytes + 1)]
    public async Task A_picture_of_an_impossible_size_is_refused(int size)
    {
        await _certificates.RememberFirstAsync(BambuCertificates.KeyOf(_certificate)!, Ct);
        _ = ServeAsync(async stream =>
        {
            await stream.ReadExactlyAsync(new byte[80], Ct);
            await stream.WriteAsync(Header(size), Ct);
            return [];
        });

        await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Watch()));
    }

    [Fact]
    public async Task A_camera_that_sends_nothing_fails_in_time()
    {
        await _certificates.RememberFirstAsync(BambuCertificates.KeyOf(_certificate)!, Ct);
        var time = new ManualTimeProvider();
        var signedIn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = ServeAsync(async stream =>
        {
            await stream.ReadExactlyAsync(new byte[80], Ct);
            signedIn.SetResult();
            await Task.Delay(Timeout.Infinite, Ct);
            return [];
        });
        var first = FirstAsync(Watch(time: time));
        await signedIn.Task.WaitAsync(Ct);

        time.Advance(BambuCamera.Stall);

        await Assert.ThrowsAsync<CameraUnavailableException>(() => first);
    }

    [Fact]
    public async Task An_access_code_that_does_not_fit_is_not_cut() =>
        await Assert.ThrowsAsync<CameraUnavailableException>(() => FirstAsync(Watch(new string('1', 33))));

    [Theory]
    [InlineData("Bambu Lab A1", true)]
    [InlineData("Bambu Lab A1 mini", true)]
    [InlineData("Bambu Lab P1P", true)]
    [InlineData("Bambu Lab P1S", true)]
    [InlineData("Bambu Lab P2S", false)]
    [InlineData("Bambu Lab X1-Carbon", false)]
    [InlineData("Bambu Lab H2D", false)]
    [InlineData("Bambu Lab A1 Ultra", false)]
    [InlineData("", false)]
    public void Only_the_a1_and_p1_send_pictures(string productName, bool expected) =>
        Assert.Equal(expected, BambuModel.HasPictureCamera(productName));

    [Fact]
    public void A_printer_that_has_not_named_its_model_does_not_say_whether_it_has_a_camera() =>
        Assert.Throws<NotFoundException>(() => BambuCamera.Describe(""));

    [Fact]
    public async Task A_printer_that_is_not_connected_does_not_say_whether_it_has_a_camera()
    {
        await using var client = new MqttClient(new PrinterProfile(
            Guid.NewGuid(), BambuLabConnector.Id, new Dictionary<string, string> { ["url"] = "127.0.0.1", ["apiKey"] = AccessCode }));

        await Assert.ThrowsAsync<NotFoundException>(() => client.GetCameraAsync(Ct));
    }

    private static byte[] Frame(byte[] picture) => [.. Header(picture.Length), .. picture];

    private static byte[] Header(int size)
    {
        var header = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(header, size);
        header[8] = 1;
        return header;
    }

    private static async Task<byte[]?> FirstAsync(IAsyncEnumerable<byte[]> pictures)
    {
        await foreach (var picture in pictures)
        {
            return picture;
        }

        return null;
    }

    private async Task<byte[]> ServeAsync(Func<Stream, Task<byte[]>> serve)
    {
        using var connection = await _listener.AcceptTcpClientAsync(Ct);
        await using var stream = new SslStream(connection.GetStream());
        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, Ct);
        return await serve(stream);
    }

    private IAsyncEnumerable<byte[]> Watch(string accessCode = AccessCode, TimeProvider? time = null) =>
        BambuCamera.StreamAsync(
            async token =>
            {
                var client = new TcpClient();
                await client.ConnectAsync((IPEndPoint)_listener.LocalEndpoint, token);
                return client.GetStream();
            },
            _certificates, accessCode, time ?? TimeProvider.System, Ct);
}
