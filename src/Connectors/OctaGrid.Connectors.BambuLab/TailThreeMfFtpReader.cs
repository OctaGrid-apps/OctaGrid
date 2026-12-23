using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using FluentFTP;
using Microsoft.Extensions.Logging;
using OctaGrid.Extensions.Models;
using OctaGrid.PrintFiles;

namespace OctaGrid.Connectors.BambuLab;

internal static class TailThreeMfFtpReader
{
    private const int CdHeaderFixedSize = 46;
    private const uint CdHeaderSignature = 0x02014b50;
    private const int DefaultTailSize = 64 * 1024;
    private const int EocdMinSize = 22;
    private const uint EocdSignature = 0x06054b50;
    private const int LocalExtraMargin = 512;
    private const int LocalHeaderFixedSize = 30;
    private const uint LocalHeaderSignature = 0x04034b50;

    // Entries far apart are read separately, so the gaps between them cannot add up to one huge buffer.
    private const int MaxMergedReadBytes = 32 * 1024 * 1024;
    private const int MaxTailSize = 1024 * 1024;

    // over-read to avoid a 2nd request when local extra field > CD extra field
    private const long MergeGapBytes = 64 * 1024;

    private const long SmallFileThreshold = 1024 * 1024;
    private const int TailHintMargin = 8 * 1024;
    private const int TailHintStep = 16 * 1024;

    // merge ranged reads if entries are closer than this
    private const uint Zip64Marker = 0xFFFFFFFF;

    private static readonly string[] PreferredThumbnails =
    [
        "Metadata/plate_1.png",
        "Metadata/plate_1.jpg",
        "Metadata/thumbnail.png",
        "Metadata/thumbnail.jpg",
    ];

    private static int _tailHint = DefaultTailSize;

    /// <summary>
    /// Reads the details and the thumbnail of a .3mf on the printer. Null when the file itself cannot be read, which
    /// stays so until it changes.
    /// </summary>
    /// <exception cref="Exception">
    /// The printer did not deliver the file, as when the connection was lost; another try may succeed.
    /// </exception>
    public static Task<(PrintMetadata Metadata, byte[]? Thumbnail)?> ExtractFromTailAsync(
        IThreeMfSource source,
        FtpListItem item,
        ILogger? logger = null,
        CancellationToken cancellationToken = default) =>
        ExtractFromTailAsync(source, item, extractThumbnail: true, logger, cancellationToken);

