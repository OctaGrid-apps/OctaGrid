using OctaGrid.Application.PrintHistory;
using SkiaSharp;

namespace OctaGrid.Application.Tests;

/// <summary>A print picture store in a folder of its own, deleted afterwards.</summary>
internal sealed class TempPictureFolder : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("octagrid-pictures-");

    public TempPictureFolder()
    {
        Store = new FolderPrintPictureStore(_folder.FullName);
    }

    public FolderPrintPictureStore Store { get; }

    public string Root => _folder.FullName;

    /// <summary>Every image stored.</summary>
    public IReadOnlyList<string> Files() => Directory.GetFiles(_folder.FullName, "*", SearchOption.AllDirectories);

    public void Dispose() => _folder.Delete(recursive: true);

    /// <summary>A PNG of one colour, half transparent, as a slicer's plate picture.</summary>
    public static byte[] Png(int width, int height, byte red = 200)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.Erase(new SKColor(red, 120, 40, 128));
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
