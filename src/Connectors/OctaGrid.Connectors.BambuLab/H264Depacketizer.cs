using System.Buffers.Binary;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>Reassembles H.264 pictures from RTP packets (RFC 6184).</summary>
internal sealed class H264Depacketizer
{
    private const int RtpHeaderBytes = 12;

    private static ReadOnlySpan<byte> StartCode => [0, 0, 0, 1];

    private readonly MemoryStream _picture = new();
    private bool _hasSlice;
    private uint _timestamp;

    /// <summary>Adds a parameter set from the session description, before the first packet.</summary>
    public void AddParameterSet(ReadOnlySpan<byte> unit) => Append(StartCode, unit);

    /// <summary>
    /// Reads a packet and adds the data of each picture it completes, with start codes, to <paramref name="pictures"/>.
    /// </summary>
    /// <exception cref="CameraUnavailableException">A picture exceeds <see cref="CameraFrameRules.MaxBytes"/>.</exception>
    public void Add(ReadOnlySpan<byte> packet, Queue<byte[]> pictures)
    {
        if (packet.Length < RtpHeaderBytes || packet[0] >> 6 != 2)
        {
            return;
        }

        var start = RtpHeaderBytes + (4 * (packet[0] & 0x0F));
        if ((packet[0] & 0x10) != 0)
        {
            start += packet.Length >= start + 4 ? 4 + (4 * BinaryPrimitives.ReadUInt16BigEndian(packet[(start + 2)..])) : packet.Length;
        }

        var end = packet.Length - ((packet[0] & 0x20) != 0 ? packet[^1] : 0);
        if (start >= end)
        {
            return;
        }

        // The marker ends a picture. A new timestamp ends one whose marker is missing, but cannot be the only sign
        // because the P2S repeats timestamps.
        var timestamp = BinaryPrimitives.ReadUInt32BigEndian(packet[4..]);
        if (timestamp != _timestamp && _hasSlice)
        {
            pictures.Enqueue(Take());
        }

        _timestamp = timestamp;
        AddPayload(packet[start..end]);
        if ((packet[1] & 0x80) != 0 && _hasSlice)
        {
            pictures.Enqueue(Take());
        }
    }

    private void AddPayload(ReadOnlySpan<byte> payload)
    {
        switch (payload[0] & 0x1F)
        {
            case >= 1 and <= 23:
                AppendUnit(payload[0], StartCode, payload);
                break;

            // STAP-A: several units in one packet, each preceded by its length.
            case 24:
                for (var rest = payload[1..]; rest.Length > 2;)
                {
                    var length = BinaryPrimitives.ReadUInt16BigEndian(rest);
                    if (length == 0 || length > rest.Length - 2)
                    {
                        return;
                    }

                    AppendUnit(rest[2], StartCode, rest.Slice(2, length));
                    rest = rest[(2 + length)..];
                }

                break;

            // FU-A: a fragment of a large unit. The first fragment carries the unit's header split over two bytes.
            case 28 when payload.Length > 2:
                if ((payload[1] & 0x80) != 0)
                {
                    var header = (byte)((payload[0] & 0xE0) | (payload[1] & 0x1F));
                    AppendUnit(header, [.. StartCode, header], payload[2..]);
                }
                else
                {
                    Append([], payload[2..]);
                }

                break;
        }
    }

    private void AppendUnit(byte header, ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> data)
    {
        _hasSlice |= (header & 0x1F) is >= 1 and <= 5;
        Append(prefix, data);
    }

    private void Append(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> data)
    {
        if (_picture.Length + prefix.Length + data.Length > CameraFrameRules.MaxBytes)
        {
            throw new CameraUnavailableException("The printer's camera sent a picture that is too large.");
        }

        _picture.Write(prefix);
        _picture.Write(data);
    }

    private byte[] Take()
    {
        var picture = _picture.ToArray();
        _picture.SetLength(0);
        _hasSlice = false;
        return picture;
    }
}
