using System.Buffers.Binary;

namespace OctaGrid.Extensions.Models;

/// <summary>
/// The limits for camera pictures. Pictures come from printers and cameras, so they are checked before they are
/// decoded.
/// </summary>
public static class CameraFrameRules
{
    /// <summary>The maximum size of a picture, in bytes.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>The maximum width and height of a picture, in pixels.</summary>
    public const int MaxSide = 4096;

    private const int StartOfScan = 0xDA;

    /// <summary>
    /// Whether <paramref name="frame"/> is a JPEG within the limits. Only its headers are read, so the picture data may
    /// still be damaged.
    /// </summary>
    /// <param name="frame">The bytes of one picture.</param>
    /// <returns>False when it is not a JPEG, does not state its size, or is too large.</returns>
    public static bool IsAcceptable(ReadOnlySpan<byte> frame)
    {
        if (frame.Length > MaxBytes || !frame.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]))
        {
            return false;
        }

        var position = 2;
        while (position + 4 <= frame.Length && frame[position] == 0xFF)
        {
            var marker = frame[position + 1];
            if (marker == 0xFF)
            {
                position++;
                continue;
            }

            if (IsStartOfFrame(marker))
            {
                return position + 9 <= frame.Length
                    && BinaryPrimitives.ReadUInt16BigEndian(frame[(position + 5)..]) is > 0 and <= MaxSide
                    && BinaryPrimitives.ReadUInt16BigEndian(frame[(position + 7)..]) is > 0 and <= MaxSide;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(frame[(position + 2)..]);
            if (marker == StartOfScan || length < 2)
            {
                return false;
            }

            position += 2 + length;
        }

        return false;
    }

    // C4, C8 and CC are in the same range but mark tables, not frame headers.
    private static bool IsStartOfFrame(byte marker) => marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC);
}
