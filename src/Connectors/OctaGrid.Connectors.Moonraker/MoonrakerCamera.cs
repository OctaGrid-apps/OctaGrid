using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Moonraker;

/// <summary>
/// Reads the pictures of a webcam over HTTP. The webcam's address comes from the printer and may be another host, so the
/// printer's API key is never sent there and redirects are not followed.
/// </summary>
internal sealed class MoonrakerCamera
{
    /// <summary>How long the webcam may take to answer, and to send each picture.</summary>
    internal static readonly TimeSpan Stall = TimeSpan.FromSeconds(15);

    internal static readonly TimeSpan SnapshotInterval = TimeSpan.FromSeconds(1);

    private static readonly HttpClient Http = CreateClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

    private readonly HttpClient _http;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;

    public MoonrakerCamera(ILogger logger, TimeProvider time, HttpMessageHandler? handler = null)
    {
        _logger = logger;
        _time = time;
        _http = handler is null ? Http : CreateClient(handler);
    }

    public IAsyncEnumerable<byte[]> StreamAsync(MoonrakerWebcam webcam, CancellationToken cancellationToken) =>
        webcam.IsSnapshot ? PollAsync(webcam.Url, cancellationToken) : ReadStreamAsync(webcam.Url, cancellationToken);

    // The limit holds for a snapshot, which is read whole. A stream is bounded picture by picture.
    private static HttpClient CreateClient(HttpMessageHandler handler) =>
        new(handler) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = CameraFrameRules.MaxBytes };

    private async IAsyncEnumerable<byte[]> PollAsync(Uri url, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (true)
        {
            yield return await GuardAsync(url, async token =>
            {
                using var response = await _http.GetAsync(url, token).ConfigureAwait(false);
                ThrowIfFailed(response);
                return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
            await Task.Delay(SnapshotInterval, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    private async IAsyncEnumerable<byte[]> ReadStreamAsync(Uri url, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var response = await GuardAsync(
            url, token => _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token), cancellationToken).ConfigureAwait(false);
        ThrowIfFailed(response);
        if (response.Content.Headers.ContentType?.MediaType?.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) != true)
        {
            throw new CameraUnavailableException("The camera does not send a video stream OctaGrid can show.");
        }

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var reader = new MjpegReader(body);
        while (await GuardAsync(url, reader.ReadAsync, cancellationToken).ConfigureAwait(false) is { } picture)
        {
            yield return picture;
        }
    }

    private static void ThrowIfFailed(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new CameraUnavailableException(response.StatusCode switch
            {
                var status when MoonrakerAddress.IsRedirect(status) => "The camera's address redirects to another one, which OctaGrid does not follow.",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The camera needs a password, which OctaGrid does not support.",
                var status => $"The camera answered with an error ({(int)status}).",
            });
        }
    }

    private async Task<T> GuardAsync<T>(Uri url, Func<CancellationToken, Task<T>> step, CancellationToken cancellationToken)
    {
        using var stall = new CancellationTokenSource(Stall, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stall.Token);
        try
        {
            return await step(either.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException
            && !cancellationToken.IsCancellationRequested)
        {
            // Only the host: the address itself can hold a password or token.
            _logger.LogDebug(ex, "Reading the webcam at {Host} failed", url.Host);
            throw new CameraUnavailableException(ex switch
            {
                OperationCanceledException => "The camera did not answer in time.",
                HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded } => MjpegReader.TooLarge,
                _ => "The camera cannot be reached.",
            });
        }
    }
}
