using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Tests;

public class H264DepacketizerTests
{
    private readonly H264Depacketizer _depacketizer = new();

    private byte[][] AddAll(byte[] payload, bool marker, uint time) => Read(BambuVideoCameraTests.Packet(payload, marker, time)[4..]);

    private byte[]? Add(byte[] payload, bool marker, uint time = 1) => AddAll(payload, marker, time).SingleOrDefault();

    private byte[][] Read(byte[] packet)
    {
        var pictures = new Queue<byte[]>();
        _depacketizer.Add(packet, pictures);
        return [.. pictures];
    }

    [Fact]
    public void A_large_unit_is_put_together_from_its_parts()
    {
        Assert.Null(Add([0x7C, 0x85, 1, 2], marker: false));
        Assert.Null(Add([0x7C, 0x05, 3], marker: false));

        Assert.Equal([0, 0, 0, 1, 0x65, 1, 2, 3, 4], Add([0x7C, 0x45, 4], marker: true));
    }

    [Fact]
    public void Several_units_in_one_packet_are_split() =>
        Assert.Equal([0, 0, 0, 1, 0x67, 1, 0, 0, 0, 1, 0x65, 2, 3], Add([0x78, 0, 2, 0x67, 1, 0, 3, 0x65, 2, 3], marker: true));

    [Fact]
    public void A_marker_ends_a_picture_also_when_the_time_stands_still()
    {
        Assert.Equal([0, 0, 0, 1, 0x65, 1], Add([0x65, 1], marker: true));
        Assert.Equal([0, 0, 0, 1, 0x41, 2], Add([0x41, 2], marker: true));
    }

    [Fact]
    public void A_new_time_ends_a_picture_without_a_marker()
    {
        Assert.Null(Add([0x65, 1], marker: false, time: 1));
        Assert.Equal([0, 0, 0, 1, 0x65, 1], Add([0x41, 2], marker: false, time: 2));
    }

    [Fact]
    public void Two_pictures_that_end_with_one_packet_stay_apart()
    {
        Assert.Empty(AddAll([0x65, 1], marker: false, time: 1));

        Assert.Equal<byte[]>([[0, 0, 0, 1, 0x65, 1], [0, 0, 0, 1, 0x41, 2]], AddAll([0x41, 2], marker: true, time: 2));
    }

    [Fact]
    public void Header_additions_and_padding_are_left_out()
    {
        byte[] packet = [0xB1, 0xE0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 9, 9, 9, 9, 0, 0, 0, 1, 8, 8, 8, 8, 0x65, 1, 0, 2];

        Assert.Equal([0, 0, 0, 1, 0x65, 1], Assert.Single(Read(packet)));
    }

    [Fact]
    public void A_damaged_packet_is_skipped_and_never_fails()
    {
        var random = new Random(1);
        for (var i = 0; i < 20_000; i++)
        {
            var packet = new byte[random.Next(40)];
            random.NextBytes(packet);
            Read(packet);
        }
    }

    [Fact]
    public void A_picture_that_never_ends_is_refused()
    {
        var part = new byte[60_000];
        part[0] = 0x7C;
        Assert.Throws<CameraUnavailableException>(() =>
        {
            for (var sent = 0; sent <= CameraFrameRules.MaxBytes; sent += part.Length - 2)
            {
                Add(part, marker: false);
            }
        });
    }
}
