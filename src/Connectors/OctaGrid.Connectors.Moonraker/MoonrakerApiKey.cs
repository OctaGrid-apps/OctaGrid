using System.Net.WebSockets;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Moonraker;

/// <summary>The API key of one printer. Moonraker's [authorization] can require it on every HTTP request and on the websocket upgrade.</summary>
internal sealed class MoonrakerApiKey
{
    /// <summary>Why a key that cannot be a header value is not used, and what to do instead. It does not quote the key.</summary>
    public const string Unusable = "The printer's API key has characters that cannot be sent, such as a line break. Copy the key from Moonraker again.";

    private const string Header = "X-Api-Key";
    private readonly string _value;

    private MoonrakerApiKey(string value)
    {
        _value = value;
    }

    /// <summary>The key in the printer's settings, or null when it has none.</summary>
    public static MoonrakerApiKey? Of(PrinterProfile profile)
    {
        var value = profile.Get("apiKey")?.Trim();
        return string.IsNullOrEmpty(value) ? null : new MoonrakerApiKey(value);
    }

    /// <summary>Whether the key is printable ASCII. A line break in it would add headers of its own to an HTTP request.</summary>
    public bool IsUsable => _value.All(c => c is >= ' ' and <= '~');

    /// <exception cref="ValidationException">The key cannot be sent.</exception>
    public void AddTo(HttpRequestMessage request)
    {
        RequireUsable();
        request.Headers.TryAddWithoutValidation(Header, _value);
    }

    /// <exception cref="ValidationException">The key cannot be sent.</exception>
    public void AddTo(ClientWebSocketOptions options)
    {
        RequireUsable();
        options.SetRequestHeader(Header, _value);
    }

    private void RequireUsable()
    {
        if (!IsUsable)
        {
            throw new ValidationException("apiKey", Unusable);
        }
    }
}