    /// <inheritdoc cref="ExtractFromTailAsync(IThreeMfSource, FtpListItem, ILogger?, CancellationToken)"/>
    public static async Task<(PrintMetadata Metadata, byte[]? Thumbnail)?> ExtractFromTailAsync(
        IThreeMfSource source,
        FtpListItem item,
        bool extractThumbnail,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        if (item.Size <= 0)
        {
            return null;
        }

        var transfers = new TransferWatch(source);

        // Small files: just download them whole.
        if (item.Size <= SmallFileThreshold)
        {
            try
            {
                return await DownloadSmallAsync(transfers, item, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (!transfers.HasFailed)
            {
                logger?.LogWarning(ex, "Failed to read small 3MF {File}", item.FullName);
                return null;
            }
        }

        // Large files: ranged reads (EOCD -> central directory -> only the entries we need).
        try
        {
            var fast = await TryExtractViaRangesAsync(transfers, item, extractThumbnail, logger, cancellationToken);
            if (fast is not null)
            {
                return fast;
            }

            logger?.LogInformation("Tail extraction not applicable for {File}, using full download", item.FullName);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (!transfers.HasFailed || item.Size <= PrintFileLimits.MaxFileBytes)
        {
            logger?.LogWarning(ex, "Tail extraction failed for {File}, using full download", item.FullName);
        }

        // Some printers refuse ranged reads, so only the full download decides whether the file was delivered.
        transfers = new TransferWatch(source);
        try
        {
            return await FullDownloadFallbackAsync(transfers, item, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (!transfers.HasFailed)
        {
            logger?.LogError(ex, "Full download fallback failed for {File}", item.FullName);
            return null;
        }
    }

    // ---------------------------------------------------------------------
    // Fast path
    // ---------------------------------------------------------------------

    private static PrintMetadata BuildMetadata(FtpListItem item, SliceSummary summary) =>
        new(
            FileName: item.Name,
            FileSize: item.Size,
            MaterialType: summary.MaterialType,
            NozzleDiameter: summary.NozzleDiameter,
            EstimatedTimeSeconds: summary.EstimatedTimeSeconds,
            FilamentWeightGrams: summary.FilamentWeightGrams);

    private static async Task<(PrintMetadata Metadata, byte[]? Thumbnail)?> DownloadSmallAsync(
        IThreeMfSource source,
        FtpListItem item,
        CancellationToken ct)
    {
        using var ms = new MemoryStream((int)item.Size);
        await DownloadWholeAsync(source, item, ms, SmallFileThreshold, ct);
        ms.Position = 0;
        return ThreeMfExtractor.ExtractFromStream(ms, item.Name, item.Size);
    }

    private static long EstimateEnd(ZipEntryRef e, long fileSize) =>
        Math.Min(fileSize, e.LocalHeaderOffset + LocalHeaderFixedSize + e.NameByteLength + LocalExtraMargin + e.CompressedSize);

    private static async Task<byte[]?> ExtractEntryAsync(
        IThreeMfSource source,
        string path,
        byte[] buffer,
        long bufferStart,
        ZipEntryRef e,
        CancellationToken ct)
    {
        var rel = checked((int)(e.LocalHeaderOffset - bufferStart));
        if (rel < 0 || rel + LocalHeaderFixedSize > buffer.Length)
        {
            throw new InvalidDataException($"Local header for '{e.Name}' is outside the downloaded range.");
        }

        var header = buffer.AsSpan(rel, LocalHeaderFixedSize);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != LocalHeaderSignature)
        {
            throw new InvalidDataException($"Invalid local header signature for '{e.Name}'.");
        }

        int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(26, 2));
        int extraLen = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(28, 2));
        var dataStart = e.LocalHeaderOffset + LocalHeaderFixedSize + nameLen + extraLen;
        var compSize = (int)e.CompressedSize;

        if (compSize == 0)
        {
            return [];
        }

        var relData = dataStart - bufferStart;
        Stream payload;
        if (relData >= 0 && relData + compSize <= buffer.Length)
        {
            payload = new MemoryStream(buffer, (int)relData, compSize, writable: false);
        }
        else
        {
            // Local extra field was larger than our margin: rare, fetch exactly the payload.
            var exact = await source.ReadRangeAsync(path, dataStart, compSize, ct);
            payload = new MemoryStream(exact, writable: false);
        }

        await using (payload)
        {
            if (e.Method == 0)
            {
                var stored = new byte[compSize];
                await payload.ReadExactlyAsync(stored, ct);
                return stored;
            }

            // Method 8: Deflate
            var output = new byte[(int)e.UncompressedSize];
            await using var deflate = new DeflateStream(payload, CompressionMode.Decompress);
            await deflate.ReadExactlyAsync(output, ct);
            return output;
        }
    }

    private static ZipEntryRef? FindThumbnail(Dictionary<string, ZipEntryRef> entries)
    {
        foreach (var preferred in PreferredThumbnails)
        {
            if (entries.TryGetValue(preferred, out var e))
            {
                return e;
            }
        }

        // Deterministic heuristic fallback
        return entries.Values
            .Where(e =>
                (e.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                 e.Name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) &&
                !e.Name.Contains("_small", StringComparison.OrdinalIgnoreCase) &&
                (e.Name.Contains("plate_1", StringComparison.OrdinalIgnoreCase) ||
                 e.Name.Contains("thumbnail", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e => (ZipEntryRef?)e)
            .FirstOrDefault();
    }

    // ---------------------------------------------------------------------
    // Whole-file paths
    // ---------------------------------------------------------------------

    // Other accounts share the system's temporary folder on Unix. So the file is readable by its owner only, must not
    // exist yet, and is used only through the returned stream: opening it again by name could reach another file.
    private static FileStream CreateTemporaryFile()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 81920,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(Path.Combine(Path.GetTempPath(), $"octagrid-{Guid.NewGuid():N}.3mf"), options);
    }

    private static async Task<(PrintMetadata Metadata, byte[]? Thumbnail)?> FullDownloadFallbackAsync(
        IThreeMfSource source,
        FtpListItem item,
        CancellationToken ct)
    {
        // Spool to a temp file instead of holding a multi-hundred-MB file in memory.
        await using var fs = CreateTemporaryFile();

        await DownloadWholeAsync(source, item, fs, PrintFileLimits.MaxFileBytes, ct);
        fs.Position = 0;
        return ThreeMfExtractor.ExtractFromStream(fs, item.Name, item.Size);
    }

    // The listing's size is only the printer's claim, so what arrives is counted too.
    private static Task<bool> DownloadWholeAsync(
        IThreeMfSource source, FtpListItem item, Stream destination, long maxBytes, CancellationToken ct) =>
        item.Size > maxBytes
            ? throw new InvalidDataException($"The file is larger than {maxBytes} bytes.")
            : source.DownloadAsync(item.FullName, new LimitedWriteStream(destination, maxBytes), ct);

    private static bool IsReadable(ZipEntryRef e, out string? reason)
    {
        reason = null;
        if (e.NeedsZip64) { reason = "ZIP64 entry"; return false; }
        if ((e.Flags & 0x0001) != 0) { reason = "encrypted"; return false; }
        if (e.Method != 0 && e.Method != 8) { reason = $"unsupported method {e.Method}"; return false; }
        return true;
    }

    private static Dictionary<string, ZipEntryRef> ParseCentralDirectory(byte[] cd)
    {
        var result = new Dictionary<string, ZipEntryRef>(StringComparer.OrdinalIgnoreCase);
        var i = 0;

        while (i + CdHeaderFixedSize <= cd.Length)
        {
            var h = cd.AsSpan(i);
            if (BinaryPrimitives.ReadUInt32LittleEndian(h) != CdHeaderSignature)
            {
                break;
            }

            var flags = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(8, 2));
            var method = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(10, 2));
            var compSize = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(20, 4));
            var uncompSize = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(24, 4));
            var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(28, 2));
            var extraLen = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(30, 2));
            var commentLen = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(32, 2));
            var localOffset = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(42, 4));

            var total = CdHeaderFixedSize + nameLen + extraLen + commentLen;
            if (i + total > cd.Length)
            {
                break;
            }

            // Bit 11 = UTF-8 names; otherwise the spec says CP437 (Latin1 is a safe approximation for ASCII names).
            var encoding = (flags & 0x0800) != 0 ? Encoding.UTF8 : Encoding.Latin1;
            var name = encoding.GetString(cd, i + CdHeaderFixedSize, nameLen)
                .Replace('\\', '/')
                .TrimStart('/');

            var needsZip64 = compSize == Zip64Marker || uncompSize == Zip64Marker || localOffset == Zip64Marker;

            result[name] = new ZipEntryRef(name, flags, method, compSize, uncompSize, localOffset, nameLen, needsZip64);
            i += total;
        }

        return result;
    }

    private static async Task<Dictionary<string, byte[]>> ReadEntriesAsync(
    IThreeMfSource source,
    string path,
    long fileSize,
    List<ZipEntryRef> wanted,
    byte[] tail,
    long tailOffset,
    ILogger? logger,
    CancellationToken ct)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var remote = new List<ZipEntryRef>(wanted.Count);
        var budget = new EntryBudget();

        foreach (var e in wanted)
        {
            if (!IsReadable(e, out var reason))
            {
                logger?.LogDebug("Skipping entry {Entry}: {Reason}", e.Name, reason);
                continue;
            }

            if (!budget.TryTake(e.Name, Math.Max(e.CompressedSize, e.UncompressedSize)))
            {
                logger?.LogDebug("Skipping entry {Entry}: too large", e.Name);
                continue;
            }

            if (e.LocalHeaderOffset >= tailOffset)
            {
                // Already downloaded as part of the tail: zero extra requests.
                var data = await ExtractEntryAsync(source, path, tail, tailOffset, e, ct);
                if (data is not null)
                {
                    result[e.Name] = data;
                }
            }
            else
            {
                remote.Add(e);
            }
        }

        remote.Sort((a, b) => a.LocalHeaderOffset.CompareTo(b.LocalHeaderOffset));

        var i = 0;
        while (i < remote.Count)
        {
            var start = remote[i].LocalHeaderOffset;
            var end = EstimateEnd(remote[i], fileSize);

            var j = i + 1;
            while (j < remote.Count && remote[j].LocalHeaderOffset <= end + MergeGapBytes)
            {
                var mergedEnd = Math.Max(end, EstimateEnd(remote[j], fileSize));
                if (mergedEnd - start > MaxMergedReadBytes)
                {
                    break;
                }

                end = mergedEnd;
                j++;
            }

            var buffer = await source.ReadRangeAsync(path, start, checked((int)(end - start)), ct);

            for (var k = i; k < j; k++)
            {
                var data = await ExtractEntryAsync(source, path, buffer, start, remote[k], ct);
                if (data is not null)
                {
                    result[remote[k].Name] = data;
                }
            }

            i = j;
        }

        return result;
    }

    /// <summary>
    /// Reads one entry of a .3mf on the printer, such as <c>Metadata/slice_info.config</c>, with as few transfers as
    /// the file's layout allows. Null when the file has no such entry or cannot be read.
    /// </summary>
    internal static async Task<byte[]?> ReadEntryAsync(
        IThreeMfSource source,
        FtpListItem item,
        string entryName,
        ILogger? logger,
        CancellationToken ct) =>
        (await ReadEntriesAsync(source, item, name => string.Equals(name, entryName, StringComparison.OrdinalIgnoreCase), logger, ct))
            .GetValueOrDefault(entryName);

    /// <summary>
    /// Reads the entries of a .3mf on the printer whose names pass <paramref name="isWanted"/>, in as few transfers as
    /// the file's layout allows, keyed by entry name (case-insensitive). Choosing by name rather than from a list
    /// lets one read take entries whose names are only known from the archive, such as every plate's picture.
    /// Entries that cannot be read, or pass <see cref="PrintFileLimits"/>, are left out.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, byte[]>> ReadEntriesAsync(
        IThreeMfSource source,
        FtpListItem item,
        Func<string, bool> isWanted,
        ILogger? logger,
        CancellationToken ct)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (item.Size <= 0)
        {
            return result;
        }

        if (item.Size > SmallFileThreshold)
        {
            try
            {
                if (await TryReadDirectoryAsync(source, item, ct) is { } directory)
                {
                    var wanted = directory.Entries.Values.Where(e => isWanted(e.Name)).ToList();
                    foreach (var (name, data) in await ReadEntriesAsync(
                                 source, item.FullName, item.Size, wanted, directory.Tail, directory.TailOffset, logger, ct))
                    {
                        result[name] = data;
                    }

                    return result;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "Ranged read of entries failed for {File}, using full download", item.FullName);
            }
        }

        // Small files, and files the ranged read cannot handle (ZIP64), are downloaded whole.
        await using var file = item.Size <= SmallFileThreshold
            ? new MemoryStream((int)item.Size)
            : (Stream)CreateTemporaryFile();
        var maxBytes = item.Size <= SmallFileThreshold ? SmallFileThreshold : PrintFileLimits.MaxFileBytes;
        if (!await DownloadWholeAsync(source, item, file, maxBytes, ct))
        {
            logger?.LogWarning("FTP download returned failure for {File}", item.FullName);
            return result;
        }

        file.Position = 0;
        using var archive = PrintFileArchive.Open(file, leaveOpen: true);
        var budget = new EntryBudget();

        // A name can be listed any number of times, and each time costs the work of unpacking it. The last one counts,
        // as in a ranged read.
        var wantedEntries = archive.Entries
            .Where(e => isWanted(e.FullName))
            .GroupBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(sameName => sameName.Last());
        foreach (var found in wantedEntries)
        {
            ct.ThrowIfCancellationRequested();

            if (!budget.TryTake(found.FullName, Math.Max(found.CompressedLength, found.Length)))
            {
                continue;
            }

            using var content = found.Open();
            var data = new byte[found.Length];
            content.ReadExactly(data);
            result[found.FullName] = data;
        }

        return result;
    }

    // The zip's central directory, and the tail read to find it, which often already holds the wanted entries.
    private static async Task<(Dictionary<string, ZipEntryRef> Entries, byte[] Tail, long TailOffset)?> TryReadDirectoryAsync(
        IThreeMfSource source,
        FtpListItem item,
        CancellationToken ct)
    {
        var fileSize = item.Size;
        var path = item.FullName;

        // 1. Tail
        var tailSize = Volatile.Read(ref _tailHint);
        var tailOffset = Math.Max(0, fileSize - tailSize);
        var tail = await source.ReadRangeAsync(path, tailOffset, (int)(fileSize - tailOffset), ct);

        // 2. EOCD (validated); null => ZIP64 / multi-disk / not found
        if (!TryFindEocd(tail, out var cdOffset, out var cdSize))
        {
            return null;
        }

        if (cdSize <= 0 || cdSize > PrintFileLimits.MaxDirectoryBytes || cdOffset < 0 || cdOffset + cdSize > fileSize)
        {
            return null;
        }

        // 3. Central directory: reuse whatever is already in the tail, fetch only the missing head part
        var cd = new byte[cdSize];
        if (cdOffset >= tailOffset)
        {
            var startInTail = (int)(cdOffset - tailOffset);
            if (startInTail + cdSize > tail.Length)
            {
                return null;
            }
            tail.AsSpan(startInTail, (int)cdSize).CopyTo(cd);
        }
        else
        {
            var headLen = (int)Math.Min(tailOffset - cdOffset, cdSize);
            var head = await source.ReadRangeAsync(path, cdOffset, headLen, ct);
            head.CopyTo(cd, 0);

            var fromTail = (int)cdSize - headLen;
            if (fromTail > 0)
            {
                tail.AsSpan(0, fromTail).CopyTo(cd.AsSpan(headLen));
            }
        }

        var entries = ParseCentralDirectory(cd);
        return entries.Count == 0 ? null : (entries, tail, tailOffset);
    }

    private static async Task<(PrintMetadata Metadata, byte[]? Thumbnail)?> TryExtractViaRangesAsync(
        IThreeMfSource source,
        FtpListItem item,
        bool extractThumbnail,
        ILogger? logger,
        CancellationToken ct)
    {
        var fileSize = item.Size;
        var path = item.FullName;
        if (await TryReadDirectoryAsync(source, item, ct) is not { } directory)
        {
            return null;
        }

        var (entries, tail, tailOffset) = directory;

        // 4. Choose entries to read
        var wanted = new List<ZipEntryRef>(2);
        var hasSlice = entries.TryGetValue(BambuSliceInfo.EntryName, out var sliceEntry);
        if (hasSlice)
        {
            wanted.Add(sliceEntry);
        }

        var thumbEntry = extractThumbnail ? FindThumbnail(entries) : null;
        if (thumbEntry is { } te)
        {
            wanted.Add(te);
        }

        // 5. Read them with as few requests as possible
        var payloads = await ReadEntriesAsync(source, path, fileSize, wanted, tail, tailOffset, logger, ct);
        UpdateTailHint(fileSize, wanted, logger);

        var summary = hasSlice && payloads.TryGetValue(sliceEntry.Name, out var sliceData)
            ? BambuSliceInfo.ReadSummary(sliceData)
            : new SliceSummary();

        byte[]? thumbnail = null;
        if (thumbEntry is { } t)
        {
            payloads.TryGetValue(t.Name, out thumbnail);
        }

        return (BuildMetadata(item, summary), thumbnail);
    }

    private static bool TryFindEocd(byte[] tail, out long cdOffset, out long cdSize)
    {
        cdOffset = 0;
        cdSize = 0;

        for (var i = tail.Length - EocdMinSize; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) != EocdSignature)
            {
                continue;
            }

            // The real EOCD's comment runs exactly to the end of the file.
            var commentLen = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2));
            if (i + EocdMinSize + commentLen != tail.Length)
            {
                continue;
            }

            var diskNo = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 4, 2));
            var cdDisk = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 6, 2));
            if (diskNo != 0 || cdDisk != 0)
            {
                return false; // multi-disk archives are not supported
            }

            var size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 12, 4));
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 16, 4));
            if (size == Zip64Marker || offset == Zip64Marker)
            {
                return false; // ZIP64 => caller falls back to full download
            }

            cdSize = size;
            cdOffset = offset;
            return true;
        }

        return false;
    }

    private static void UpdateTailHint(long fileSize, List<ZipEntryRef> wanted, ILogger? logger)
    {
        if (wanted.Count == 0)
        {
            return;
        }

        var earliest = wanted.Min(e => e.LocalHeaderOffset);
        var span = fileSize - earliest + TailHintMargin;

        var hint = span <= MaxTailSize
            ? (int)Math.Max(DefaultTailSize, (span + TailHintStep - 1) / TailHintStep * TailHintStep)
            : DefaultTailSize; // metadata too far from the end to be worth a big tail

        if (Interlocked.Exchange(ref _tailHint, hint) != hint)
        {
            logger?.LogDebug("3MF tail hint is now {Hint} bytes (span {Span})", hint, span);
        }
    }

    // ---------------------------------------------------------------------
    // FTP ranged read
    // ---------------------------------------------------------------------
    // ---------------------------------------------------------------------
    // ZIP parsing
    // ---------------------------------------------------------------------

    /// <summary>What one read may still unpack. Only pictures share a total, so they never crowd out the plates' details.</summary>
    private sealed class EntryBudget
    {
        private long _picturesLeft = PrintFileLimits.MaxPicturesBytes;

        public bool TryTake(string name, long bytes)
        {
            if (!IsPicture(name))
            {
                return bytes <= PrintFileLimits.MaxMetadataBytes;
            }

            if (bytes > PrintFileLimits.MaxThumbnailBytes || bytes > _picturesLeft)
            {
                return false;
            }

            _picturesLeft -= bytes;
            return true;
        }

        private static bool IsPicture(string name) =>
            name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);
    }

    private readonly record struct ZipEntryRef(
        string Name,
        ushort Flags,
        ushort Method,
        long CompressedSize,
        long UncompressedSize,
        long LocalHeaderOffset,
        int NameByteLength,
        bool NeedsZip64);
}
