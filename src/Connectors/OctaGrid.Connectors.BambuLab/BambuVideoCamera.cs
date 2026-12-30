using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using CameraUnavailableException = OctaGrid.Extensions.Models.Exceptions.CameraUnavailableException;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Reads the camera of an X1, X2D, P2S, P3C, H2 or H3C, which streams H.264 video over RTSP inside TLS on a dedicated
/// port. The video is returned as JPEG pictures, like that of every other camera.
/// </summary>
internal static class BambuVideoCamera
{
    public const int Port = 322;

    /// <summary>
    /// The minimum interval between two pictures. The printer sends more, but each one costs the conversion of a full
    /// HD picture.
    /// </summary>
    internal static readonly TimeSpan PictureInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>The delay before reconnecting after a session that delivered pictures.</summary>
    internal static readonly TimeSpan ReconnectDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>Whether this system has a supported video decoder.</summary>
    // shortcut: only the Windows decoder is supported, add another IVideoDecoder when the agent runs on Linux.
    public static bool IsSupported => OperatingSystem.IsWindows();

    public static IVideoDecoder CreateDecoder() =>
        OperatingSystem.IsWindows()
            ? new WindowsVideoDecoder()
            : throw new CameraUnavailableException("This system cannot decode the printer's video.");

    /// <param name="host">The printer's address, used in the RTSP requests.</param>
    /// <param name="connect">Opens the connection to the printer's camera port, before TLS.</param>
    /// <param name="certificates">The remembered keys of the printer. Nothing is sent to a host that presents another key.</param>
    /// <param name="accessCode">The printer's access code. Only a digest of it is sent.</param>
    /// <param name="createDecoder">Creates the decoder of one session.</param>
    /// <param name="time">The clock for the stall timeout and the picture interval.</param>
    /// <param name="logger">Receives the reason a session ended.</param>
    /// <param name="cancellationToken">Ends the stream.</param>
    public static async IAsyncEnumerable<byte[]> StreamAsync(
        string host,
        Func<CancellationToken, Task<Stream>> connect,
        BambuCertificates certificates,
        string accessCode,
        Func<IVideoDecoder> createDecoder,
        TimeProvider time,
        ILogger logger,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var isFirst = true; ; isFirst = false)
        {
            if (!isFirst)
            {
                await Task.Delay(ReconnectDelay, time, cancellationToken).ConfigureAwait(false);
            }

            var hasShown = false;
            var last = 0L;
            using var decoder = createDecoder();

            // Restarted by each picture, not by each packet, so that video that never yields a picture also times out.
            using var stall = new CancellationTokenSource(BambuCamera.Stall, time);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stall.Token);
            await using var video = await BambuCamera.GuardAsync(
                async () => await RtspVideo.OpenAsync(
                    await BambuCamera.SecureAsync(connect, certificates, either.Token).ConfigureAwait(false),
                    host, Port, accessCode, time, either.Token).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);
            while (true)
            {
                byte[] accessUnit;
                try
                {
                    accessUnit = await BambuCamera.GuardAsync(() => video.ReadAsync(either.Token), cancellationToken).ConfigureAwait(false);
                }
                catch (CameraUnavailableException ex) when (hasShown)
                {
                    // An X1 Carbon ends each session after about a minute. Reconnecting hides this from the user.
                    logger.LogDebug("The camera session ended and is started again: {Reason}", ex.Message);
                    break;
                }

                if (decoder.Decode(accessUnit, !hasShown || time.GetElapsedTime(last) >= PictureInterval) is { } picture)
                {
                    hasShown = true;
                    last = time.GetTimestamp();
                    stall.CancelAfter(BambuCamera.Stall);
                    yield return picture;
                }
            }
        }
    }
}
