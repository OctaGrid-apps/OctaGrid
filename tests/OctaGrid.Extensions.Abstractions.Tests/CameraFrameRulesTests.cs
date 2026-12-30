using OctaGrid.Extensions.Models;

namespace OctaGrid.Extensions.Abstractions.Tests;

public class CameraFrameRulesTests
{
    private static byte[] Jpeg(int width, int height, byte startOfFrame = 0xC0) =>
    [
        0xFF, 0xD8,
        0xFF, 0xE0, 0x00, 0x04, 0x01, 0x02,
        0xFF, 0xC4, 0x00, 0x03, 0x00,
        0xFF, startOfFrame, 0x00, 0x0B, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x01, 0x01, 0x11, 0x00,
        0xFF, 0xDA, 0x00, 0x02, 0x55, 0xFF, 0xD9,
    ];

    [Theory]
    [InlineData(1920, 1080, 0xC0)]
    [InlineData(1920, 1080, 0xC2)]
    [InlineData(CameraFrameRules.MaxSide, CameraFrameRules.MaxSide, 0xC0)]
    public void A_picture_within_the_limits_is_accepted(int width, int height, byte startOfFrame) =>
        Assert.True(CameraFrameRules.IsAcceptable(Jpeg(width, height, startOfFrame)));

    [Theory]
    [InlineData(CameraFrameRules.MaxSide + 1, 10)]
    [InlineData(10, CameraFrameRules.MaxSide + 1)]
    [InlineData(0, 10)]
    public void A_picture_that_would_take_too_much_memory_or_has_no_size_is_refused(int width, int height) =>
        Assert.False(CameraFrameRules.IsAcceptable(Jpeg(width, height)));

    [Fact]
    public void Too_many_bytes_are_refused()
    {
        var frame = new byte[CameraFrameRules.MaxBytes + 1];
        Jpeg(640, 480).CopyTo(frame, 0);

        Assert.False(CameraFrameRules.IsAcceptable(frame));
        Assert.True(CameraFrameRules.IsAcceptable(frame.AsSpan(0, CameraFrameRules.MaxBytes)));
    }

    [Fact]
    public void A_picture_cut_off_anywhere_before_its_size_is_refused_and_never_fails()
    {
        var frame = Jpeg(640, 480);
        for (var length = 0; length < 22; length++)
        {
            Assert.False(CameraFrameRules.IsAcceptable(frame.AsSpan(0, length)));
        }
    }

    [Fact]
    public void Something_that_is_no_jpeg_is_refused() =>
        Assert.False(CameraFrameRules.IsAcceptable("<html>not found</html>"u8));
}
