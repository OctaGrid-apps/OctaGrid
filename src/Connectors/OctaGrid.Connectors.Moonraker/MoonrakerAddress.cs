using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace OctaGrid.Connectors.Moonraker;

/// <summary>Where one Moonraker server is reached: its websocket and the base of its HTTP API.</summary>
/// <param name="WebSocket">The JSON-RPC websocket, <c>ws://host[:port][/path]/websocket</c> or <c>wss://</c>.</param>
/// <param name="Http">The HTTP API base, <c>http://host[:port][/path]/</c> or <c>https://</c>, ending with a slash.</param>
internal sealed record MoonrakerAddress(Uri WebSocket, Uri Http)
{
    /// <summary>Why an address that names no Moonraker server is not used, and what to enter instead.</summary>
    public const string Unusable = "The printer address cannot be used. Enter its host name or IP address and port, for example 192.168.1.20:7125 or https://printer.example.com.";

    /// <summary>Why a redirect is not followed, and what to enter instead. It does not say where the redirect leads: the server chose that text.</summary>
    public const string Redirected = "The printer address redirects to another one, and OctaGrid does not follow redirects. Open the address in a browser to see where it leads, and enter that address only if you know it is your printer's.";

    private const string WebSocketSegment = "/websocket";

    /// <summary>Whether an HTTP answer sends the client to another address.</summary>
    public static bool IsRedirect(HttpStatusCode status) => (int)status is 300 or 301 or 302 or 303 or 307 or 308;

    /// <summary>
    /// Reads the address the user entered: a host with an optional port and path, or a URL with the scheme http, https,
    /// ws or wss. The path is where a proxy serves Moonraker; a last <c>/websocket</c> segment is the websocket itself
    /// and is left out of the base. https and wss reach the server over TLS. An address with a query or with a user
    /// name or password is refused.
    /// </summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out MoonrakerAddress? address)
    {
        address = null;
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        // Without a scheme, "printer.local:7125" would read as a URI whose scheme is the host name.
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            trimmed = $"http://{trimmed}";
        }

        // Credentials in the address would be dropped from the requests and written to the log as part of the address;
        // Moonraker takes its API key from its own setting.
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || uri.Query.Length > 0 || uri.UserInfo.Length > 0)
        {
            return false;
        }

        bool secure;
        switch (uri.Scheme)
        {
            case "http" or "ws":
                secure = false;
                break;
            case "https" or "wss":
                secure = true;
                break;
            default:
                return false;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith(WebSocketSegment, StringComparison.Ordinal))
        {
            path = path[..^WebSocketSegment.Length];
        }

        // The fragment is dropped: a browser address such as Mainsail's http://host/#/ names the same server. The
        // authority leaves out a default port, which is the same for ws and http (80) and for wss and https (443).
        address = new MoonrakerAddress(
            new Uri($"{(secure ? "wss" : "ws")}://{uri.Authority}{path}{WebSocketSegment}"),
            new Uri($"{(secure ? "https" : "http")}://{uri.Authority}{path}/"));
        return true;
    }
}
