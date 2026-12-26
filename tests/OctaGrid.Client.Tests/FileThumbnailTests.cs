using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Controls;
using SkiaSharp;

namespace OctaGrid.Client.Tests;

[Collection(UiCollection.Name)]
public class FileThumbnailTests
{
    // A 1x1 PNG, the smallest picture a printer could send.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static Window Show(Control content)
    {
        var window = new Window { Content = content, Width = 200, Height = 200 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static async Task<Window> ShowDecodedAsync(FileThumbnail thumbnail)
    {
        var window = Show(thumbnail);
        await thumbnail.Decoding;
        return window;
    }

    private static bool IsDisposed(Bitmap bitmap)
    {
        try
        {
            bitmap.Save(new MemoryStream(), PngBitmapEncoderOptions.Default);
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    [Fact]
    public async Task Data_on_screen_shows_a_picture()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var thumbnail = new FileThumbnail { Data = Png };
            var window = await ShowDecodedAsync(thumbnail);

            Assert.True(thumbnail.HasImage);
            Assert.NotNull(thumbnail.Picture);
            window.Close();
        });
    }

    [Theory]
    [InlineData(FileThumbnail.MaxSourceSide, 1, true)]
    [InlineData(FileThumbnail.MaxSourceSide + 1, 1, false)]
    [InlineData(1, FileThumbnail.MaxSourceSide + 1, false)]
    public async Task A_picture_with_too_many_pixels_is_not_decoded(int width, int height, bool isShown)
    {
        using var bitmap = new SKBitmap(width, height);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var data = encoded.ToArray();

        await HeadlessUi.RunAsync(async () =>
        {
            var thumbnail = new FileThumbnail { Data = data };
            var window = await ShowDecodedAsync(thumbnail);

            Assert.Equal(isShown, thumbnail.HasImage);
            Assert.Equal(isShown, thumbnail.Picture is not null);
            window.Close();
        });
    }

    [Fact]
    public async Task New_data_replaces_the_picture_and_disposes_the_old_one()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var thumbnail = new FileThumbnail { Data = Png };
            var window = await ShowDecodedAsync(thumbnail);
            var first = thumbnail.Picture!;

            thumbnail.Data = [.. Png];
            await thumbnail.Decoding;

            Assert.NotSame(first, thumbnail.Picture);
            Assert.True(IsDisposed(first), "The replaced picture was not disposed.");
            Assert.False(IsDisposed(thumbnail.Picture!));
            window.Close();
        });
    }

    [Theory]
    // A 512 px print picture in a 64 px tile on a 150% screen needs 96 px.
    [InlineData(512, 512, 64, 64, Stretch.UniformToFill, 1.5, 96, 96)]
    // Filling a wide tile, the picture is scaled by the tile's width and keeps its aspect ratio.
    [InlineData(400, 300, 80, 40, Stretch.UniformToFill, 1.0, 80, 60)]
    // Fitting the same tile, it is scaled by the tile's height.
    [InlineData(400, 300, 80, 40, Stretch.Uniform, 1.0, 54, 40)]
    // A picture smaller than the tile is never scaled up.
    [InlineData(32, 32, 64, 64, Stretch.UniformToFill, 2.0, 32, 32)]
    // A tile not laid out yet, or a picture shown at its own size, gets the whole picture.
    [InlineData(512, 512, 0, 0, Stretch.UniformToFill, 1.0, 512, 512)]
    [InlineData(512, 512, 64, 64, Stretch.None, 1.0, 512, 512)]
    public void SizeToDecode_covers_the_tile_without_scaling_up(
        int sourceWidth, int sourceHeight, double boxWidth, double boxHeight, Stretch stretch, double scaling, int width, int height)
    {
        var size = FileThumbnail.SizeToDecode(new PixelSize(sourceWidth, sourceHeight), new Size(boxWidth, boxHeight), stretch, scaling);

        Assert.Equal(new PixelSize(width, height), size);
    }

    [Fact]
    public async Task The_full_picture_is_not_decoded_until_the_preview_opens()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var thumbnail = new FileThumbnail { Data = Png };
            var window = await ShowDecodedAsync(thumbnail);

            Assert.NotNull(thumbnail.Picture);
            Assert.Null(thumbnail.Preview);
            window.Close();
        });
    }

    [Fact]
    public async Task Pointing_at_the_picture_shows_it_at_full_size()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var thumbnail = new FileThumbnail { Data = Png, Width = 64, Height = 64 };
            var window = await ShowDecodedAsync(thumbnail);
            var image = thumbnail.GetVisualDescendants().OfType<Image>().Single();

            ToolTip.SetIsOpen(image, true);
            Dispatcher.UIThread.RunJobs();

            var preview = Assert.IsType<Image>(ToolTip.GetTip(image));
            Assert.True(ToolTip.GetIsOpen(image));
            Assert.NotNull(thumbnail.Preview);
            Assert.Same(thumbnail.Preview, preview.Source);

            ToolTip.SetIsOpen(image, false);
            Dispatcher.UIThread.RunJobs();

            Assert.Null(thumbnail.Preview);
            window.Close();
        });
    }

    [Fact]
    public async Task Leaving_the_screen_releases_the_picture()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var thumbnail = new FileThumbnail { Data = Png };
            var window = await ShowDecodedAsync(thumbnail);
            var picture = thumbnail.Picture!;

            window.Content = null;
            Dispatcher.UIThread.RunJobs();

            Assert.Null(thumbnail.Picture);
            Assert.False(thumbnail.HasImage);
            Assert.True(IsDisposed(picture), "The released picture was not disposed.");
            window.Close();
        });
    }

    [Fact]
    public async Task The_ui_does_not_wait_for_a_picture_to_be_decoded()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var thumbnail = new FileThumbnail();
            var window = Show(thumbnail);
            for (var i = 0; i < FileThumbnail.MaxDecodes; i++)
            {
                await FileThumbnail.DecodeSlots.WaitAsync(TestContext.Current.CancellationToken);
            }

            try
            {
                thumbnail.Data = Png;

                Assert.False(thumbnail.HasImage);
                Assert.False(thumbnail.Decoding.IsCompleted);
            }
            finally
            {
                FileThumbnail.DecodeSlots.Release(FileThumbnail.MaxDecodes);
            }

            await thumbnail.Decoding;
            Assert.True(thumbnail.HasImage);
            window.Close();
        });
    }

    [Fact]
    public async Task A_picture_no_longer_wanted_when_it_is_decoded_is_not_shown()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var thumbnail = new FileThumbnail();
            var window = Show(thumbnail);

            thumbnail.Data = Png;
            var replaced = thumbnail.Decoding;
            thumbnail.Data = null;
            await replaced;

            Assert.False(thumbnail.HasImage);
            Assert.Null(thumbnail.Picture);

            thumbnail.Data = Png;
            var left = thumbnail.Decoding;
            window.Content = null;
            await left;

            Assert.False(thumbnail.HasImage);
            Assert.Null(thumbnail.Picture);
            window.Close();
        });
    }
}
