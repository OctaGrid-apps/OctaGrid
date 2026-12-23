using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text;
using FluentFTP;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.PrintFiles;

namespace OctaGrid.Connectors.Tests;

/// <summary>How much is read of a .3mf on the card, whatever the printer or the archive claims.</summary>
public class BambuThreeMfReaderTests
{
    private const int LargeFileBytes = 1_200_000;

    private static readonly byte[] SliceInfo = Encoding.UTF8.GetBytes(
        """<config><plate><metadata key="index" value="1"/><filament id="1" type="PLA"/></plate></config>""");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FtpListItem Item(long size) => new() { Name = "a.gcode.3mf", FullName = "/a.gcode.3mf", Size = size, Type = FtpObjectType.File };

    /// <summary>A file on the card. A download can send more than the listing says.</summary>
    private sealed class FakeSource : IThreeMfSource
    {
        private readonly byte[]? _content;
        private readonly long _downloadBytes;

        public FakeSource(byte[]? content, long? downloadBytes = null)
        {
            _content = content;
            _downloadBytes = downloadBytes ?? content?.Length ?? 0;
        }

        public int Downloads { get; private set; }

        /// <summary>Thrown by ranged reads when set.</summary>
        public Exception? RangeFailure { get; init; }

        /// <summary>Thrown by downloads when set.</summary>
        public Exception? DownloadFailure { get; init; }

        public bool RefusesDownloads { get; init; }

        /// <summary>Called with the path of the file on disk when a download to one starts.</summary>
        public Action<string>? Downloading { get; init; }

        public long BytesAccepted { get; private set; }

        public Task<byte[]> ReadRangeAsync(string path, long offset, int length, CancellationToken cancellationToken) =>
            RangeFailure is not null ? Task.FromException<byte[]>(RangeFailure) : Task.FromResult(_content is null ? new byte[length] : _content.AsSpan((int)offset, length).ToArray());

        public async Task<bool> DownloadAsync(string path, Stream destination, CancellationToken cancellationToken)
        {
            Downloads++;
            Downloading?.Invoke(Assert.IsType<FileStream>(Assert.IsType<LimitedWriteStream>(destination).Inner).Name);
            if (DownloadFailure is not null)
            {
                throw DownloadFailure;
            }

            if (RefusesDownloads)
            {
                return false;
            }

            var piece = new byte[64 * 1024];
            while (BytesAccepted < _downloadBytes)
            {
                var count = (int)Math.Min(piece.Length, _downloadBytes - BytesAccepted);
                if (_content is not null && BytesAccepted < _content.Length)
                {
                    count = (int)Math.Min(count, _content.Length - BytesAccepted);
                    _content.AsSpan((int)BytesAccepted, count).CopyTo(piece);
                }

                await destination.WriteAsync(piece.AsMemory(0, count), cancellationToken);
                BytesAccepted += count;
            }

            return true;
        }
    }

    // Zeros deflate to almost nothing, so padding that is stored decides whether the file is read whole or in ranges.
    private static byte[] Archive(bool large, params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (large)
            {
                Write(archive.CreateEntry("3D/3dmodel.model", CompressionLevel.NoCompression), new byte[LargeFileBytes]);
            }

            foreach (var (name, content) in entries)
            {
                Write(archive.CreateEntry(name), content);
            }
        }

        return stream.ToArray();

