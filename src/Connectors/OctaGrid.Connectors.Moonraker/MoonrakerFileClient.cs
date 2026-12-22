using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using StreamJsonRpc;

namespace OctaGrid.Connectors.Moonraker;

/// <summary>
/// Outbound file-metadata and thumbnail-download calls for one Moonraker host. Kept separate from
/// MoonrakerClient (connection lifecycle) and MoonrakerListener (inbound notifications) so neither
/// grows to also own HTTP and file-path logic. Knows nothing about PrinterTelemetry — it only
/// parses Moonraker's response and returns plain values; the caller decides what to do with them.
/// </summary>
/// <param name="baseAddress">The base of the Moonraker HTTP API, ending with a slash (<see cref="MoonrakerAddress.Http"/>).</param>
/// <param name="logger">Optional logger.</param>
/// <param name="apiKey">The printer's API key, sent with every request.</param>
/// <param name="uploads">Sends uploads; by default the shared client with the upload timeout.</param>
/// <param name="downloads">Fetches downloads and thumbnails; by default the shared client.</param>
/// <param name="downloadStall">
/// How long a download may receive nothing before it fails, and how long a whole thumbnail may take; by default
/// <see cref="DefaultDownloadStall"/>.
/// </param>
internal sealed class MoonrakerFileClient(
    Uri baseAddress,
    ILogger<MoonrakerFileClient>? logger = null,
    MoonrakerApiKey? apiKey = null,
    HttpClient? uploads = null,
    HttpClient? downloads = null,
    TimeSpan? downloadStall = null)
{
    /// <summary>How long a download may receive nothing before it fails.</summary>
    public static readonly TimeSpan DefaultDownloadStall = TimeSpan.FromMinutes(1);

    /// <summary>The most bytes of a thumbnail that is kept.</summary>
    public const int MaxThumbnailBytes = 10 * 1024 * 1024;

    // Shared across every call this instance makes (and safe to share across printers too, since
    // HttpClient is designed for concurrent reuse) — never `new HttpClient()` per request. An API key belongs to one
    // printer, so it goes on the request and never into the default headers.
    // A redirect is not followed: it would take the request, and the key with it, to whatever server the printer names.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false });

    // HttpClient's default of 100 seconds can be too short for a large G-code file on a slow link. The timeout still
    // ends an upload whose connection stalls, which would otherwise keep the user waiting with no end.
    private static readonly TimeSpan UploadTimeout = TimeSpan.FromMinutes(30);
    private static readonly HttpClient UploadHttp = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = UploadTimeout };

    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(10);
    private readonly ILogger<MoonrakerFileClient> _logger = logger ?? NullLogger<MoonrakerFileClient>.Instance;
    private readonly HttpClient _downloads = downloads ?? Http;
    private readonly TimeSpan _downloadStall = downloadStall ?? DefaultDownloadStall;
    private readonly HttpClient _uploads = uploads ?? UploadHttp;

    public readonly record struct FileMetadataResult(
        string FileName,
        long FileSize,
        string? MaterialType,
        double? NozzleDiameter,
        double? EstimatedTimeSeconds,
        string? ThumbnailFilePath,
        LayerMetadata Layers = default,
        double? FilamentWeightGrams = null,
        double? FilamentLengthMm = null);

    public static async Task<FileMetadataResult> GetFileMetadataAsync(
        JsonRpc rpc,
        string fileName,
        CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        var call = rpc.InvokeWithParameterObjectAsync<JsonElement>(
            "server.files.metadata", new { filename = fileName }, CancellationToken.None);

        JsonElement metadata;
        try
        {
            metadata = await call.WaitAsync(MetadataTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _ = call.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            logger?.LogWarning("Timed out querying Moonraker metadata for file '{FileName}'", fileName);
            return default;
        }
        catch (Exception ex) when (ex is ConnectionLostException or ObjectDisposedException or RemoteRpcException)
        {
            logger?.LogDebug(ex, "Failed to query Moonraker metadata for file '{FileName}'", fileName);
            return default;
        }

        double? estimatedTime = metadata.TryGetProperty("estimated_time", out var est) && est.ValueKind == JsonValueKind.Number
            ? est.GetDouble()
            : null;

        var size = metadata.TryGetProperty("size", out var fileSize) && fileSize.ValueKind == JsonValueKind.Number
            ? fileSize.GetInt64()
            : 0;

        var materialType = metadata.TryGetProperty("filament_type", out var filament) && filament.ValueKind == JsonValueKind.String
            ? filament.GetString()
            : null;

        double? nozzle_diameter = metadata.TryGetProperty("nozzle_diameter", out var nozzle) && nozzle.ValueKind == JsonValueKind.Number
            ? nozzle.GetDouble()
            : null;

        var thumbnailPath = GetBestThumbnailPath(metadata);
        var layers = new LayerMetadata(
            metadata.TryGetDouble("layer_count", out var layerCount) ? (int)layerCount : null,
            metadata.TryGetDouble("layer_height", out var layerHeight) ? layerHeight : null,
            metadata.TryGetDouble("first_layer_height", out var firstLayerHeight) ? firstLayerHeight : null,
            metadata.TryGetDouble("object_height", out var objectHeight) ? objectHeight : null);
        double? filamentWeight = metadata.TryGetDouble("filament_weight_total", out var weight) ? weight : null;
        double? filamentLength = metadata.TryGetDouble("filament_total", out var length) ? length : null;
        return new FileMetadataResult(fileName, size, materialType, nozzle_diameter, estimatedTime, thumbnailPath, layers, filamentWeight, filamentLength);
    }

    public async Task<PrintThumbnail?> DownloadBestThumbnailAsync(string fileName, string thumbnailPath, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(fileName)?.Replace('\\', '/') ?? "";
        var fullPath = string.IsNullOrEmpty(directory) ? thumbnailPath : $"{directory}/{thumbnailPath}";

        var segments = fullPath.Split('/').Select(Uri.EscapeDataString);
        var url = $"{baseAddress.AbsoluteUri}server/files/gcodes/{string.Join('/', segments)}";

        // HttpClient's timeout ends with the response headers when the body is not buffered with them.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_downloadStall);
        try
        {
            using var request = CreateRequest(HttpMethod.Get, url);
            using var response = await _downloads.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("Thumbnail download returned HTTP {StatusCode} for '{FileName}' on {Host}", (int)response.StatusCode, fileName, baseAddress.Authority);
                return null;
            }

            // Fails with HttpRequestException over the limit, before the body is read when its declared length is.
            await response.Content.LoadIntoBufferAsync(MaxThumbnailBytes, timeout.Token).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "image/png";
            return new PrintThumbnail(contentType, bytes);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogDebug(ex, "Failed to download thumbnail for '{FileName}' from {Host}", fileName, baseAddress.Authority);
            return null;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Downloading the thumbnail for '{FileName}' from {Host} timed out", fileName, baseAddress.Authority);
            return null;
        }
    }

    /// <summary>Sends a file to the printer's gcodes folder.</summary>
    /// <exception cref="StorageUnavailableException">The printer could not be reached, refused the file or took too long.</exception>
    public async Task UploadFileAsync(Stream stream, string fileName, CancellationToken cancellationToken)
    {
        var url = $"{baseAddress.AbsoluteUri}server/files/upload";
        _logger.LogInformation("Uploading file '{FileName}' to Moonraker host {Host}", fileName, baseAddress.Authority);

        try
        {
            using var multipartContent = new MultipartFormDataContent();

            using var streamContent = new StreamContent(stream);

            streamContent.Headers.ContentType = new MediaTypeHeaderValue(MediaTypeNames.Application.Octet);
            multipartContent.Add(streamContent, "file", fileName);

            using var request = CreateRequest(HttpMethod.Post, url);
            request.Content = multipartContent;
            using var response = await _uploads.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Moonraker host {Host} refused file '{FileName}' with HTTP {StatusCode}", baseAddress.Authority, fileName, (int)response.StatusCode);
                throw new StorageUnavailableException(MoonrakerAddress.IsRedirect(response.StatusCode)
                    ? $"\"{fileName}\" could not be uploaded. {MoonrakerAddress.Redirected}"
                    : $"The printer did not accept \"{fileName}\" (HTTP {(int)response.StatusCode}).");
            }

            _logger.LogInformation("Uploaded file '{FileName}' to Moonraker host {Host} successfully", fileName, baseAddress.Authority);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Failed to upload file '{FileName}' to Moonraker host {Host}", fileName, baseAddress.Authority);
            throw new StorageUnavailableException(
                $"\"{fileName}\" could not be uploaded because the printer could not be reached. Check that it is on and connected, then try again.");
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient reports its own timeout as a cancellation; left as one, the failure would pass for a cancel.
            _logger.LogError(ex, "Uploading file '{FileName}' to Moonraker host {Host} timed out", fileName, baseAddress.Authority);
            throw new StorageUnavailableException($"Uploading \"{fileName}\" to the printer took too long. Try again.");
        }
    }

    /// <param name="fileName">The file's path in the gcodes folder, as the file list names it.</param>
    /// <exception cref="ValidationException">The name is not a path inside the gcodes folder.</exception>
    /// <exception cref="NotFoundException">The printer has no such file.</exception>
    /// <exception cref="StorageUnavailableException">The printer could not be reached, refused, or took too long.</exception>
    public async Task DownloadFileAsync(string fileName, Stream destination, CancellationToken cancellationToken)
    {
        var url = $"{baseAddress.AbsoluteUri}server/files/gcodes/{EscapedPath(fileName)}";

        // HttpClient's timeout ends with the response headers; the body is read under this one, which every piece that
        // arrives starts again, so a large file may take as long as it needs while a stalled one still ends.
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stall.CancelAfter(_downloadStall);
        try
        {
            using var request = CreateRequest(HttpMethod.Get, url);
            using var response = await _downloads.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                throw new NotFoundException($"\"{fileName}\" is not on the printer.");
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Moonraker host {Host} refused to send file '{FileName}' with HTTP {StatusCode}", baseAddress.Authority, fileName, (int)response.StatusCode);
                throw new StorageUnavailableException(MoonrakerAddress.IsRedirect(response.StatusCode)
                    ? $"\"{fileName}\" could not be downloaded. {MoonrakerAddress.Redirected}"
                    : $"The printer did not send \"{fileName}\" (HTTP {(int)response.StatusCode}).");
            }

            await using var content = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            var buffer = new byte[81920];
            int read;
            while ((read = await ReadFromPrinterAsync(content, buffer, stall, fileName).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (HttpRequestException ex)
        {
            throw Unreachable(ex, fileName);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient reports its own timeout as a cancellation, and so does the stall; left as one, the failure
            // would pass for a cancel.
            _logger.LogWarning(ex, "Downloading file '{FileName}' from Moonraker host {Host} timed out", fileName, baseAddress.Authority);
            throw new StorageUnavailableException($"Downloading \"{fileName}\" from the printer took too long. Try again.");
        }
    }

    // A connection that breaks while the body arrives fails as an IOException, not an HttpRequestException. Only the
    // read is mapped: a write that fails is the agent's disk, not the printer.
    private async Task<int> ReadFromPrinterAsync(Stream content, byte[] buffer, CancellationTokenSource stall, string fileName)
    {
        try
        {
            var read = await content.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
            stall.CancelAfter(_downloadStall);
            return read;
        }
        catch (IOException ex)
        {
            throw Unreachable(ex, fileName);
        }
    }

    private StorageUnavailableException Unreachable(Exception ex, string fileName)
    {
        _logger.LogWarning(ex, "Failed to download file '{FileName}' from Moonraker host {Host}", fileName, baseAddress.Authority);
        return new StorageUnavailableException(
            $"\"{fileName}\" could not be downloaded because the printer could not be reached. Check that it is on and connected, then try again.");
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        apiKey?.AddTo(request);
        return request;
    }

    private static string EscapedPath(string fileName)
    {
        var segments = (fileName ?? string.Empty).Split('/');
        if (segments.Any(s => s.Length == 0 || s is "." or ".." || s.Contains('\\') || s.Any(char.IsControl)))
        {
            throw new ValidationException("fileName", "Only files in the printer's gcodes folder can be downloaded.");
        }

        return string.Join('/', segments.Select(Uri.EscapeDataString));
    }

    private static string? GetBestThumbnailPath(JsonElement metadata)
    {
        if (!metadata.TryGetProperty("thumbnails", out var thumbnails) || thumbnails.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        JsonElement? best = null;
        var bestArea = -1L;
        foreach (var thumb in thumbnails.EnumerateArray())
        {
            if (!thumb.TryGetProperty("width", out var w) || !thumb.TryGetProperty("height", out var h))
            {
                continue;
            }

            var area = (long)w.GetInt32() * h.GetInt32();
            if (area > bestArea)
            {
                bestArea = area;
                best = thumb;
            }
        }

        if (best is not { } chosen || !chosen.TryGetProperty("relative_path", out var relativeProp))
        {
            return null;
        }

        return relativeProp.GetString();
    }
}
