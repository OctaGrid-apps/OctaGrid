using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace OctaGrid.Client.Controls;

/// <summary>
/// The picture of a print file in a tile, with a cube in its place while the picture has not arrived (or there is none).
/// The tile keeps the picture scaled down to the pixels it covers: print files carry pictures of 512 px and more, and a
/// list of files decoded at full size holds megabytes for each row. The full picture is decoded only while its preview
/// is open. Both are released when the tile leaves the screen: a list of files is made again each time it is shown, and
/// decoded pictures that nobody disposes add up.
/// </summary>
public partial class FileThumbnail : UserControl
{
    /// <summary>The longest side of a picture that is decoded at all, well above the 512 px slicers write.</summary>
    internal const int MaxSourceSide = 4096;

    /// <summary>How many pictures all tiles together decode at once: one of the largest size takes 64 MB while it is scaled.</summary>
    internal const int MaxDecodes = 4;

    /// <summary>A decode holds one of these; tests take them to hold decodes back.</summary>
    internal static readonly SemaphoreSlim DecodeSlots = new(MaxDecodes);

    private CancellationTokenSource? _decoding;
    private bool _isAttached;
    private PixelSize _sourceSize;

    public FileThumbnail()
    {
        InitializeComponent();
        ToolTip.AddToolTipOpeningHandler(TileImage, OnPreviewOpening);

        // Not on ToolTipClosing: Avalonia raises it while opening the tooltip too, right after ToolTipOpening, which
        // would release the preview before it is shown.
        TileImage.PropertyChanged += (_, e) =>
        {
            if (e.Property == ToolTip.IsOpenProperty && !ToolTip.GetIsOpen(TileImage))
            {
                ShowPreview(null);
            }
        };
    }

    /// <summary>The encoded image; null or empty shows the placeholder.</summary>
    [GeneratedStyledProperty]
    public partial byte[]? Data { get; set; }

    /// <summary>How the picture fills the tile; it covers the whole tile unless set otherwise.</summary>
    [GeneratedStyledProperty(DefaultValue = Stretch.UniformToFill)]
    public partial Stretch Stretch { get; set; }

    /// <summary>Text under the cube while there is no picture; none when null or empty.</summary>
    [GeneratedStyledProperty]
    public partial string? PlaceholderText { get; set; }

    /// <summary>Whether pointing at the picture shows it at full size.</summary>
    [GeneratedStyledProperty(DefaultValue = true)]
    public partial bool ShowsPreview { get; set; }

    /// <summary>True when there is a picture to show, and not the placeholder.</summary>
    [GeneratedDirectProperty]
    public partial bool HasImage { get; private set; }

    /// <summary>
    /// The picture the tile shows, scaled to the tile; null when there is none. Set it only through
    /// <see cref="ShowPicture" />, which disposes the one it replaces.
    /// </summary>
    [GeneratedDirectProperty]
    public partial Bitmap? Picture { get; private set; }

    /// <summary>The full-size picture, while the preview is open; null otherwise. Set it only through <see cref="ShowPreview" />.</summary>
    [GeneratedDirectProperty]
    public partial Bitmap? Preview { get; private set; }

    /// <summary>The last picture asked for is shown, could not be read or is no longer wanted; for tests.</summary>
    internal Task Decoding { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// The pixels a picture of <paramref name="source" /> size needs to look sharp in <paramref name="box" /> (device
    /// independent) at <paramref name="scaling" />: never more than the picture has, and its aspect ratio kept.
    /// </summary>
    internal static PixelSize SizeToDecode(PixelSize source, Size box, Stretch stretch, double scaling)
    {
        if (source.Width <= 0 || source.Height <= 0 || box.Width <= 0 || box.Height <= 0 || stretch == Stretch.None)
        {
            return source;
        }

        var scaleX = box.Width * scaling / source.Width;
        var scaleY = box.Height * scaling / source.Height;
        var scale = stretch == Stretch.Uniform ? Math.Min(scaleX, scaleY) : Math.Max(scaleX, scaleY);
        if (scale >= 1)
        {
            return source;
        }

        return new PixelSize(Pixels(source.Width * scale), Pixels(source.Height * scale));
    }

    // Rounded up, so the picture is never short of a pixel, but not for the rounding error of the division (0.2 * 300).
    private static int Pixels(double size) => Math.Max(1, (int)Math.Ceiling(size - 1e-6));

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        Decode(replace: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        Release();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);

        // A tile that grew may need more pixels than its picture has; one that shrank keeps what it has.
        if (_isAttached)
        {
            Decode(replace: false);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // Nothing is decoded for a tile that is not on screen; it is done when it arrives.
        if (change.Property == DataProperty && _isAttached)
        {
            ShowPreview(null);
            Decode(replace: true);
        }
        else if (change.Property == StretchProperty && _isAttached)
        {
            Decode(replace: false);
        }
    }

    private void Decode(bool replace)
    {
        if (Data is not { Length: > 0 } bytes)
        {
            Release();
            return;
        }

        // Before its first layout the tile has no size to scale to; OnSizeChanged decodes it then.
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            if (replace)
            {
                Release();
            }

            return;
        }

        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        if (!replace && Picture is { } shown)
        {
            var needed = SizeToDecode(_sourceSize, Bounds.Size, Stretch, scaling);
            if (shown.PixelSize.Width >= needed.Width && shown.PixelSize.Height >= needed.Height)
            {
                return;
            }
        }

        if (replace)
        {
            // The old picture is of another file, so it does not stay while the new one is decoded.
            Release();
        }

        _decoding?.Cancel();
        _decoding = new CancellationTokenSource();
        Decoding = DecodeAsync(bytes, Bounds.Size, Stretch, scaling, _decoding.Token);
    }