        static void Write(ZipArchiveEntry entry, byte[] content)
        {
            using var target = entry.Open();
            target.Write(content);
        }
    }

    [Theory]
    [InlineData(PrintFileLimits.MaxThumbnailBytes, true)]
    [InlineData(PrintFileLimits.MaxThumbnailBytes + 1, false)]
    public async Task A_picture_over_the_limit_is_left_out_of_a_ranged_read(int pictureBytes, bool isRead)
    {
        var file = Archive(large: true, ("Metadata/plate_1.png", new byte[pictureBytes]), (BambuSliceInfo.EntryName, SliceInfo));

        var result = await TailThreeMfFtpReader.ExtractFromTailAsync(new FakeSource(file), Item(file.Length), cancellationToken: Ct);

        Assert.Equal("PLA", result?.Metadata.MaterialType);
        Assert.Equal(isRead ? pictureBytes : null, result?.Thumbnail?.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_pictures_of_all_plates_share_one_limit(bool large)
    {
        const int pictureBytes = 9 * 1024 * 1024;
        var pictures = Enumerable.Range(1, 5).Select(i => ($"Metadata/plate_{i}.png", new byte[pictureBytes]));
        var file = Archive(large, [.. pictures, (BambuSliceInfo.EntryName, SliceInfo)]);

        var entries = await TailThreeMfFtpReader.ReadEntriesAsync(
            new FakeSource(file),
            Item(file.Length),
            name => name == BambuSliceInfo.EntryName || BambuSliceInfo.IsPlatePicture(name),
            logger: null,
            Ct);

        Assert.Equal(SliceInfo, entries[BambuSliceInfo.EntryName]);
        Assert.Equal(PrintFileLimits.MaxPicturesBytes / pictureBytes, entries.Count - 1);
        Assert.True(entries.ContainsKey("Metadata/plate_1.png"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_entry_the_archive_lists_again_is_the_last_one_however_the_file_is_read(bool large)
    {
        var file = Archive(large, (BambuSliceInfo.EntryName, "<config/>"u8.ToArray()), (BambuSliceInfo.EntryName, SliceInfo));

        var entry = await TailThreeMfFtpReader.ReadEntryAsync(new FakeSource(file), Item(file.Length), BambuSliceInfo.EntryName, logger: null, Ct);

        Assert.Equal(SliceInfo, entry);
    }

    [Fact]
    public async Task Pictures_that_unpack_to_little_count_with_the_bytes_they_take_in_the_archive()
    {
        // Every name is a record of the same data, so the file is far smaller than the work to unpack it for each name.
        var (file, packedBytes) = ArchiveOfEmptyBlocks(names: 60);

        var entries = await TailThreeMfFtpReader.ReadEntriesAsync(
            new FakeSource(file), Item(file.Length), BambuSliceInfo.IsPlatePicture, logger: null, Ct);

        Assert.Equal(PrintFileLimits.MaxPicturesBytes / packedBytes, entries.Count);
    }

    // Deflate data of empty stored blocks before one that holds a single byte.
    private static (byte[] File, int PackedBytes) ArchiveOfEmptyBlocks(int names)
    {
        const uint crcOfA = 0xD3D99E8B;
        byte[] packed = [.. Enumerable.Repeat<byte[]>([0, 0, 0, 0xFF, 0xFF], 180_000).SelectMany(b => b), 1, 1, 0, 0xFE, 0xFF, (byte)'A'];

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x04034b50u);
        writer.Write((ushort)20);
        WriteEntryFields(nameLength: 0);
        writer.Write(packed);

        var directoryStart = (uint)stream.Position;
        for (var i = 1; i <= names; i++)
        {
            var name = Encoding.ASCII.GetBytes($"Metadata/plate_{i}.png");
            writer.Write(0x02014b50u);
            writer.Write((ushort)20);
            writer.Write((ushort)20);
            WriteEntryFields(name.Length);
            writer.Write(new byte[14]); // comment, disk, attributes and the offset of the one local header
            writer.Write(name);
        }

        var directoryBytes = (uint)stream.Position - directoryStart;
        writer.Write(0x06054b50u);
        writer.Write(0u);
        writer.Write((ushort)names);
        writer.Write((ushort)names);
        writer.Write(directoryBytes);
        writer.Write(directoryStart);
        writer.Write((ushort)0);
        return (stream.ToArray(), packed.Length);

        // Flags, method, time, checksum, sizes, and the lengths of the name and the extra field.
        void WriteEntryFields(int nameLength)
        {
            writer.Write((ushort)0);
            writer.Write((ushort)8);
            writer.Write(0u);
            writer.Write(crcOfA);
            writer.Write(packed.Length);
            writer.Write(1);
            writer.Write((ushort)nameLength);
            writer.Write((ushort)0);
        }
    }

    [Fact]
    public async Task A_small_file_that_sends_more_than_listed_is_cut_off()
    {
        var file = Archive(large: false, (BambuSliceInfo.EntryName, SliceInfo));
        var source = new FakeSource(file, downloadBytes: 8 * 1024 * 1024);

        var result = await TailThreeMfFtpReader.ExtractFromTailAsync(source, Item(file.Length), cancellationToken: Ct);

        Assert.Null(result);
        Assert.InRange(source.BytesAccepted, 1, 1024 * 1024);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lost_connection_is_not_taken_for_a_file_that_cannot_be_read(bool large)
    {
        var file = Archive(large, (BambuSliceInfo.EntryName, SliceInfo));
        var lost = new IOException("The connection was lost.");
        var source = new FakeSource(file) { RangeFailure = lost, DownloadFailure = lost };

        var thrown = await Assert.ThrowsAsync<IOException>(
            () => TailThreeMfFtpReader.ExtractFromTailAsync(source, Item(file.Length), cancellationToken: Ct));

        Assert.Same(lost, thrown);
    }

    [Fact]
    public async Task A_download_the_printer_refuses_is_not_taken_for_a_file_that_cannot_be_read()
    {
        var file = Archive(large: false, (BambuSliceInfo.EntryName, SliceInfo));

        await Assert.ThrowsAsync<IOException>(() => TailThreeMfFtpReader.ExtractFromTailAsync(
            new FakeSource(file) { RefusesDownloads = true }, Item(file.Length), cancellationToken: Ct));
    }

    [Fact]
    public async Task A_transfer_that_ends_itself_is_a_failure_and_not_the_callers_cancellation()
    {
        var file = Archive(large: false, (BambuSliceInfo.EntryName, SliceInfo));

        await Assert.ThrowsAsync<TimeoutException>(() => TailThreeMfFtpReader.ExtractFromTailAsync(
            new FakeSource(file) { DownloadFailure = new TaskCanceledException() }, Item(file.Length), cancellationToken: Ct));
    }

    [Fact]
    public async Task A_file_whose_ranges_cannot_be_read_is_downloaded()
    {
        var file = Archive(large: true, (BambuSliceInfo.EntryName, SliceInfo));

        var result = await TailThreeMfFtpReader.ExtractFromTailAsync(
            new FakeSource(file) { RangeFailure = new IOException("Not supported.") }, Item(file.Length), cancellationToken: Ct);

        Assert.Equal("PLA", result?.Metadata.MaterialType);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [UnsupportedOSPlatform("windows")]
    public async Task A_file_kept_on_disk_while_it_is_read_is_for_the_owner_only(bool details)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes do not exist on Windows.");
        string? created = null;
        UnixFileMode? mode = null;

        await ReadWholeAsync(details, path =>
        {
            created = path;
            mode = File.GetUnixFileMode(path);
        });

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        Assert.False(File.Exists(created));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_put_in_place_of_the_one_on_disk_is_not_read(bool details)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows does not let anyone replace a file that is open without sharing.");
        var replaced = false;

        await ReadWholeAsync(details, path =>
        {
            File.Delete(path);
            File.WriteAllText(path, "Not the file the printer sent.");
            replaced = true;
        });

        Assert.True(replaced);
    }

    // Both ways to read a large file whose ranges cannot be read, which put the whole file on disk.
    private static async Task ReadWholeAsync(bool details, Action<string> downloading)
    {
        var file = Archive(large: true, (BambuSliceInfo.EntryName, SliceInfo));
        var source = new FakeSource(file) { RangeFailure = new IOException("Not supported."), Downloading = downloading };

        if (details)
        {
            var result = await TailThreeMfFtpReader.ExtractFromTailAsync(source, Item(file.Length), cancellationToken: Ct);
            Assert.Equal("PLA", result?.Metadata.MaterialType);
        }
        else
        {
            var entry = await TailThreeMfFtpReader.ReadEntryAsync(source, Item(file.Length), BambuSliceInfo.EntryName, logger: null, Ct);
            Assert.Equal(SliceInfo, entry);
        }
    }

    [Fact]
    public async Task A_lost_connection_for_a_file_too_large_to_download_is_reported()
    {
        var lost = new IOException("The connection was lost.");
        var source = new FakeSource(content: null) { RangeFailure = lost };

        var thrown = await Assert.ThrowsAsync<IOException>(() => TailThreeMfFtpReader.ExtractFromTailAsync(
            source, Item(PrintFileLimits.MaxFileBytes + 1), cancellationToken: Ct));

        Assert.Same(lost, thrown);
        Assert.Equal(0, source.Downloads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_damaged_file_cannot_be_read(bool large)
    {
        var file = new byte[large ? LargeFileBytes : 500];

        Assert.Null(await TailThreeMfFtpReader.ExtractFromTailAsync(new FakeSource(file), Item(file.Length), cancellationToken: Ct));
    }

    [Fact]
    public async Task Entries_of_a_small_file_that_sends_more_than_listed_are_not_read()
    {
        var file = Archive(large: false, (BambuSliceInfo.EntryName, SliceInfo));
        var source = new FakeSource(file, downloadBytes: 8 * 1024 * 1024);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => TailThreeMfFtpReader.ReadEntryAsync(source, Item(file.Length), BambuSliceInfo.EntryName, logger: null, Ct));

        Assert.InRange(source.BytesAccepted, 1, 1024 * 1024);
    }

    [Fact]
    public async Task A_file_over_the_limit_that_cannot_be_read_in_ranges_is_not_downloaded()
    {
        // Ranges of zeros hold no archive directory, so only the whole file could be read.
        var source = new FakeSource(content: null);
        var item = Item(PrintFileLimits.MaxFileBytes + 1);

        var result = await TailThreeMfFtpReader.ExtractFromTailAsync(source, item, cancellationToken: Ct);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => TailThreeMfFtpReader.ReadEntryAsync(source, item, BambuSliceInfo.EntryName, logger: null, Ct));

        Assert.Null(result);
        Assert.Equal(0, source.Downloads);
    }
}
