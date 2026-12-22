using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;

namespace OctaGrid.PrintFiles.Tests;

/// <summary>What is checked of an archive before its directory is loaded.</summary>
public class PrintFileArchiveTests
{
    private const int EndRecordBytes = 22;
    private const int Entries = 9_000;

    // Few enough entries, so only the size of the directory can refuse them.
    private static byte[] Archive(int nameLength)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var i = 0; i < Entries; i++)
            {
                archive.CreateEntry(i.ToString(CultureInfo.InvariantCulture).PadLeft(nameLength, '_'));
            }
        }

        return stream.ToArray();
    }

    // Replaces the end record with the ZIP64 records and an end record that refers to them.
    private static byte[] AsZip64(byte[] archive, uint disk = 0)
    {
        var end = archive.Length - EndRecordBytes;
        var directorySize = BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(end + 12));
        var directoryStart = BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(end + 16));

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(archive, 0, end);

        writer.Write(0x06064b50u);
        writer.Write(44L);
        writer.Write((ushort)45);
        writer.Write((ushort)45);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write((long)Entries);
        writer.Write((long)Entries);
        writer.Write((long)directorySize);
        writer.Write((long)directoryStart);

        writer.Write(0x07064b50u);
        writer.Write(disk);
        writer.Write((long)end);
        writer.Write(1u);

        writer.Write(0x06054b50u);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write(ushort.MaxValue);
        writer.Write(ushort.MaxValue);
        writer.Write(uint.MaxValue);
        writer.Write(uint.MaxValue);
        writer.Write((ushort)0);
        return stream.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_archive_within_the_limits_is_opened(bool zip64)
    {
        var file = Archive(nameLength: 20);

        using var archive = PrintFileArchive.Open(new MemoryStream(zip64 ? AsZip64(file) : file));

        Assert.Equal(Entries, archive.Entries.Count);
    }

    [Fact]
    public void The_disk_a_zip64_archive_names_does_not_matter()
    {
        using var archive = PrintFileArchive.Open(new MemoryStream(AsZip64(Archive(nameLength: 20), disk: 1)));

        Assert.Equal(Entries, archive.Entries.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void An_archive_with_a_directory_over_the_limit_is_refused(bool zip64, bool claimsSmall)
    {
        var file = Archive(nameLength: 1_000);
        if (claimsSmall)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(file.Length - EndRecordBytes + 12), 100);
        }

        Assert.Throws<InvalidDataException>(() => PrintFileArchive.Open(new MemoryStream(zip64 ? AsZip64(file) : file)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_refused_stream_is_closed_unless_it_is_to_stay_open(bool leaveOpen)
    {
        using var stream = new MemoryStream(Archive(nameLength: 1_000));

        Assert.Throws<InvalidDataException>(() => PrintFileArchive.Open(stream, leaveOpen));

        Assert.Equal(leaveOpen, stream.CanRead);
    }

    [Fact]
    public void A_stream_that_is_not_an_archive_is_refused() =>
        Assert.Throws<InvalidDataException>(() => PrintFileArchive.Open(new MemoryStream(new byte[100_000])));
}
