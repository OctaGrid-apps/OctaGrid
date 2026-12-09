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
/// <param name="uploads">Sends uploads; by default the shared client with the upload timeout.</param>
internal sealed class MoonrakerFileClient(Uri baseAddress, ILogger<MoonrakerFileClient>? logger = null, HttpClient? uploads = null)
{
    // Shared across every call this instance makes (and safe to share across printers too, since
    // HttpClient is designed for concurrent reuse) — never `new HttpClient()` per request.
    private static readonly HttpClient Http = new();

    // HttpClient's default of 100 seconds can be too short for a large G-code file on a slow link. The timeout still
    // ends an upload whose connection stalls, which would otherwise keep the user waiting with no end.
    private static readonly HttpClient UploadHttp = new() { Timeout = TimeSpan.FromMinutes(30) };

    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(10);
    private readonly ILogger<MoonrakerFileClient> _logger = logger ?? NullLogger<MoonrakerFileClient>.Instance;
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

        try
        {
            using var response = await Http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("Thumbnail download returned HTTP {StatusCode} for '{FileName}' on {Host}", (int)response.StatusCode, fileName, baseAddress.Authority);
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "image/png";
            return new PrintThumbnail(contentType, bytes);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogDebug(ex, "Failed to download thumbnail for '{FileName}' from {Host}", fileName, baseAddress.Authority);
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

            using var response = await _uploads.PostAsync(url, multipartContent, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Moonraker host {Host} refused file '{FileName}' with HTTP {StatusCode}", baseAddress.Authority, fileName, (int)response.StatusCode);
                throw new StorageUnavailableException($"The printer did not accept \"{fileName}\" (HTTP {(int)response.StatusCode}).");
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
