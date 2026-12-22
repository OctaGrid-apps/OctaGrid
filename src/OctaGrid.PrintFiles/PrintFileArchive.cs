using System.Buffers.Binary;
using System.IO.Compression;

namespace OctaGrid.PrintFiles;

/// <summary>Opens the ZIP archive of a print file.</summary>
public static class PrintFileArchive
{
    private const int EndRecordBytes = 22;
    private const uint EndRecordSignature = 0x06054b50;
    private const int MaxCommentBytes = ushort.MaxValue;
    private const int Zip64LocatorBytes = 20;
    private const uint Zip64LocatorSignature = 0x07064b50;
    private const int Zip64RecordBytes = 56;
    private const uint Zip64RecordSignature = 0x06064b50;

    /// <summary>
    /// Opens an archive for reading once its directory is known to be within <see cref="PrintFileLimits"/>.
    /// </summary>
    /// <param name="stream">The archive. It has to be seekable.</param>
    /// <param name="leaveOpen">Whether the stream stays open when the archive is closed or refused.</param>
    /// <exception cref="InvalidDataException">The stream is not a ZIP archive, or is over a limit.</exception>
    public static ZipArchive Open(Stream stream, bool leaveOpen = false)
    {
        ZipArchive? archive = null;
        try
        {
            // ZipArchive loads every record it finds, whatever number the archive claims, before it gives a count.
            RequireSmallDirectory(stream);
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen);
            if (archive.Entries.Count > PrintFileLimits.MaxEntries)
            {
                throw new InvalidDataException($"The archive holds more than {PrintFileLimits.MaxEntries} entries.");
            }

            return archive;
        }
        catch
        {
            archive?.Dispose();
            if (!leaveOpen)
            {
                stream.Dispose();
            }

            throw;
        }
    }

    // Measures the room there is for records instead of trusting the size the archive claims for them.
    private static void RequireSmallDirectory(Stream stream)
    {
        var tailStart = Math.Max(0, stream.Length - EndRecordBytes - MaxCommentBytes);
        var tail = ReadAt(stream, tailStart, (int)(stream.Length - tailStart));

        // The last signature, which is the one ZipArchive takes.
        var end = tail.Length - EndRecordBytes;
        while (end >= 0 && BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end)) != EndRecordSignature)
        {
            end--;
        }

        if (end < 0)
        {
            throw new InvalidDataException("The file is not a ZIP archive.");
        }

        var record = tail.AsSpan(end, EndRecordBytes);
        var endPosition = tailStart + end;
        long directoryStart = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(record[4..]) == ushort.MaxValue
            || BinaryPrimitives.ReadUInt16LittleEndian(record[10..]) == ushort.MaxValue
            || directoryStart == uint.MaxValue)
        {
            directoryStart = ReadZip64DirectoryStart(stream, endPosition);
        }

        if (directoryStart < 0 || directoryStart > endPosition || endPosition - directoryStart > PrintFileLimits.MaxDirectoryBytes)
        {
            throw new InvalidDataException($"The archive's directory is damaged or larger than {PrintFileLimits.MaxDirectoryBytes} bytes.");
        }
    }

    private static long ReadZip64DirectoryStart(Stream stream, long endPosition)
    {
        var locator = ReadAt(stream, endPosition - Zip64LocatorBytes, Zip64LocatorBytes).AsSpan();
        if (BinaryPrimitives.ReadUInt32LittleEndian(locator) == Zip64LocatorSignature)
        {
            var record = ReadAt(stream, BinaryPrimitives.ReadInt64LittleEndian(locator[8..]), Zip64RecordBytes).AsSpan();
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) == Zip64RecordSignature)
            {
                return BinaryPrimitives.ReadInt64LittleEndian(record[48..]);
            }
        }

        throw new InvalidDataException("The archive's ZIP64 records are damaged.");
    }

    private static byte[] ReadAt(Stream stream, long position, int count)
    {
        if (position < 0 || position > stream.Length - count)
        {
            throw new InvalidDataException("The archive is damaged.");
        }

        var buffer = new byte[count];
        stream.Position = position;
        stream.ReadExactly(buffer);
        return buffer;
    }
}
