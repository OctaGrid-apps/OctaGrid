using System.Text;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Tests;

public class MjpegReaderTests
{
    private static readonly byte[] First = [0xFF, 0xD8, (byte)'\r', (byte)'\n', (byte)'-', (byte)'-', 1, 0xFF, 0xD9];
    private static readonly byte[] Second = [0xFF, 0xD8, 2, 2, 0xFF, 0xD9];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Stream(string delimiter, bool withLength, string preamble = "") =>
    [
        .. Encoding.ASCII.GetBytes(preamble),
        .. Part(delimiter, First, withLength),
        .. Part(delimiter, Second, withLength),
        .. Encoding.ASCII.GetBytes($"{delimiter}\r\n"),
    ];

    private static byte[] Part(string delimiter, byte[] picture, bool withLength) =>
    [
        .. Encoding.ASCII.GetBytes($"{delimiter}\r\nContent-Type: image/jpeg\r\n{(withLength ? $"content-length: {picture.Length}\r\n" : "")}X-Timestamp: 1.5\r\n\r\n"),
        .. picture,
        .. "\r\n"u8,
    ];

    [Theory]
    [InlineData("--boundarydonotcross", true, "", 4096)]
    [InlineData("--boundarydonotcross", true, "", 1)]
    [InlineData("--boundarydonotcross", false, "", 4096)]
    [InlineData("--boundarydonotcross", false, "", 1)]
    [InlineData("----frame", false, "\r\n", 3)]
    public async Task Each_picture_is_read_as_it_was_sent_however_it_arrives(string delimiter, bool withLength, string preamble, int pieces)
    {
        var reader = new MjpegReader(new SlowStream(Stream(delimiter, withLength, preamble), pieces));

        Assert.Equal(First, await reader.ReadAsync(Ct));
        Assert.Equal(Second, await reader.ReadAsync(Ct));
        Assert.Null(await reader.ReadAsync(Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_large_picture_is_read_whole(bool withLength)
    {
        var picture = new byte[1_000_000];
        new Random(1).NextBytes(picture);
        var reader = new MjpegReader(new SlowStream([.. Part("--frame", picture, withLength), .. "--frame\r\n"u8], 10_000));

        Assert.Equal(picture, await reader.ReadAsync(Ct));
    }

    [Fact]
    public async Task A_picture_that_says_it_is_too_large_is_refused_before_it_is_read()
    {
        var head = Encoding.ASCII.GetBytes($"--frame\r\nContent-Length: {CameraFrameRules.MaxBytes + 1}\r\n\r\n");

        await Assert.ThrowsAsync<CameraUnavailableException>(() => new MjpegReader(new MemoryStream(head)).ReadAsync(Ct));
    }

    [Fact]
    public async Task A_picture_without_an_end_is_refused()
    {
        var endless = new byte[CameraFrameRules.MaxBytes * 2];
        "--frame\r\n\r\n"u8.CopyTo(endless);

        await Assert.ThrowsAsync<CameraUnavailableException>(() => new MjpegReader(new MemoryStream(endless)).ReadAsync(Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("no delimiter at all")]
    [InlineData("--frame\r\nContent-Length: 50\r\n\r\ncut off")]
    [InlineData("--frame\r\n\r\ncut off")]
    public async Task A_stream_that_ends_early_has_no_picture(string text) =>
        Assert.Null(await new MjpegReader(new MemoryStream(Encoding.ASCII.GetBytes(text))).ReadAsync(Ct));

    /// <summary>Gives at most a few bytes per read, as a network does.</summary>
    private sealed class SlowStream : MemoryStream
    {
        private readonly int _pieces;

        public SlowStream(byte[] content, int pieces)
            : base(content)
        {
            _pieces = pieces;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(_pieces, buffer.Length)], cancellationToken);
    }
}
