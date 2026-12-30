using System.Globalization;
using System.Text;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Moonraker;

/// <summary>
/// Reads the pictures of an MJPEG stream (<c>multipart/x-mixed-replace</c>). The delimiter is taken from the stream
/// itself, because some servers name another one in their Content-Type header.
/// </summary>
internal sealed class MjpegReader
{
    public const string TooLarge = "The camera sends pictures that are too large.";

    private const int MaxHeaderLines = 64;
    private const int MaxLineBytes = 8 * 1024;

    private readonly Stream _stream;
    private byte[] _buffer = new byte[64 * 1024];
    private int _end;
    private int _start;

    public MjpegReader(Stream stream)
    {
        _stream = stream;
    }

    /// <summary>The next picture, or null when the stream ended.</summary>
    /// <exception cref="CameraUnavailableException">A picture is larger than <see cref="CameraFrameRules.MaxBytes"/>.</exception>
    public async Task<byte[]?> ReadAsync(CancellationToken cancellationToken)
    {
        string? delimiter;
        do
        {
            delimiter = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (delimiter is null)
            {
                return null;
            }
        }
        while (delimiter.Length <= 2 || !delimiter.StartsWith("--", StringComparison.Ordinal));

        int? length = null;
        for (var i = 0; ; i++)
        {
            var header = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (header is null || i == MaxHeaderLines)
            {
                return null;
            }

            if (header.Length == 0)
            {
                break;
            }

            const string ContentLength = "Content-Length:";
            if (header.StartsWith(ContentLength, StringComparison.OrdinalIgnoreCase)
                && long.TryParse(header.AsSpan(ContentLength.Length), NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var value)
                && value > 0)
            {
                length = value <= CameraFrameRules.MaxBytes ? (int)value : throw new CameraUnavailableException(TooLarge);
            }
        }

        return length is { } known
            ? await TakeAsync(known, cancellationToken).ConfigureAwait(false)
            : await TakeUntilAsync(Encoding.Latin1.GetBytes(delimiter), cancellationToken).ConfigureAwait(false);
    }

    private async Task<byte[]?> TakeAsync(int length, CancellationToken cancellationToken)
    {
        while (_end - _start < length)
        {
            if (!await FillAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }
        }

        return Take(length);
    }

    private async Task<byte[]?> TakeUntilAsync(byte[] delimiter, CancellationToken cancellationToken)
    {
        var searched = 0;
        while (true)
        {
            var found = _buffer.AsSpan(_start + searched, _end - _start - searched).IndexOf(delimiter);
            if (found >= 0)
            {
                var picture = Take(searched + found);
                return picture.AsSpan().EndsWith("\r\n"u8) ? picture[..^2] : picture;
            }

            // The delimiter can be cut in two by the end of what has arrived.
            searched = Math.Max(0, _end - _start - delimiter.Length + 1);
            if (searched > CameraFrameRules.MaxBytes)
            {
                throw new CameraUnavailableException(TooLarge);
            }

            if (!await FillAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }
        }
    }

    // A line longer than the limit is no header or delimiter; it comes back in pieces.
    private async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var available = _buffer.AsSpan(_start, _end - _start);
            var newline = available.IndexOf((byte)'\n');
            if (newline >= 0 || available.Length >= MaxLineBytes)
            {
                return Encoding.Latin1.GetString(Take(newline >= 0 ? newline + 1 : available.Length)).TrimEnd('\r', '\n');
            }

            if (!await FillAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }
        }
    }

    private byte[] Take(int count)
    {
        var taken = _buffer.AsSpan(_start, count).ToArray();
        _start += count;
        return taken;
    }

    // Callers stop before they need more than one picture, so the buffer stays bounded.
    private async Task<bool> FillAsync(CancellationToken cancellationToken)
    {
        if (_end == _buffer.Length)
        {
            var kept = _buffer.AsMemory(_start, _end - _start);
            var target = kept.Length > _buffer.Length / 2 ? new byte[_buffer.Length * 2] : _buffer;
            kept.CopyTo(target);
            _buffer = target;
            _end = kept.Length;
            _start = 0;
        }

        var read = await _stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken).ConfigureAwait(false);
        _end += read;
        return read > 0;
    }
}
