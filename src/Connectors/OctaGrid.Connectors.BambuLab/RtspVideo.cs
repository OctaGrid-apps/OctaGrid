using System.Buffers.Binary;
using System.Globalization;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using CameraUnavailableException = OctaGrid.Extensions.Models.Exceptions.CameraUnavailableException;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// One RTSP session (RFC 2326) that plays the H.264 video of a printer's camera, with the video sent over the same
/// connection. Signs in with a digest only, so the access code itself is never sent.
/// </summary>
internal sealed class RtspVideo : IAsyncDisposable
{
    private const string Username = "bblp";
    private const int MaxEarlyPictures = 60;
    private const int MaxLineBytes = 4096;
    private const int MaxHeaders = 64;
    private const int MaxBodyBytes = 64 * 1024;

    // RTSP servers end a session that sends nothing for 60 seconds, unless they name another time.
    private static readonly TimeSpan DefaultSessionTimeout = TimeSpan.FromSeconds(60);

    private sealed record Response(int Status, IReadOnlyList<KeyValuePair<string, string>> Headers, string Body)
    {
        public string? Header(string name) => Headers.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
    }

    private readonly string _accessCode;
    private readonly SslStream _connection;
    private readonly H264Depacketizer _depacketizer = new();
    private readonly Queue<byte[]> _early = new();
    private readonly Stream _reader;
    private readonly TimeProvider _time;
    private readonly string _url;
    private Dictionary<string, string>? _challenge;
    private TimeSpan _keepAlive = DefaultSessionTimeout / 2;
    private long _lastRequest;
    private int _nonceCount;
    private int _sequence;
    private string? _session;

    private RtspVideo(SslStream connection, string host, int port, string accessCode, TimeProvider time)
    {
        _connection = connection;
        _reader = new BufferedStream(connection, 64 * 1024);
        _accessCode = accessCode;
        _time = time;
        _url = $"rtsps://{(host.Contains(':') ? $"[{host}]" : host)}:{port}/streaming/live/1";
    }

