using OctaGrid.PrintFiles;
using SkiaSharp;

namespace OctaGrid.Application.PrintHistory;

/// <summary>A picture scaled down and encoded for the history or the library.</summary>
public sealed record EncodedPicture(byte[] Data, int Width, int Height)
{
    public const string ContentType = "image/webp";
}

/// <summary>
/// Scales a picture down and encodes it as WebP, which keeps transparency. The source comes from a printer or a file and
/// is not trusted: its size and dimensions are checked before it is decoded.
/// </summary>
public static class PrintPictureEncoder
{
    /// <summary>The longest side of a picture in the history: sharp at twice the size of a 128 px history tile.</summary>
    public const int MaxSide = 256;

    /// <summary>The longest side of a source picture that is decoded at all, well above the 512 px slicers write.</summary>
    public const int MaxSourceSide = 4096;

    public const int Quality = 80;

    /// <param name="maxSide">The longest side of the result; a smaller source keeps its size.</param>
    /// <returns>Null when the source is too large or is not an image Skia can decode.</returns>
    public static EncodedPicture? Encode(byte[] source, int maxSide = MaxSide)
    {
        if (source.Length == 0 || source.Length > PrintFileLimits.MaxThumbnailBytes)
        {
            return null;
        }

        using var data = SKData.CreateCopy(source);
        using var codec = SKCodec.Create(data);
        if (codec is null)
        {
            return null;
        }

        var (width, height) = (codec.Info.Width, codec.Info.Height);
        if (width <= 0 || height <= 0 || width > MaxSourceSide || height > MaxSourceSide)
        {
            return null;
        }

        using var decoded = SKBitmap.Decode(codec);
        if (decoded is null)
        {
            return null;
        }

        var scale = Math.Min(1d, (double)maxSide / Math.Max(width, height));
        var target = new SKImageInfo(
            Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale)),
            SKColorType.Rgba8888,
            SKAlphaType.Premul);
        using var resized = decoded.Resize(target, new SKSamplingOptions(SKCubicResampler.Mitchell));
        if (resized is null)
        {
            return null;
        }

        using var image = SKImage.FromBitmap(resized);
        using var encoded = image.Encode(SKEncodedImageFormat.Webp, Quality);
        return encoded is null ? null : new EncodedPicture(encoded.ToArray(), target.Width, target.Height);
    }
}
