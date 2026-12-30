using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Text;
using OctaGrid.Extensions.Models;
using CameraUnavailableException = OctaGrid.Extensions.Models.Exceptions.CameraUnavailableException;
using NotFoundException = OctaGrid.Extensions.Models.Exceptions.NotFoundException;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Reads the camera of an A1 or P1, which sends about one JPEG picture a second over TLS on a dedicated port. The
/// protocol is undocumented; this follows the Home Assistant integration. The client sends 80 bytes: a header, then the
/// user name and the access code, each padded with zeros to 32 bytes. The printer answers with pictures, each preceded
/// by a 16-byte header that starts with the size of the picture.
/// </summary>
internal static class BambuCamera
{
    private const int Port = 6000;
    private const int FrameHeaderBytes = 16;
    private const int LoginFieldBytes = 32;
    private const string Username = "bblp";

    /// <summary>The time limit for connecting and for each picture.</summary>
    internal static readonly TimeSpan Stall = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Returns the camera of the model with this product name, or null when OctaGrid cannot show it on this system.
    /// </summary>
    /// <exception cref="NotFoundException">The printer has not named its model.</exception>
    public static PrinterCamera? Describe(string productName) =>
        productName.Length == 0
            ? throw new NotFoundException("The printer has not said which model it is yet.")
            : BambuModel.HasPictureCamera(productName) || (BambuModel.HasVideoCamera(productName) && BambuVideoCamera.IsSupported)
                ? new PrinterCamera()
                : null;

    /// <param name="connect">Opens the connection to the printer's camera port, before TLS.</param>
    /// <param name="certificates">The remembered keys of the printer. Nothing is sent to a host that presents another key.</param>
    /// <param name="accessCode">The printer's access code.</param>
    /// <param name="time">The clock for the stall timeout.</param>
    /// <param name="cancellationToken">Ends the stream.</param>
    public static async IAsyncEnumerable<byte[]> StreamAsync(
        Func<CancellationToken, Task<Stream>> connect,
        BambuCertificates certificates,
        string accessCode,
        TimeProvider time,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var login = Login(accessCode);
        using var stall = new CancellationTokenSource(Stall, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stall.Token);
        await using var camera = await GuardAsync(() => SignInAsync(connect, certificates, login, either.Token), cancellationToken).ConfigureAwait(false);
        while (true)
        {
            stall.CancelAfter(Stall);
            yield return await GuardAsync(() => ReadFrameAsync(camera, either.Token), cancellationToken).ConfigureAwait(false);
        }
    }

    public static Task<Stream> ConnectAsync(string host, CancellationToken cancellationToken) => ConnectAsync(host, Port, cancellationToken);

    public static async Task<Stream> ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(client.Client, ownsSocket: true);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static byte[] Login(string accessCode)
    {
        if (accessCode.Length > LoginFieldBytes || !Ascii.IsValid(accessCode))
        {
            throw new CameraUnavailableException("The printer's LAN access code is not valid.");
        }

        var login = new byte[16 + (2 * LoginFieldBytes)];
        BinaryPrimitives.WriteUInt32LittleEndian(login, 0x40);
        BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(4), 0x3000);
        Encoding.ASCII.GetBytes(Username, login.AsSpan(16));
        Encoding.ASCII.GetBytes(accessCode, login.AsSpan(16 + LoginFieldBytes));
        return login;
    }

    private static async Task<SslStream> SignInAsync(
        Func<CancellationToken, Task<Stream>> connect, BambuCertificates certificates, byte[] login, CancellationToken cancellationToken)
    {
        var tls = await SecureAsync(connect, certificates, cancellationToken).ConfigureAwait(false);
        try
        {
            await tls.WriteAsync(login, cancellationToken).ConfigureAwait(false);
            await tls.FlushAsync(cancellationToken).ConfigureAwait(false);
            return tls;
        }
        catch
        {
            await tls.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Opens a TLS connection to a host that presents a remembered key of the printer. Refuses any other host.
    /// </summary>
    public static async Task<SslStream> SecureAsync(
        Func<CancellationToken, Task<Stream>> connect, BambuCertificates certificates, CancellationToken cancellationToken)
    {
        await certificates.LoadAsync(cancellationToken).ConfigureAwait(false);
        var untrusted = false;
        var tls = new SslStream(await connect(cancellationToken).ConfigureAwait(false));
        try
        {
            await tls.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = string.Empty,

                    // As with MQTT, Bambu's own CA issues the certificate, so trust comes from the remembered key.
                    RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    {
                        untrusted = !certificates.IsRemembered(BambuCertificates.KeyOf(certificate));
                        return !untrusted;
                    },
                },
                cancellationToken).ConfigureAwait(false);
            return tls;
        }
        catch (Exception ex)
        {
            await tls.DisposeAsync().ConfigureAwait(false);
            if (untrusted && ex is AuthenticationException)
            {
                throw new CameraUnavailableException("The printer's camera shows a certificate OctaGrid does not know, so it did not sign in.");
            }

            throw;
        }
    }

    private static async Task<byte[]> ReadFrameAsync(Stream camera, CancellationToken cancellationToken)
    {
        var header = new byte[FrameHeaderBytes];
        await camera.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);

        // The size is read from three bytes, as in the Home Assistant integration. The meaning of the fourth is
        // unknown.
        var size = header[0] | (header[1] << 8) | (header[2] << 16);
        if (size is 0 or > CameraFrameRules.MaxBytes)
        {
            throw new CameraUnavailableException("The printer's camera sent something that is not a picture.");
        }

        var frame = new byte[size];
        await camera.ReadExactlyAsync(frame, cancellationToken).ConfigureAwait(false);
        return frame;
    }

    /// <summary>Runs one step of a camera connection and converts its failure into a user-facing error.</summary>
    public static async Task<T> GuardAsync<T>(Func<Task<T>> step, CancellationToken cancellationToken)
    {
        try
        {
            return await step().ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw ex switch
            {
                OperationCanceledException => new CameraUnavailableException("The printer's camera did not answer in time."),
                EndOfStreamException => new CameraUnavailableException("The printer closed the camera connection."),
                IOException or SocketException or AuthenticationException => new CameraUnavailableException("The connection to the printer's camera failed."),
                _ => ex,
            };
        }
    }
}
