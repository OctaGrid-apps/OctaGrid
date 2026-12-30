using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Controls;

/// <summary>
/// Shows the newest of a series of JPEG pictures, turned as the camera needs it and as large as fits. Pictures are
/// decoded off the UI thread, one at a time; those that arrive meanwhile are skipped except the last.
/// </summary>
public sealed partial class CameraImage : Control
{
    private Bitmap? _bitmap;
    private bool _decoding;
    private byte[]? _pending;

    static CameraImage()
    {
        AffectsRender<CameraImage>(CameraProperty);
        AffectsMeasure<CameraImage>(CameraProperty);
    }

    /// <summary>The picture to show, or null for none.</summary>
    [GeneratedStyledProperty]
    public partial byte[]? Frame { get; set; }

    /// <summary>How the pictures are turned.</summary>
    [GeneratedStyledProperty]
    public partial PrinterCamera? Camera { get; set; }

    public override void Render(DrawingContext context)
    {
        if (_bitmap is { } bitmap)
        {
            using (context.PushTransform(Placement(bitmap.Size, Bounds.Size, Camera)))
            {
                context.DrawImage(bitmap, new Rect(bitmap.Size));
            }
        }
    }

    /// <summary>Where a picture of <paramref name="picture"/> size goes: rotated, then mirrored, then fitted and centred.</summary>
    internal static Matrix Placement(Size picture, Size area, PrinterCamera? camera)
    {
        var turned = Turned(picture, camera);
        var scale = Math.Min(area.Width / turned.Width, area.Height / turned.Height);
        return Matrix.CreateTranslation(-picture.Width / 2, -picture.Height / 2)
            * Matrix.CreateRotation(Matrix.ToRadians(RotationOf(camera)))
            * Matrix.CreateScale(camera?.FlipHorizontal == true ? -scale : scale, camera?.FlipVertical == true ? -scale : scale)
            * Matrix.CreateTranslation(area.Width / 2, area.Height / 2);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        _bitmap is { } bitmap ? Stretch.Uniform.CalculateSize(availableSize, Turned(bitmap.Size, Camera)) : default;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FrameProperty)
        {
            ShowFrame();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShowFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _pending = null;
        Replace(null);
    }

    private static double RotationOf(PrinterCamera? camera) => camera?.Rotation is 90 or 180 or 270 ? camera.Rotation : 0;

    private static Size Turned(Size size, PrinterCamera? camera) =>
        RotationOf(camera) is 90 or 270 ? new Size(size.Height, size.Width) : size;

    private void ShowFrame()
    {
        _pending = Frame;
        if (Frame is null)
        {
            Replace(null);
        }
        else if (!_decoding)
        {
            _ = DecodeAsync();
        }
    }

    private async Task DecodeAsync()
    {
        _decoding = true;
        try
        {
            while (_pending is { } jpeg)
            {
                _pending = null;
                var bitmap = await Task.Run(() => Decode(jpeg));
                if (Frame is null || TopLevel.GetTopLevel(this) is null)
                {
                    bitmap?.Dispose();
                }
                else if (bitmap is not null)
                {
                    Replace(bitmap);
                }
            }
        }
        finally
        {
            _decoding = false;
        }
    }

    // A damaged picture is skipped: the next one is on its way.
    private static Bitmap? Decode(byte[] jpeg)
    {
        try
        {
            return new Bitmap(new MemoryStream(jpeg));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Replace(Bitmap? bitmap)
    {
        var previous = _bitmap;
        _bitmap = bitmap;
        if (previous?.Size != bitmap?.Size)
        {
            InvalidateMeasure();
        }

        InvalidateVisual();
        previous?.Dispose();
    }
}