    /// <summary>Signs in and starts the video. Owns the connection from here on, also when it fails.</summary>
    public static async Task<RtspVideo> OpenAsync(
        SslStream connection, string host, int port, string accessCode, TimeProvider time, CancellationToken cancellationToken)
    {
        var video = new RtspVideo(connection, host, port, accessCode, time);
        try
        {
            await video.StartAsync(cancellationToken).ConfigureAwait(false);
            return video;
        }
        catch
        {
            await video.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    /// <summary>The next picture's data.</summary>
    public async Task<byte[]> ReadAsync(CancellationToken cancellationToken)
    {
        var first = new byte[1];
        while (true)
        {
            if (_early.TryDequeue(out var early))
            {
                return early;
            }

            if (_time.GetElapsedTime(_lastRequest) >= _keepAlive)
            {
                // Its answer arrives between the packets and is skipped below.
                await SendAsync("OPTIONS", _url, [], cancellationToken).ConfigureAwait(false);
            }

            await _reader.ReadExactlyAsync(first, cancellationToken).ConfigureAwait(false);
            if (first[0] != '$')
            {
                await ReadResponseAsync((char)first[0], cancellationToken).ConfigureAwait(false);
            }
            else if (await ReadPacketAsync(cancellationToken).ConfigureAwait(false) is { } picture)
            {
                return picture;
            }
        }
    }

    // Reads what follows the $ of a packet between the RTSP messages.
    private async Task<byte[]?> ReadPacketAsync(CancellationToken cancellationToken)
    {
        var header = new byte[3];
        await _reader.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var packet = new byte[BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(1))];
        await _reader.ReadExactlyAsync(packet, cancellationToken).ConfigureAwait(false);

        // Channel 0 is the video, as asked for in SETUP; 1 is its statistics.
        return header[0] == 0 ? _depacketizer.Add(packet) : null;
    }

    private async Task StartAsync(CancellationToken cancellationToken)
    {
        var description = await RequestAsync("DESCRIBE", _url, [("Accept", "application/sdp")], cancellationToken).ConfigureAwait(false);
        var (control, parameterSets) = ReadDescription(description.Body);
        foreach (var unit in parameterSets)
        {
            _depacketizer.AddParameterSet(unit);
        }

        var root = (description.Header("Content-Base") ?? _url).TrimEnd('/');
        var track = control.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase) ? control
            : control is "" or "*" ? root
            : $"{root}/{control}";
        var setup = await RequestAsync("SETUP", track, [("Transport", "RTP/AVP/TCP;unicast;interleaved=0-1")], cancellationToken).ConfigureAwait(false);
        var session = (setup.Header("Session") ?? string.Empty).Split(';', StringSplitOptions.TrimEntries);
        _session = session[0];
        if (session.Skip(1).FirstOrDefault(p => p.StartsWith("timeout=", StringComparison.OrdinalIgnoreCase)) is { } timeout
            && int.TryParse(timeout.AsSpan("timeout=".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            && seconds is > 1 and < 3600)
        {
            _keepAlive = TimeSpan.FromSeconds(seconds) / 2;
        }

        await RequestAsync("PLAY", root, [("Range", "npt=0.000-")], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The video track of a session description, and the parameter sets it names.</summary>
    internal static (string Control, IReadOnlyList<byte[]> ParameterSets) ReadDescription(string description)
    {
        var lines = description.Split('\n', StringSplitOptions.TrimEntries)
            .SkipWhile(l => !l.StartsWith("m=video", StringComparison.Ordinal)).ToList();
        var video = lines.Take(1).Concat(lines.Skip(1).TakeWhile(l => !l.StartsWith("m=", StringComparison.Ordinal))).ToList();
        if (!video.Any(l => l.StartsWith("a=rtpmap:", StringComparison.Ordinal) && l.Contains(" H264/", StringComparison.OrdinalIgnoreCase)))
        {
            throw new CameraUnavailableException("The printer's camera sends video in a format OctaGrid cannot show.");
        }

        var control = video.FirstOrDefault(l => l.StartsWith("a=control:", StringComparison.Ordinal))?["a=control:".Length..] ?? string.Empty;
        const string setsName = "sprop-parameter-sets=";
        var sets = video.Where(l => l.StartsWith("a=fmtp:", StringComparison.Ordinal))
            .SelectMany(l => l.Split([' ', ';'], StringSplitOptions.RemoveEmptyEntries))
            .FirstOrDefault(p => p.StartsWith(setsName, StringComparison.OrdinalIgnoreCase))?[setsName.Length..] ?? string.Empty;

        // The stream repeats them, so ones that cannot be read are left out.
        var units = new List<byte[]>();
        foreach (var set in sets.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var unit = new byte[set.Length];
            if (Convert.TryFromBase64String(set, unit, out var length) && length > 0)
            {
                units.Add(unit[..length]);
            }
        }

        return (control, units);
    }

    private async Task<Response> RequestAsync(
        string method, string url, (string Name, string Value)[] headers, CancellationToken cancellationToken)
    {
        await SendAsync(method, url, headers, cancellationToken).ConfigureAwait(false);
        var response = await ReadAnswerAsync(cancellationToken).ConfigureAwait(false);
        if (response.Status == 401)
        {
            var isFirst = _challenge is null;
            _challenge = response.Headers
                .Where(h => h.Key.Equals("WWW-Authenticate", StringComparison.OrdinalIgnoreCase))
                .Select(h => ReadChallenge(h.Value))
                .FirstOrDefault(c => c is not null);
            _nonceCount = 0;
            if (_challenge is null)
            {
                throw new CameraUnavailableException("The printer's camera asks for a sign-in OctaGrid does not support.");
            }

            // A server may also replace a challenge that has become old.
            if (isFirst || _challenge.GetValueOrDefault("stale") is "true" or "TRUE")
            {
                await SendAsync(method, url, headers, cancellationToken).ConfigureAwait(false);
                response = await ReadAnswerAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return response.Status switch
        {
            200 => response,
            401 or 403 => throw new CameraUnavailableException("The printer's camera refused the LAN access code."),
            _ => throw new CameraUnavailableException($"The printer's camera refused to show its video ({response.Status})."),
        };
    }

    private async Task SendAsync(string method, string url, (string Name, string Value)[] headers, CancellationToken cancellationToken)
    {
        var request = new StringBuilder();
        request.Append(CultureInfo.InvariantCulture, $"{method} {url} RTSP/1.0\r\nCSeq: {++_sequence}\r\nUser-Agent: OctaGrid\r\n");
        foreach (var (name, value) in headers)
        {
            request.Append(CultureInfo.InvariantCulture, $"{name}: {value}\r\n");
        }

        if (!string.IsNullOrEmpty(_session))
        {
            request.Append(CultureInfo.InvariantCulture, $"Session: {_session}\r\n");
        }

        if (_challenge is not null)
        {
            request.Append(CultureInfo.InvariantCulture, $"Authorization: {Authorize(_challenge, method, url, _accessCode, ++_nonceCount)}\r\n");
        }

        request.Append("\r\n");
        await _connection.WriteAsync(Encoding.UTF8.GetBytes(request.ToString()), cancellationToken).ConfigureAwait(false);
        await _connection.FlushAsync(cancellationToken).ConfigureAwait(false);
        _lastRequest = _time.GetTimestamp();
    }

    // The digest of RFC 2617. It prescribes MD5; the connection itself is protected by TLS.
    internal static string Authorize(IReadOnlyDictionary<string, string> challenge, string method, string url, string accessCode, int count)
    {
        var realm = challenge.GetValueOrDefault("realm", string.Empty);
        var nonce = challenge.GetValueOrDefault("nonce", string.Empty);
        var user = Hash($"{Username}:{realm}:{accessCode}");
        var request = Hash($"{method}:{url}");
        var header = $"Digest username=\"{Username}\", realm=\"{realm}\", nonce=\"{nonce}\", uri=\"{url}\"";
        if (challenge.TryGetValue("opaque", out var opaque))
        {
            header += $", opaque=\"{opaque}\"";
        }

        if (!challenge.GetValueOrDefault("qop", string.Empty).Split(',', StringSplitOptions.TrimEntries).Contains("auth"))
        {
            return $"{header}, response=\"{Hash($"{user}:{nonce}:{request}")}\"";
        }

        var clientNonce = RandomNumberGenerator.GetHexString(16, lowercase: true);
        var use = count.ToString("x8", CultureInfo.InvariantCulture);
        return $"{header}, qop=auth, nc={use}, cnonce=\"{clientNonce}\", response=\"{Hash($"{user}:{nonce}:{use}:{clientNonce}:auth:{request}")}\"";

        static string Hash(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Reads a digest challenge, or returns null for another way to sign in.</summary>
    internal static Dictionary<string, string>? ReadChallenge(string header)
    {
        const string scheme = "Digest ";
        if (!header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rest = header.AsSpan(scheme.Length);
        while (rest.IndexOf('=') is > 0 and var equals)
        {
            var name = rest[..equals].Trim(" ,").ToString();
            rest = rest[(equals + 1)..];
            var isQuoted = rest.StartsWith("\"");
            rest = isQuoted ? rest[1..] : rest;
            var end = rest.IndexOf(isQuoted ? '"' : ',');
            values[name] = (end < 0 ? rest : rest[..end]).Trim().ToString();
            rest = end < 0 ? [] : rest[(end + 1)..];
        }

        return values.GetValueOrDefault("algorithm", "MD5").Equals("MD5", StringComparison.OrdinalIgnoreCase) ? values : null;
    }

    private async Task<Response> ReadAnswerAsync(CancellationToken cancellationToken)
    {
        var first = new byte[1];
        while (true)
        {
            await _reader.ReadExactlyAsync(first, cancellationToken).ConfigureAwait(false);
            if (first[0] != '$')
            {
                return await ReadResponseAsync((char)first[0], cancellationToken).ConfigureAwait(false);
            }

            // The video may start before the answer to PLAY, and later pictures build on its first ones.
            if (await ReadPacketAsync(cancellationToken).ConfigureAwait(false) is { } picture)
            {
                if (_early.Count == MaxEarlyPictures)
                {
                    throw NotRtsp();
                }

                _early.Enqueue(picture);
            }
        }
    }

    private async Task<Response> ReadResponseAsync(char first, CancellationToken cancellationToken)
    {
        var status = first + await ReadLineAsync(cancellationToken).ConfigureAwait(false);
        var parts = status.Split(' ');
        if (!status.StartsWith("RTSP/", StringComparison.Ordinal) || parts.Length < 2
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var code))
        {
            throw NotRtsp();
        }

        var headers = new List<KeyValuePair<string, string>>();
        while (await ReadLineAsync(cancellationToken).ConfigureAwait(false) is { Length: > 0 } line)
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || headers.Count == MaxHeaders)
            {
                throw NotRtsp();
            }

            headers.Add(new(line[..colon].Trim(), line[(colon + 1)..].Trim()));
        }

        var response = new Response(code, headers, string.Empty);
        if (response.Header("Content-Length") is not { } length)
        {
            return response;
        }

        if (!int.TryParse(length, NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size > MaxBodyBytes)
        {
            throw NotRtsp();
        }

        var body = new byte[size];
        await _reader.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return response with { Body = Encoding.UTF8.GetString(body) };
    }

    private async Task<string> ReadLineAsync(CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        var next = new byte[1];
        while (true)
        {
            await _reader.ReadExactlyAsync(next, cancellationToken).ConfigureAwait(false);
            if (next[0] == '\n')
            {
                return line.ToString().TrimEnd('\r');
            }

            if (line.Length == MaxLineBytes)
            {
                throw NotRtsp();
            }

            line.Append((char)next[0]);
        }
    }

    private static CameraUnavailableException NotRtsp() => new("The printer's camera sent an answer OctaGrid cannot read.");
}
