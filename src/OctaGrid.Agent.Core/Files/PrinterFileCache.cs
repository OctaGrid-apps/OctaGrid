using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Agent.Core.Files;

/// <summary>
/// File details and thumbnails read from printers, kept on disk across restarts for every connector.
/// An entry is valid while the file's name, size and modified time match the ones it was read with.
/// <para>
/// Entries outlive their file's listing, so a card that is swapped back in is not read again. An entry is
/// removed after <c>maxAge</c> (and up to <see cref="LastSeenSaveInterval"/> more) without a listing showing it,
/// and with its printer's folder when the printer is no longer the agent's.
/// </para>
/// <para>
/// A printer decides what its listings say, so each printer has limits of its own, next to <c>maxBytes</c> for all
/// printers together. Past a limit only that printer's files missing from its last listing make room, seen longest
/// ago first. When that is not enough the new details or thumbnail are not kept: replacing files that are still listed
/// would read them again, and save the index, with every refresh.
/// </para>
/// Best effort: disk errors are logged and the file is read from the printer instead.
/// </summary>
public sealed class PrinterFileCache
{
    /// <summary>How long an entry is kept after the last listing that showed its file.</summary>
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(30);

    /// <summary>The most the cache keeps on disk, details and thumbnails together.</summary>
    public const long DefaultMaxBytes = 256L * 1024 * 1024;

    /// <summary>The most one printer's files keep on disk, details and thumbnails together.</summary>
    public const long DefaultMaxPrinterBytes = 64L * 1024 * 1024;

    /// <summary>The most files of one printer that are kept.</summary>
    public const int DefaultMaxPrinterEntries = 5000;

    /// <summary>The most one printer's index takes. It is read and written whole.</summary>
    public const long MaxPrinterIndexBytes = 8L * 1024 * 1024;

    /// <summary>
    /// How far a saved last-seen time may fall behind, so a listing that changes nothing else is not saved each time.
    /// </summary>
    public static readonly TimeSpan LastSeenSaveInterval = TimeSpan.FromHours(12);

    private const string IndexFileName = "index.json";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger _logger;
    private readonly long _maxBytes;
    private readonly long _maxPrinterBytes;
    private readonly int _maxPrinterEntries;
    private readonly TimeSpan _maxAge;
    private readonly Dictionary<Guid, PrinterIndex> _printers = [];
    private readonly string _root;
    private readonly TimeProvider _time;
    private bool _loaded;

    /// <param name="root">The folder the cache keeps its files in, one subfolder per printer.</param>
    public PrinterFileCache(
        string root,
        TimeProvider? time = null,
        ILogger<PrinterFileCache>? logger = null,
        TimeSpan? maxAge = null,
        long maxBytes = DefaultMaxBytes,
        long maxPrinterBytes = DefaultMaxPrinterBytes,
        int maxPrinterEntries = DefaultMaxPrinterEntries)
    {
        _root = root;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<PrinterFileCache>.Instance;
        _maxAge = maxAge ?? DefaultMaxAge;
        _maxBytes = maxBytes;
        _maxPrinterBytes = maxPrinterBytes;
        _maxPrinterEntries = maxPrinterEntries;

        // A folder whose name is not a printer id, so the cache's own loading and cleanup leave it alone.
        Jobs = new PrinterJobPictures(Path.Combine(root, "jobs"), _logger, _time);
    }

    /// <summary>The pictures of the prints OctaGrid started, one per printer; cleaned up with the cache.</summary>
    public PrinterJobPictures Jobs { get; }

    /// <summary>The default folder: <c>%LocalAppData%/OctaGrid.Data/file-cache</c>.</summary>
    public static string DefaultRoot { get; } = Path.Combine(AgentLocalData.Root, "file-cache");

