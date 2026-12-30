using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using SkiaSharp;

namespace OctaGrid.Connectors.Tests;

public class WindowsVideoDecoderTests
{
    // Eight pictures of 320 x 240, red on the left and blue on the right, encoded with the Windows encoder (High
    // profile).
    private const string Video =
        "AAAAAQkQAAAAAWdkAA2sLKwUH6EAAAMAAQAAAwA8DaCIRTgAAAABaM48MAAAAAEGBS8C+GFQ/HBBcrcySPOnKj00TWljcm9zb2Z0IEguMjY0IEVuY29kZXIgVjEuNS4zAIAAAAABBgXqy7ITkphzQ9qopsdCmDVs9XNyYzozIGg6MjQwIHc6MzIwIGZwczozMC4wMDAgcGY6MTAwIGx2bDo0IGI6MSBicXA6MyBnb3A6OTAgaWRyOjkwIHNsYzoxIGNtcDowIHJjOjEgcXA6MjYgcmF0ZToyMDAwMDAgcGVhazowIGJ1ZmY6NzUwMDAgcmVmOjIgc3JjaDozMiBhc3JjaDoxIHN1YnA6MSBwYXI6NiAzIDMgcm5kOjAgY2FiYWM6MCBscDoyIGN0bnQ6MCBhdWQ6MSBsYXQ6MCB3cms6MTYgdnVpOjEgbHlyOjEgPDwAgAAAAAFliIBAC///8EUUAAQIPHAAEA2OAAINF/+H/h+KAAIHvvd99999/h//giigAF/HAAEJaOAAIP97vvvvvvvv//j8EHA4ACACA9lv//H8i6666666d11111111116766666666euuuuuuuuuuuuuuuuuuunrrrrrrrrrrrrrrrrrrrp66666666666666666666euuuuuuuuuuuuuuuuuuunrrrrrrrrrrrrrrrrrrrp66666666666666666666euuuuuuuuuuuuuuuuuuunrrrrrrrrrrrrrrrrrrrp66666666666666666666euuuuuuuuuuuuuuuuuuunrrrrrrrrrrrrrrrrrrrp66666666666666666666euuuuuuuuvAAAAAAQkwAAAAAWGaAgWX+JigACB7FAAED2KAAIHsUAAQPYoAAgexQABA9igACB7FAAED2oEHCTgIDqBBwCLQAAAAAQlQAAAAAQGeBAPhn2CDTBBhJgg0wQYBFoAAAAABCTAAAAABYZoECZfgQQEBcCD/////i4EEBAX4U8KeFPCnhTwp4U8KeFPCnhTwp4U8IwAAAAEJUAAAAAEBngYH4Z9ggB/aBDhFAh2uARWAAAAAAQkwAAAAAWGaBg2XqBB///////GeFPCnhTwp4U8KeFPCnhTwp4U8KeFPCcAAAAABCVAAAAABAZ4IC+GekCHCi4BF4AAAAAEJMAAAAAFhmggPl6gh///////GeFPCnhTwp4U8KeFPCnhTwp4U8KeFPCc=";

    [Fact]
    public void Video_becomes_pictures_in_the_right_colours()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The decoder is a part of Windows.");
        using var decoder = BambuVideoCamera.CreateDecoder();
        byte[]? last = null;
        var pictures = Pictures().ToList();

        // Later pictures depend on the first, so it has to be decoded although it is not shown.
        Assert.Null(decoder.Decode(pictures[0], wantsPicture: false));
        foreach (var picture in pictures.Skip(1))
        {
            last = decoder.Decode(picture, wantsPicture: true) ?? last;
        }

        Assert.NotNull(last);
        Assert.True(CameraFrameRules.IsAcceptable(last));
        using var bitmap = SKBitmap.Decode(last);
        Assert.Equal((320, 240), (bitmap.Width, bitmap.Height));
        var (left, right) = (bitmap.GetPixel(80, 120), bitmap.GetPixel(240, 120));
        Assert.True(left is { Red: > 240, Green: < 15, Blue: < 15 }, left.ToString());
        Assert.True(right is { Red: < 15, Green: < 15, Blue: > 240 }, right.ToString());
    }

    [Fact]
    public void Pictures_that_are_not_wanted_are_not_made_and_noise_shows_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The decoder is a part of Windows.");
        using var decoder = BambuVideoCamera.CreateDecoder();

        Assert.All(Pictures(), p => Assert.Null(decoder.Decode(p, wantsPicture: false)));
        using var other = BambuVideoCamera.CreateDecoder();
        Assert.Null(other.Decode([0, 0, 0, 1, 0x65, 1, 2, 3, 4, 5], wantsPicture: true));
    }

    [Theory]
    [InlineData(4, 4, 2, 4)]
    [InlineData(4, 4, 4, 2)]
    [InlineData(CameraFrameRules.MaxSide + 1, 4, CameraFrameRules.MaxSide + 1, 4)]
    [InlineData(4, 4, 4, 100)]
    [InlineData(0, 4, 4, 4)]
    public void A_size_the_data_does_not_hold_is_refused(int width, int height, int stride, int codedHeight) =>
        Assert.Throws<CameraUnavailableException>(() =>
            VideoPicture.Encode(new byte[24], new Nv12Format(width, height, stride, codedHeight, IsBt601: false, IsFullRange: false)));

    // Each picture starts with an access unit delimiter (type 9).
    private static IEnumerable<byte[]> Pictures()
    {
        var video = Convert.FromBase64String(Video);
        var starts = Enumerable.Range(0, video.Length - 4)
            .Where(i => video.AsSpan(i, 4).SequenceEqual<byte>([0, 0, 0, 1]) && (video[i + 4] & 0x1F) == 9)
            .Append(video.Length)
            .ToList();
        return starts.Zip(starts.Skip(1), (from, to) => video[from..to]);
    }
}
