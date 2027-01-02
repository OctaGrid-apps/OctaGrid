using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Net.Http.Headers;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>A request as <see cref="SlicerEndpoint"/> needs it.</summary>
internal sealed record SlicerRequest(string Method, string Path, string? Host, Stream Body)
{
    public string? ApiKey { get; init; }

    public string? Origin { get; init; }

    public string? ContentType { get; init; }

    /// <summary>Null when the client did not say.</summary>
    public long? ContentLength { get; init; }
}

internal sealed record SlicerResponse(int Status, string ContentType, byte[] Body);

/// <summary>
/// Answers slicers the way an OctoPrint server does, as far as their "OctoPrint" host type needs: the connection test
/// and the upload. Requests come from any program or web page on this computer, so nothing of one is trusted.
/// </summary>
internal sealed class SlicerEndpoint
{
    // The form around the file: boundaries, headers and a few short fields.
    private const int MaxFormOverhead = 64 * 1024;
    private const int MaxSections = 20;
    private const int MaxFieldBytes = 1024;
    private const int MaxBoundaryLength = 200;

    private const string Page =
        """
        <!DOCTYPE html>
        <html lang="en"><head><meta charset="utf-8"><title>OctaGrid</title></head>
        <body style="font-family:sans-serif;margin:3em"><h1>OctaGrid</h1>
        <p>Files you upload from the slicer wait in the Library of the OctaGrid app, where you choose what happens with them.</p>
        </body></html>
        """;

    private readonly byte[] _apiKey;
    private readonly int _port;
    private readonly SlicerInbox _inbox;
    private readonly ILogger _logger;

    /// <param name="port">The port it listens on. Requests for another host or port are refused.</param>
    public SlicerEndpoint(SlicerInbox inbox, int port, string apiKey, ILogger? logger = null)
    {
        _inbox = inbox;
        _port = port;
        _apiKey = Encoding.UTF8.GetBytes(apiKey);
        _logger = logger ?? NullLogger.Instance;
    }

    public async Task<SlicerResponse> HandleAsync(SlicerRequest request, CancellationToken cancellationToken)
    {
        // A web page can point a name of its own at 127.0.0.1; its requests then carry that name.
        if (!string.Equals(request.Host, $"127.0.0.1:{_port}", StringComparison.Ordinal)
            && !string.Equals(request.Host, $"localhost:{_port}", StringComparison.OrdinalIgnoreCase))
        {
            return Error(400, "Use the address shown in Settings in OctaGrid.");
        }

        if (request is { Method: "GET", Path: "/" })
        {
            return new SlicerResponse(200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(Page));
        }

        // Slicers send no Origin; browsers do when a page of another site makes the request.
        if (request.Origin is not null)
        {
            return Error(403, "Requests from web pages are not accepted.");
        }

        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(request.ApiKey ?? string.Empty), _apiKey))
        {
            return Error(403, "The API key is not valid. Copy it from Settings in OctaGrid.");
        }

        return request switch
        {
            { Method: "GET", Path: "/api/version" } => Json(200, new { api = "0.1", server = "1.0.0", text = "OctoPrint (OctaGrid)" }),
            { Method: "POST", Path: "/api/files/local" } => await UploadAsync(request, cancellationToken),
            _ => Error(404, "Not found."),
        };
    }

    private async Task<SlicerResponse> UploadAsync(SlicerRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > SlicerInbox.MaxFileBytes + MaxFormOverhead)
        {
            return Error(413, "The file is too large. OctaGrid takes files of up to 1 GB.");
        }

        try
        {
            return await ReceiveAsync(request, cancellationToken);
        }
        catch (ValidationException ex)
        {
            return Error(400, ex.Message);
        }
        catch (InvalidDataException ex)
        {
            _logger.LogWarning(ex, "A slicer upload was not a valid form");
            return Error(400, "The upload is not valid.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not store a slicer upload");
            return Error(507, "OctaGrid could not store the file. Check the free disk space.");
        }
    }

    private async Task<SlicerResponse> ReceiveAsync(SlicerRequest request, CancellationToken cancellationToken)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType)
            || !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value is not { Length: > 0 and <= MaxBoundaryLength } boundary)
        {
            return Error(415, "Send the file as multipart/form-data.");
        }

        // The fields can come before or after the file, so the file is stored first and accepted at the end.
        using var upload = _inbox.Begin(request.ContentLength ?? SlicerInbox.MaxFileBytes);
        string? name = null;
        var print = false;
        var sections = 0;
        var reader = new MultipartReader(boundary, request.Body);
        while (await reader.ReadNextSectionAsync(cancellationToken) is { } section)
        {
            if (++sections > MaxSections || !ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition))
            {
                throw new InvalidDataException("The form has too many parts or a part without a name.");
            }

            var field = HeaderUtilities.RemoveQuotes(disposition.Name).Value;
            if (field == "file")
            {
                if (name is not null)
                {
                    throw new ValidationException("file", "Send one file at a time.");
                }

                var fileName = disposition.FileNameStar.HasValue ? disposition.FileNameStar : HeaderUtilities.UnescapeAsQuotedString(disposition.FileName);
                name = SlicerInbox.CheckName(fileName.Value);
                await upload.WriteAsync(section.Body, cancellationToken);
            }
            else if (field == "print")
            {
                print = string.Equals(await ReadFieldAsync(section.Body, cancellationToken), "true", StringComparison.OrdinalIgnoreCase);
            }
        }

        if (name is null)
        {
            throw new ValidationException("file", "The upload has no file.");
        }

        var file = await upload.AcceptAsync(name, print, cancellationToken);
        return Json(201, new { files = new { local = new { name = file.Name, path = file.Name, origin = "local" } }, done = true });
    }

    private static async Task<string> ReadFieldAsync(Stream body, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxFieldBytes];
        var read = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        return Encoding.UTF8.GetString(buffer, 0, read).Trim();
    }

    private static SlicerResponse Error(int status, string message) => Json(status, new { error = message });

    private static SlicerResponse Json(int status, object body) =>
        new(status, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(body));
}
