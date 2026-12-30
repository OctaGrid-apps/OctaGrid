using System.Runtime.InteropServices;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using SkiaSharp;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>The memory layout of a decoded picture: a luma plane, then a chroma plane at half the size.</summary>
/// <param name="Width">The visible width.</param>
/// <param name="Height">The visible height.</param>
/// <param name="Stride">The number of bytes from one row to the next.</param>
/// <param name="CodedHeight">The number of rows in the luma plane, some of which may not be visible.</param>
/// <param name="IsBt601">Whether the colours use BT.601 (standard definition) instead of BT.709 (high definition).</param>
/// <param name="IsFullRange">Whether luma uses the full range of 0 to 255 instead of 16 to 235.</param>
internal sealed record Nv12Format(int Width, int Height, int Stride, int CodedHeight, bool IsBt601, bool IsFullRange);

/// <summary>Converts decoded video into JPEG pictures.</summary>
internal static class VideoPicture
{
    private const int Quality = 80;

    /// <exception cref="CameraUnavailableException">The size is outside the limits or does not match the data.</exception>
    public static byte[] Encode(ReadOnlySpan<byte> nv12, Nv12Format format)
    {
        var (width, height, stride, codedHeight, _, _) = format;
        if (width is <= 0 or > CameraFrameRules.MaxSide || height is <= 0 or > CameraFrameRules.MaxSide
            || stride < width + (width % 2) || stride > CameraFrameRules.MaxSide * 2 || codedHeight < height || codedHeight > CameraFrameRules.MaxSide * 2
            || nv12.Length < (stride * codedHeight) + (stride * ((height + 1) / 2)))
        {
            throw new CameraUnavailableException("The printer's camera sends video in a size OctaGrid cannot show.");
        }

        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        Convert(nv12, format, MemoryMarshal.Cast<byte, uint>(bitmap.GetPixelSpan()), bitmap.RowBytes / sizeof(uint));
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, Quality);
        return jpeg.ToArray();
    }

    // The coefficients are fixed-point numbers with 8 fractional bits.
    private static void Convert(ReadOnlySpan<byte> nv12, Nv12Format format, Span<uint> pixels, int pixelsPerLine)
    {
        var (black, light, redV, greenU, greenV, blueU) = (format.IsBt601, format.IsFullRange) switch
        {
            (false, false) => (16, 298, 459, 55, 136, 541),
            (false, true) => (0, 256, 403, 48, 120, 475),
            (true, false) => (16, 298, 409, 100, 208, 516),
            (true, true) => (0, 256, 359, 88, 183, 454),
        };
        for (var y = 0; y < format.Height; y++)
        {
            var lights = nv12.Slice(y * format.Stride, format.Width);
            var colours = nv12.Slice((format.CodedHeight + (y / 2)) * format.Stride, format.Stride);
            var line = pixels.Slice(y * pixelsPerLine, format.Width);
            for (var x = 0; x < line.Length; x++)
            {
                var brightness = ((lights[x] - black) * light) + 128;
                var u = colours[x & ~1] - 128;
                var v = colours[x | 1] - 128;
                var red = Math.Clamp((brightness + (redV * v)) >> 8, 0, 255);
                var green = Math.Clamp((brightness - (greenU * u) - (greenV * v)) >> 8, 0, 255);
                var blue = Math.Clamp((brightness + (blueU * u)) >> 8, 0, 255);
                line[x] = 0xFF000000 | ((uint)red << 16) | ((uint)green << 8) | (uint)blue;
            }
        }
    }
}
