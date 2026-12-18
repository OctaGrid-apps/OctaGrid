using System.Net;
using System.Text;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>What a Bambu printer says about itself in the announcement it broadcasts on the LAN.</summary>
/// <param name="Serial">The printer's serial number, which its MQTT topics and TLS certificate also carry.</param>
/// <param name="Address">The IP address the printer has now.</param>
/// <param name="Model">The printer's model code, such as <c>N7</c> or <c>O1D</c>.</param>
/// <param name="Name">The name the user gave the printer.</param>
/// <param name="MaxAge">How long the announcement holds unless repeated.</param>
internal sealed record BambuAnnouncement(string Serial, IPAddress Address, string? Model, string? Name, TimeSpan MaxAge);

/// <summary>
/// Reads the SSDP <c>NOTIFY</c> messages Bambu printers broadcast to UDP port <see cref="Port"/> every few seconds.
/// Anyone on the network can send one, so every field is bounded and an announcement only counts for the address it
/// came from.
/// </summary>
internal static class BambuSsdp
{
    public const int Port = 2021;

    // Recorded announcements are about 450 bytes.
    public const int MaxMessageBytes = 2048;

    private const int MaxFieldLength = 64;
    private const string DeviceType = "urn:bambulab-com:device:3dprinter:1";
    private static readonly TimeSpan DefaultMaxAge = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaxMaxAge = TimeSpan.FromHours(2);

    /// <summary>
    /// Reads one datagram. False unless it is a Bambu printer's "alive" announcement whose address is
    /// <paramref name="sender"/>.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> datagram, IPAddress sender, out BambuAnnouncement announcement)
    {
        announcement = null!;
        if (datagram.IsEmpty || datagram.Length > MaxMessageBytes)
        {
            return false;
        }

        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(datagram);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        var lines = text.Split('\n');
        if (!lines[0].TrimEnd('\r').Equals("NOTIFY * HTTP/1.1", StringComparison.Ordinal))
        {
            return false;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0)
            {
                headers.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim());
            }
        }

        if (headers.GetValueOrDefault("NT") != DeviceType
            || headers.GetValueOrDefault("NTS") != "ssdp:alive"
            || headers.GetValueOrDefault("USN") is not { } serial || !IsSerial(serial)
            || headers.GetValueOrDefault("Location") is not { } location || !IPAddress.TryParse(location, out var address))
        {
            return false;
        }

        // A message that names another host than the one that sent it could move a printer to any address.
        if (!address.Equals(Unmapped(sender)))
        {
            return false;
        }

        announcement = new BambuAnnouncement(
            serial,
            address,
            Bounded(headers.GetValueOrDefault("DevModel.bambu.com")),
            Bounded(headers.GetValueOrDefault("DevName.bambu.com")),
            MaxAge(headers.GetValueOrDefault("Cache-Control")));
        return true;
    }

    private static IPAddress Unmapped(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static bool IsSerial(string value) =>
        value.Length is > 0 and <= MaxFieldLength && value.All(char.IsAsciiLetterOrDigit);

    private static string? Bounded(string? value) =>
        string.IsNullOrEmpty(value) || value.Length > MaxFieldLength || value.Any(char.IsControl) ? null : value;

    private static TimeSpan MaxAge(string? cacheControl)
    {
        const string prefix = "max-age=";
        if (cacheControl is not null
            && cacheControl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(cacheControl.AsSpan(prefix.Length), out var seconds) && seconds > 0)
        {
            var maxAge = TimeSpan.FromSeconds(seconds);
            return maxAge < MaxMaxAge ? maxAge : MaxMaxAge;
        }

        return DefaultMaxAge;
    }
}
