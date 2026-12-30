using System.Text.Json;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Moonraker;

/// <summary>A webcam from Moonraker's list that OctaGrid can show.</summary>
/// <param name="Camera">The orientation of its pictures.</param>
/// <param name="Url">The address of its pictures.</param>
/// <param name="IsSnapshot">Whether the address returns one picture per request instead of a stream.</param>
internal sealed record MoonrakerWebcam(PrinterCamera Camera, Uri Url, bool IsSnapshot)
{
    // Moonraker's own HTTP and HTTPS ports. Webcams are served by the web server in front of it.
    private static readonly int[] MoonrakerPorts = [7125, 7130];

    /// <summary>
    /// Returns the first enabled webcam whose pictures OctaGrid can read, or null. A webcam with another kind of
    /// stream, such as WebRTC, is shown through its snapshots when it has them.
    /// </summary>
    /// <param name="list">The answer to <c>server.webcams.list</c>.</param>
    /// <param name="moonraker">The base address of Moonraker's HTTP API, which relative addresses are resolved against.</param>
    public static MoonrakerWebcam? FirstShowable(JsonElement list, Uri moonraker)
    {
        if (list.ValueKind != JsonValueKind.Object
            || !list.TryGetProperty("webcams", out var webcams) || webcams.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var webcam in webcams.EnumerateArray())
        {
            if (webcam.ValueKind != JsonValueKind.Object
                || (webcam.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.False))
            {
                continue;
            }

            var stream = IsMjpeg(webcam) ? UrlOf(webcam, "stream_url", moonraker) : null;
            if ((stream ?? UrlOf(webcam, "snapshot_url", moonraker)) is { } url)
            {
                return new MoonrakerWebcam(OrientationOf(webcam), url, IsSnapshot: stream is null);
            }
        }

        return null;
    }

    private static bool IsMjpeg(JsonElement webcam) =>
        webcam.TryGetString("service", out var service) && service is "mjpegstreamer" or "mjpegstreamer-adaptive" or "uv4l-mjpeg";

    private static PrinterCamera OrientationOf(JsonElement webcam) => new()
    {
        FlipHorizontal = IsTrue(webcam, "flip_horizontal"),
        FlipVertical = IsTrue(webcam, "flip_vertical"),
        Rotation = webcam.TryGetDouble("rotation", out var rotation) && rotation is 90 or 180 or 270 ? (int)rotation : 0,
    };

    private static bool IsTrue(JsonElement webcam, string name) =>
        webcam.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static Uri? UrlOf(JsonElement webcam, string name, Uri moonraker)
    {
        if (!webcam.TryGetString(name, out var text) || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var port = MoonrakerPorts.Contains(moonraker.Port) ? -1 : moonraker.Port;
        var web = new UriBuilder(moonraker) { Port = port }.Uri;
        return Uri.TryCreate(web, text.Trim(), out var url) && url.Scheme is "http" or "https" ? url : null;
    }
}