    /// <summary>
    /// Records a printer's file listing and returns it with cached details filled in. Details the listing
    /// itself carries are cached, within the limits; the returned listing is always complete.
    /// </summary>
    public async Task<IReadOnlyList<PrintMetadata>> ApplyListingAsync(
        Guid printerId, IReadOnlyList<PrintMetadata> listing, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var printer = await PrinterAsync(printerId, cancellationToken);
            var now = _time.GetUtcNow();

            // Indexer, not ToDictionary: a name listed twice must not fail the listing.
            printer.Listed = new Dictionary<string, (long, DateTimeOffset?)>(listing.Count, StringComparer.Ordinal);
            foreach (var file in listing)
            {
                printer.Listed[file.FileName] = (file.FileSize, file.ModifiedAt);
            }

            var result = new List<PrintMetadata>(listing.Count);
            var described = new List<Entry>();
            foreach (var file in listing)
            {
                printer.Entries.TryGetValue(Key(file.FileName, file.FileSize, file.ModifiedAt), out var entry);
                if (entry is not null)
                {
                    entry.LastSeen = now;
                    if (entry.SavedLastSeen is { } saved && (now - saved).Duration() >= LastSeenSaveInterval)
                    {
                        printer.Dirty = true;
                    }
                }

                result.Add(file.DetailsPending && entry?.Metadata is { } cached ? cached : file);
                if (!file.DetailsPending && HasDetails(file) && entry?.Metadata is null)
                {
                    described.Add((entry ?? NewEntry(file.FileName, file.FileSize, file.ModifiedAt, now)) with { Metadata = file });
                }
            }

            RemoveExpired(printer, now);
            await LoadAllAsync(cancellationToken);
            var unlisted = UnlistedOf(printer);

            // Of a name listed twice only the last file can be asked for, so only that one is kept.
            foreach (var entry in described.Where(e => IsListed(printer, e)))
            {
                TryKeep(printer, entry, unlisted);
            }

            await SaveIfChangedAsync(printer, cancellationToken);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Drops all that is kept of a file because it may have been replaced: the new one can have the same size and time.
    /// Names that differ only in case count as the same file, as they do on some printers.
    /// </summary>
    public async Task ForgetAsync(Guid printerId, string fileName)
    {
        await _gate.WaitAsync();
        try
        {
            var printer = await PrinterAsync(printerId, CancellationToken.None);
            foreach (var name in printer.Listed.Keys.Where(IsFile).ToList())
            {
                printer.Listed.Remove(name);
            }

            foreach (var entry in printer.Entries.Values.Where(e => IsFile(e.Name)).ToList())
            {
                RemoveEntry(printer, entry);
            }

            await SaveIfChangedAsync(printer, CancellationToken.None);
        }
        finally
        {
            _gate.Release();
        }

        bool IsFile(string name) => string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Caches the details of files in the last listing; other files are ignored.</summary>
    public async Task StoreDetailsAsync(
        Guid printerId, IReadOnlyList<PrintMetadata> details, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var printer = await PrinterAsync(printerId, cancellationToken);
            await LoadAllAsync(cancellationToken);
            var unlisted = UnlistedOf(printer);
            foreach (var file in details.Where(f => !f.DetailsPending))
            {
                if (EntryOfListed(printer, file.FileName) is { } entry)
                {
                    TryKeep(printer, entry with { Metadata = HasDetails(file) ? file : null }, unlisted);
                }
            }

            await SaveIfChangedAsync(printer, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The cached thumbnail of a file in the last listing, or null when none is cached.</summary>
    public async Task<PrintThumbnail?> GetThumbnailAsync(
        Guid printerId, string fileName, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var printer = await PrinterAsync(printerId, cancellationToken);
            if (EntryOfListed(printer, fileName) is not { ThumbnailFile: { } file } entry)
            {
                return null;
            }

            try
            {
                var data = await File.ReadAllBytesAsync(Path.Combine(Folder(printerId), file), cancellationToken);
                return new PrintThumbnail(entry.ThumbnailContentType ?? "image/png", data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Cached thumbnail of '{FileName}' on printer {PrinterId} could not be read",
                    fileName, printerId);
                DropThumbnail(printer, entry);
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Caches the thumbnail of a file in the last listing. A missing thumbnail is never cached: connectors
    /// also return null when the read failed. One over <see cref="PrinterJobPictures.MaxPictureBytes"/> is not either.
    /// </summary>
    public async Task StoreThumbnailAsync(
        Guid printerId, string fileName, PrintThumbnail thumbnail, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thumbnail);
        if (thumbnail.Data.Length is 0 or > PrinterJobPictures.MaxPictureBytes)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var printer = await PrinterAsync(printerId, cancellationToken);
            await LoadAllAsync(cancellationToken);
            if (EntryOfListed(printer, fileName) is not { } listed)
            {
                return;
            }

            var file = $"{Hash(listed.Key)}.img";
            var entry = listed with
            {
                ThumbnailFile = file,
                ThumbnailContentType = thumbnail.ContentType,
                ThumbnailBytes = thumbnail.Data.Length,
            };
            if (TryKeep(printer, entry, UnlistedOf(printer)))
            {
                try
                {
                    Directory.CreateDirectory(Folder(printerId));
                    await File.WriteAllBytesAsync(Path.Combine(Folder(printerId), file), thumbnail.Data, cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogDebug(ex, "Thumbnail of '{FileName}' on printer {PrinterId} could not be cached",
                        fileName, printerId);
                    DropThumbnail(printer, entry);
                }
                catch (OperationCanceledException)
                {
                    DropThumbnail(printer, entry);
                    throw;
                }
            }

            await SaveIfChangedAsync(printer, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Removes the cache of printers not in <paramref name="printers"/> and entries past their age limit.
    /// </summary>
    /// <param name="printers">All of the agent's printers, enabled or not.</param>
    /// <param name="cancellationToken">Cancels the cleanup; what is done so far stays done.</param>
    public async Task PruneAsync(IReadOnlyCollection<Guid> printers, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await LoadAllAsync(cancellationToken);
            var keep = printers.ToHashSet();
            foreach (var printerId in _printers.Keys.Where(id => !keep.Contains(id)).ToList())
            {
                _logger.LogInformation("Removing the file cache of printer {PrinterId}: not one of the agent's printers",
                    printerId);
                _printers.Remove(printerId);
                DeleteFolder(printerId);
            }

            var now = _time.GetUtcNow();
            foreach (var printer in _printers.Values.ToList())
            {
                RemoveExpired(printer, now);
            }

            TrimToTotalLimit();
            foreach (var printer in _printers.Values)
            {
                DeleteLeftoverThumbnails(printer);
            }

            foreach (var printer in _printers.Values)
            {
                await SaveIfChangedAsync(printer, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }

        await Jobs.PruneAsync(printers, cancellationToken);
    }

    private void RemoveExpired(PrinterIndex printer, DateTimeOffset now)
    {
        foreach (var entry in printer.Entries.Values.Where(e => now - e.LastSeen > _maxAge + LastSeenSaveInterval).ToList())
        {
            RemoveEntry(printer, entry);
        }
    }

    // Stores the entry in place of the one its file has, if any. False when it was not kept: there is no room, or it
    // has nothing worth keeping. For lack of room the file's old entry stays as it was.
    private bool TryKeep(PrinterIndex printer, Entry entry, Lazy<Unlisted> unlisted)
    {
        printer.Entries.TryGetValue(entry.Key, out var current);
        if (entry == current)
        {
            return true;
        }

        if (entry.IsEmpty)
        {
            if (current is not null)
            {
                RemoveEntry(printer, current);
            }

            return false;
        }

        if (!TryMakeRoom(printer, entry, current, unlisted))
        {
            return false;
        }

        printer.Set(entry);
        printer.Dirty |= entry.SavedLastSeen is not null;
        return true;
    }

    private bool TryMakeRoom(PrinterIndex printer, Entry entry, Entry? current, Lazy<Unlisted> unlisted)
    {
        var addedEntries = current is null ? 1 : 0;
        var addedIndexBytes = entry.IndexBytes - (current?.IndexBytes ?? 0);
        var addedBytes = addedIndexBytes + entry.ThumbnailBytes - (current?.ThumbnailBytes ?? 0);
        var otherPrinters = _printers.Values.Where(p => p != printer).Sum(p => p.Bytes);

        if (Fits(0, 0, 0))
        {
            return true;
        }

        // Checked before anything goes, so a file that cannot fit costs the printer nothing.
        var removable = unlisted.Value;
        if (!Fits(removable.Entries.Count, removable.IndexBytes, removable.Bytes))
        {
            return false;
        }

        while (!Fits(0, 0, 0))
        {
            RemoveEntry(printer, removable.Dequeue());
        }

        return true;

        bool Fits(int freedEntries, long freedIndexBytes, long freedBytes)
        {
            var bytes = printer.Bytes + addedBytes - freedBytes;
            return printer.Entries.Count + addedEntries - freedEntries <= _maxPrinterEntries
                && printer.IndexBytes + addedIndexBytes - freedIndexBytes <= MaxPrinterIndexBytes
                && bytes <= _maxPrinterBytes
                && otherPrinters + bytes <= _maxBytes;
        }
    }

    // Built only when room is needed: most changes fit.
    private static Lazy<Unlisted> UnlistedOf(PrinterIndex printer) =>
        new(() => new Unlisted(printer.Entries.Values.Where(e => !IsListed(printer, e)).OrderBy(e => e.LastSeen)));

    private static bool IsListed(PrinterIndex printer, Entry entry) =>
        printer.Listed.TryGetValue(entry.Name, out var listed) && listed == (entry.Size, entry.ModifiedAt);

    // An index saved before the limits, or with other ones, can be past them.
    private void TrimToPrinterLimits(PrinterIndex printer)
    {
        foreach (var entry in printer.Entries.Values.OrderBy(e => e.LastSeen).ToList())
        {
            if (printer.Entries.Count <= _maxPrinterEntries && printer.IndexBytes <= MaxPrinterIndexBytes && printer.Bytes <= _maxPrinterBytes)
            {
                return;
            }

            RemoveEntry(printer, entry);
        }
    }

    private void TrimToTotalLimit()
    {
        var total = _printers.Values.Sum(p => p.Bytes);
        if (total <= _maxBytes)
        {
            return;
        }

        var oldestFirst = _printers.Values
            .SelectMany(p => p.Entries.Values.Select(e => (Printer: p, Entry: e)))
            .OrderBy(e => e.Entry.LastSeen)
            .ToList();
        foreach (var (printer, entry) in oldestFirst)
        {
            if (total <= _maxBytes)
            {
                return;
            }

            total -= entry.Bytes;
            RemoveEntry(printer, entry);
        }
    }

    private void RemoveEntry(PrinterIndex printer, Entry entry)
    {
        DeleteThumbnail(printer.Id, entry.ThumbnailFile);
        printer.Remove(entry.Key);
        printer.Dirty |= entry.SavedLastSeen is not null;
    }

    private void DropThumbnail(PrinterIndex printer, Entry entry)
    {
        var without = entry with { ThumbnailFile = null, ThumbnailContentType = null, ThumbnailBytes = 0 };
        if (without.IsEmpty)
        {
            RemoveEntry(printer, entry);
            return;
        }

        DeleteThumbnail(printer.Id, entry.ThumbnailFile);
        printer.Set(without);
        printer.Dirty |= entry.SavedLastSeen is not null;
    }

    // Connectors may describe a file whose read failed with what the listing said, so an entry without any details
    // does not show that the file has none. A number too large for a double is read from the printer as infinity, which
    // JSON cannot hold. Neither is kept, so the file is asked for again.
    private static bool HasDetails(PrintMetadata file)
    {
        double?[] numbers =
        [
            file.NozzleDiameter, file.EstimatedTimeSeconds, file.FilamentWeightGrams, file.FilamentLengthMm,
        ];
        return numbers.All(n => n is null || double.IsFinite(n.Value))
            && (file.MaterialType is not null || numbers.Any(n => n is not null));
    }

    // The entry of a file in the last listing, a new one when nothing of it is kept; null for a file not in it.
    private Entry? EntryOfListed(PrinterIndex printer, string fileName) =>
        printer.Listed.TryGetValue(fileName, out var listed)
            ? printer.Entries.GetValueOrDefault(Key(fileName, listed.Size, listed.ModifiedAt))
                ?? NewEntry(fileName, listed.Size, listed.ModifiedAt, _time.GetUtcNow())
            : null;

    private static Entry NewEntry(string name, long size, DateTimeOffset? modifiedAt, DateTimeOffset now) =>
        new() { Name = name, Size = size, ModifiedAt = modifiedAt, LastSeen = now };

    private async Task<PrinterIndex> PrinterAsync(Guid printerId, CancellationToken cancellationToken)
    {
        if (!_printers.TryGetValue(printerId, out var printer))
        {
            printer = await LoadAsync(printerId, cancellationToken);
            _printers[printerId] = printer;
        }

        return printer;
    }

    private async Task LoadAllAsync(CancellationToken cancellationToken)
    {
        if (_loaded)
        {
            return;
        }

        try
        {
            if (Directory.Exists(_root))
            {
                foreach (var folder in Directory.EnumerateDirectories(_root))
                {
                    if (Guid.TryParseExact(Path.GetFileName(folder), "N", out var printerId))
                    {
                        await PrinterAsync(printerId, cancellationToken);
                    }
                }
            }

            _loaded = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "The file cache in {CacheFolder} could not be read", _root);
        }
    }

    private async Task<PrinterIndex> LoadAsync(Guid printerId, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Folder(printerId), IndexFileName);
        try
        {
            if (File.Exists(path))
            {
                if (new FileInfo(path).Length > MaxPrinterIndexBytes)
                {
                    _logger.LogWarning("The file cache of printer {PrinterId} is too large to read and is reset", printerId);
                    DeleteFolder(printerId);
                    return new PrinterIndex(printerId);
                }

                await using var stream = File.OpenRead(path);
                var stored = await JsonSerializer.DeserializeAsync<StoredIndex>(stream, JsonOptions, cancellationToken);
                if (stored is not null)
                {
                    var printer = new PrinterIndex(printerId);
                    foreach (var entry in stored.Entries)
                    {
                        // Metadata without details was saved before only details were.
                        var kept = entry with
                        {
                            Metadata = entry.Metadata is { } metadata && HasDetails(metadata) ? metadata : null,
                            SavedLastSeen = entry.LastSeen,
                        };
                        if (kept.IsEmpty)
                        {
                            printer.Dirty = true;
                        }
                        else
                        {
                            printer.Set(kept);
                        }
                    }

                    TrimToPrinterLimits(printer);
                    return printer;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "The file cache of printer {PrinterId} could not be read and is reset", printerId);
            DeleteFolder(printerId);
        }

        return new PrinterIndex(printerId);
    }

    private async Task SaveIfChangedAsync(PrinterIndex printer, CancellationToken cancellationToken)
    {
        if (!printer.Dirty && printer.Entries.Values.All(e => e.SavedLastSeen is not null))
        {
            return;
        }

        try
        {
            if (printer.Entries.Count == 0)
            {
                DeleteFolder(printer.Id);
            }
            else
            {
                var folder = Folder(printer.Id);
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, IndexFileName);
                var temp = path + ".tmp";

                // Written aside and moved, so a crash never leaves a half-written index.
                await using (var stream = File.Create(temp))
                {
                    await JsonSerializer.SerializeAsync(
                        stream, new StoredIndex(printer.Entries.Values.ToList()), JsonOptions, cancellationToken);
                }

                File.Move(temp, path, overwrite: true);
            }

            printer.Dirty = false;
            foreach (var entry in printer.Entries.Values)
            {
                entry.SavedLastSeen = entry.LastSeen;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "The file cache of printer {PrinterId} could not be saved", printer.Id);
        }
    }

    private void DeleteThumbnail(Guid printerId, string? file)
    {
        if (file is not null)
        {
            try
            {
                File.Delete(Path.Combine(Folder(printerId), file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Cached thumbnail {ThumbnailFile} of printer {PrinterId} could not be deleted",
                    file, printerId);
            }
        }
    }

    // Thumbnails whose entry is gone: their deletion failed, or the agent stopped before it saved the index.
    private void DeleteLeftoverThumbnails(PrinterIndex printer)
    {
        try
        {
            var folder = Folder(printer.Id);
            if (!Directory.Exists(folder))
            {
                return;
            }

            var kept = printer.Entries.Values.Select(e => e.ThumbnailFile).ToHashSet();
            foreach (var file in Directory.EnumerateFiles(folder, "*.img").Select(Path.GetFileName).Where(f => !kept.Contains(f)))
            {
                DeleteThumbnail(printer.Id, file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Leftover thumbnails of printer {PrinterId} could not be listed", printer.Id);
        }
    }

    private void DeleteFolder(Guid printerId)
    {
        try
        {
            var folder = Folder(printerId);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "The file cache of printer {PrinterId} could not be deleted", printerId);
        }
    }

    private string Folder(Guid printerId) => Path.Combine(_root, printerId.ToString("N"));

    // Case-sensitive: Klipper's file system can hold both "A.gcode" and "a.gcode".
    private static string Key(string name, long size, DateTimeOffset? modifiedAt) =>
        $"{name}|{size}|{modifiedAt?.UtcTicks}";

    private static string Hash(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];

    private sealed class PrinterIndex
    {
        private readonly Dictionary<string, Entry> _entries = [];

        public PrinterIndex(Guid id)
        {
            Id = id;
        }

        public Guid Id { get; }

        public IReadOnlyDictionary<string, Entry> Entries => _entries;

        public long IndexBytes { get; private set; }

        /// <summary>What the index and the thumbnails take together.</summary>
        public long Bytes { get; private set; }

        public void Set(Entry entry)
        {
            Remove(entry.Key);
            _entries[entry.Key] = entry;
            IndexBytes += entry.IndexBytes;
            Bytes += entry.Bytes;
        }

        public void Remove(string key)
        {
            if (_entries.Remove(key, out var removed))
            {
                IndexBytes -= removed.IndexBytes;
                Bytes -= removed.Bytes;
            }
        }

        /// <summary>Files of the last listing by name, for checking single-file requests.</summary>
        public Dictionary<string, (long Size, DateTimeOffset? ModifiedAt)> Listed { get; set; } =
            [with(StringComparer.Ordinal)];

        /// <summary>Whether the saved index is out of date for more than entries that were never saved.</summary>
        public bool Dirty { get; set; }
    }

    private sealed record StoredIndex(List<Entry> Entries);

    /// <summary>A printer's files that its last listing did not show, seen longest ago first.</summary>
    private sealed class Unlisted
    {
        public Unlisted(IEnumerable<Entry> oldestFirst)
        {
            Entries = new Queue<Entry>(oldestFirst);
            IndexBytes = Entries.Sum(e => e.IndexBytes);
            Bytes = Entries.Sum(e => e.Bytes);
        }

        public Queue<Entry> Entries { get; }

        public long IndexBytes { get; private set; }

        public long Bytes { get; private set; }

        public Entry Dequeue()
        {
            var entry = Entries.Dequeue();
            IndexBytes -= entry.IndexBytes;
            Bytes -= entry.Bytes;
            return entry;
        }
    }

    private sealed record Entry
    {
        public required string Name { get; init; }

        public DateTimeOffset LastSeen { get; set; }

        public PrintMetadata? Metadata { get; init; }

        public string? ThumbnailFile { get; init; }

        public string? ThumbnailContentType { get; init; }

        public long ThumbnailBytes { get; init; }

        public long Size { get; init; }

        public DateTimeOffset? ModifiedAt { get; init; }

        /// <summary><see cref="LastSeen"/> as the saved index has it; null for an entry that was never saved.</summary>
        [JsonIgnore]
        public DateTimeOffset? SavedLastSeen { get; set; }

        [JsonIgnore]
        public bool IsEmpty => ThumbnailFile is null && Metadata is null;

        [JsonIgnore]
        public long Bytes => ThumbnailBytes + IndexBytes;

        // The most the entry can take in the index: its property names, numbers and dates, and its text escaped.
        [JsonIgnore]
        public long IndexBytes =>
            640 + EscapedBytes(Name) + EscapedBytes(Metadata?.FileName) + EscapedBytes(Metadata?.MaterialType) +
            EscapedBytes(ThumbnailContentType);

        [JsonIgnore]
        public string Key => PrinterFileCache.Key(Name, Size, ModifiedAt);

        // JSON writes any other character as up to six bytes (\u0000).
        private static long EscapedBytes(string? text) => text?.Sum(c => char.IsAsciiLetterOrDigit(c) ? 1L : 6L) ?? 0;
    }
}