    // On another thread: a list that shows many pictures at once would stop the UI while it decodes them.
    private async Task DecodeAsync(byte[] bytes, Size box, Stretch stretch, double scaling, CancellationToken cancellationToken)
    {
        Bitmap? picture = null;
        var sourceSize = default(PixelSize);
        try
        {
            (picture, sourceSize) = await Task.Run(
                async () =>
                {
                    // A picture no longer wanted leaves the queue here without being decoded.
                    await DecodeSlots.WaitAsync(cancellationToken);
                    try
                    {
                        return DecodeScaled(bytes, box, stretch, scaling);
                    }
                    finally
                    {
                        DecodeSlots.Release();
                    }
                },
                cancellationToken);
        }
        catch (Exception)
        {
            // A picture the printer sent that cannot be read is the same to the user as no picture.
        }

        // Back on the UI thread, where the tile may show another file by now, or have left the screen.
        if (cancellationToken.IsCancellationRequested)
        {
            picture?.Dispose();
            return;
        }

        if (picture is null)
        {
            Release();
            return;
        }

        _sourceSize = sourceSize;
        ShowPicture(picture);
        HasImage = true;
    }

    // Reads only the picture's header: a small file can decode to gigabytes of pixels. The preview needs no check of its
    // own, because it opens only over a picture that passed this one.
    private static bool IsWithinLimits(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        return codec is not null && codec.Info is { Width: > 0 and <= MaxSourceSide, Height: > 0 and <= MaxSourceSide };
    }

    // Null when the picture has too many pixels to be decoded.
    private static (Bitmap? Picture, PixelSize SourceSize) DecodeScaled(byte[] bytes, Size box, Stretch stretch, double scaling)
    {
        if (!IsWithinLimits(bytes))
        {
            return default;
        }

        using var stream = new MemoryStream(bytes);
        var full = new Bitmap(stream);
        var source = full.PixelSize;
        var size = SizeToDecode(source, box, stretch, scaling);
        if (size == source)
        {
            return (full, source);
        }

        using (full)
        {
            return (full.CreateScaledBitmap(size, BitmapInterpolationMode.HighQuality), source);
        }
    }

    private void OnPreviewOpening(object? sender, CancelRoutedEventArgs e)
    {
        if (!ShowsPreview || !HasImage || Data is not { Length: > 0 } bytes)
        {
            e.Cancel = true;
            return;
        }

        try
        {
            using var stream = new MemoryStream(bytes);
            ShowPreview(new Bitmap(stream));
        }
        catch (Exception)
        {
            e.Cancel = true;
        }
    }

    private void Release()
    {
        _decoding?.Cancel();
        _decoding = null;
        ShowPreview(null);
        ShowPicture(null);
        HasImage = false;
    }

    private void ShowPicture(Bitmap? picture)
    {
        var old = Picture;
        Picture = picture;

        // After the bindings moved to the new picture, so nothing shows one that is already disposed.
        if (!ReferenceEquals(old, picture))
        {
            old?.Dispose();
        }
    }

    private void ShowPreview(Bitmap? preview)
    {
        var old = Preview;
        Preview = preview;
        if (!ReferenceEquals(old, preview))
        {
            old?.Dispose();
        }
    }
}
