using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Library;
using OctaGrid.Application.Validation;
using OctaGrid.Client.Services;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Library;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>
/// Keeps uploaded files in a folder: the content as "{id}.bin" and what was sent with it as "{id}.json". The name a
/// slicer sends is only stored in the JSON and never becomes part of a path. A file counts as received once its JSON is
/// there, which is before the slicer is told so.
/// </summary>
internal sealed class SlicerInbox : ISlicerInbox
{
    public const int MaxFiles = 50;
    public const long MaxFileBytes = DefaultLibraryLimits.MaxFileBytes;
    public const long MaxTotalBytes = 5 * MaxFileBytes;

    private const string ContentExtension = ".bin";
    private const string ManifestExtension = ".json";
    private const string PartialExtension = ".part";

    private static readonly LibraryFileNameValidator NameValidator = new();

    private readonly string _folder;
    private readonly Lock _lock = new();
    private readonly ILogger<SlicerInbox> _logger;
    private readonly TimeProvider _time;
    private ImmutableList<SlicerFile> _files = [];
    private int _receiving;
    private long _receivingBytes;

    public SlicerInbox(string folder, ILogger<SlicerInbox>? logger = null, TimeProvider? time = null)
    {
        _folder = folder;
        _logger = logger ?? NullLogger<SlicerInbox>.Instance;
        _time = time ?? TimeProvider.System;
    }

    public event EventHandler? Changed;

    public event EventHandler<SlicerFile>? Received;

    public IReadOnlyList<SlicerFile> Files
    {
        get
        {
            lock (_lock)
            {
                return _files;
            }
        }
    }

    /// <summary>
    /// Reads the files left from the last run and deletes what an unfinished upload left. Call it once, before the
    /// first upload. Files the inbox did not write are left alone.
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_folder);
        var loaded = new List<SlicerFile>();
        foreach (var path in Directory.GetFiles(_folder))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id))
            {
                continue;
            }

            var extension = Path.GetExtension(path);
            if (extension == PartialExtension || (extension == ContentExtension && !File.Exists(PathOf(id, ManifestExtension))))
            {
                DeleteQuietly(path);
            }
            else if (extension == ManifestExtension && await TryLoadAsync(id, cancellationToken) is { } file)
            {
                loaded.Add(file);
            }
        }

        lock (_lock)
        {
            _files = [.. loaded.OrderBy(f => f.ReceivedAt)];
        }

        if (loaded.Count > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Checks the name of a file before any of its content is read.</summary>
    /// <returns>The name without surrounding spaces.</returns>
    /// <exception cref="ValidationException">The inbox does not take a file of this name.</exception>
    public static string CheckName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.EndsWith(".bgcode", StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("file", "Binary G-code is not supported. Turn it off in the slicer's printer settings and send the file again.");
        }

        var result = NameValidator.Validate(trimmed);
        return result.IsValid ? trimmed : throw new ValidationException("file", result.Errors[0].ErrorMessage);
    }

    /// <summary>Takes one upload. What it stored is deleted again when it is disposed without having been accepted.</summary>
    /// <param name="maxBytes">The most the upload can be, which is set aside for it.</param>
    /// <exception cref="ValidationException">The inbox is full.</exception>
    public Upload Begin(long maxBytes)
    {
        var reserved = Math.Min(maxBytes, MaxFileBytes);
        lock (_lock)
        {
            if (_files.Count + _receiving >= MaxFiles || _files.Sum(f => f.SizeBytes) + _receivingBytes + reserved > MaxTotalBytes)
            {
                throw new ValidationException("file", "Too many files are waiting in OctaGrid. Add, send or discard some of them in the Library first.");
            }

            _receiving++;
            _receivingBytes += reserved;
        }

        return new Upload(this, Guid.CreateVersion7(), reserved);
    }

    public Stream OpenRead(Guid id) => OpenContent(PathOf(id, ContentExtension));

    public async Task SetLibraryFileAsync(Guid id, Guid libraryFileId, CancellationToken cancellationToken)
    {
        if (Files.FirstOrDefault(f => f.Id == id) is not { } file)
        {
            return;
        }

        var changed = file with { LibraryFileId = libraryFileId };
        await WriteManifestAsync(changed, cancellationToken);
        lock (_lock)
        {
            _files = _files.Replace(file, changed);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    // The manifest goes first: content without one is cleaned up at the next start, so a file that is open now does not stay.
    public async Task RemoveAsync(Guid id, CancellationToken cancellationToken)
    {
        await Task.Run(
            () =>
            {
                File.Delete(PathOf(id, ManifestExtension));
                DeleteQuietly(PathOf(id, ContentExtension));
            },
            cancellationToken);
        lock (_lock)
        {
            _files = _files.RemoveAll(f => f.Id == id);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task<SlicerFile?> TryLoadAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            Manifest? manifest;
            await using (var json = File.OpenRead(PathOf(id, ManifestExtension)))
            {
                manifest = await JsonSerializer.DeserializeAsync<Manifest>(json, JsonSerializerOptions.Web, cancellationToken);
            }

            if (manifest is null)
            {
                return null;
            }

            var file = await DescribeAsync(id, PathOf(id, ContentExtension), CheckName(manifest.Name), cancellationToken);
            return file with { ReceivedAt = manifest.ReceivedAt, PrintRequested = manifest.PrintRequested, LibraryFileId = manifest.LibraryFileId };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Left where it is: it is the user's file, and the next version may read it.
            _logger.LogWarning(ex, "Could not read the waiting slicer file {FileId}", id);
            return null;
        }
    }

    private async Task<SlicerFile> DescribeAsync(Guid id, string path, string name, CancellationToken cancellationToken)
    {
        await using var content = OpenContent(path);
        var size = content.Length;
        var inspected = await LibraryFileInspector.InspectAsync(content, name, cancellationToken);
        var format = inspected.Kind switch
        {
            LibraryFileKind.Gcode => LibraryFileFormat.Gcode,
            LibraryFileKind.SlicedThreeMf => LibraryFileFormat.SlicedThreeMf,
            _ => LibraryFileFormat.ProjectThreeMf,
        };
        return new SlicerFile(id, name, size, _time.GetUtcNow(), format)
        {
            MaterialType = inspected.Details.MaterialType,
            NozzleDiameter = inspected.Details.NozzleDiameter,
            EstimatedTimeSeconds = inspected.Details.EstimatedTimeSeconds,
            FilamentWeightGrams = inspected.Details.FilamentWeightGrams,
            Thumbnail = inspected.Thumbnail,
        };
    }

    private async Task<SlicerFile> AcceptAsync(Upload upload, string name, bool printRequested, CancellationToken cancellationToken)
    {
        var file = await DescribeAsync(upload.Id, upload.Path, name, cancellationToken) with { PrintRequested = printRequested };
        var content = PathOf(upload.Id, ContentExtension);
        File.Move(upload.Path, content);
        try
        {
            await WriteManifestAsync(file, cancellationToken);
        }
        catch
        {
            DeleteQuietly(content);
            throw;
        }

        lock (_lock)
        {
            _files = _files.Add(file);
        }

        _logger.LogInformation("Received slicer file {FileId} ({SizeBytes} bytes, {Format})", file.Id, file.SizeBytes, file.Format);
        Changed?.Invoke(this, EventArgs.Empty);
        Received?.Invoke(this, file);
        return file;
    }

    private async Task WriteManifestAsync(SlicerFile file, CancellationToken cancellationToken)
    {
        // Another id, so it cannot be the partial content of an upload.
        var temporary = PathOf(Guid.CreateVersion7(), PartialExtension);
        try
        {
            await using (var json = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(
                    json,
                    new Manifest(file.Name, file.ReceivedAt, file.PrintRequested, file.LibraryFileId),
                    JsonSerializerOptions.Web,
                    cancellationToken);
            }

            File.Move(temporary, PathOf(file.Id, ManifestExtension), overwrite: true);
        }
        catch
        {
            DeleteQuietly(temporary);
            throw;
        }
    }

    private void Release(long reserved)
    {
        lock (_lock)
        {
            _receiving--;
            _receivingBytes -= reserved;
        }
    }

    private void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete a file of the slicer inbox; the next start tries again");
        }
    }

    private string PathOf(Guid id, string extension) => Path.Combine(_folder, id.ToString("N") + extension);

    private static FileStream OpenContent(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 81920, FileOptions.Asynchronous);

    private sealed record Manifest(string Name, DateTimeOffset ReceivedAt, bool PrintRequested, Guid? LibraryFileId);

    /// <summary>An upload while it arrives.</summary>
    internal sealed class Upload : IDisposable
    {
        private readonly SlicerInbox _inbox;
        private readonly long _reserved;
        private bool _accepted;

        internal Upload(SlicerInbox inbox, Guid id, long reserved)
        {
            _inbox = inbox;
            _reserved = reserved;
            Id = id;
            Path = inbox.PathOf(id, PartialExtension);
        }

        internal Guid Id { get; }

        internal string Path { get; }

        /// <summary>Stores the content.</summary>
        /// <exception cref="ValidationException">It is larger than what was set aside for it.</exception>
        public async Task WriteAsync(Stream content, CancellationToken cancellationToken)
        {
            await using var target = new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0, FileOptions.Asynchronous);
            var buffer = new byte[81920];
            long written = 0;
            int read;
            while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
            {
                written += read;
                if (written > _reserved)
                {
                    throw new ValidationException("file", "The file is too large.");
                }

                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
        }

        /// <summary>Adds the stored content to the inbox.</summary>
        /// <param name="name">A name that passed <see cref="CheckName"/>.</param>
        /// <exception cref="ValidationException">The content is not what the name says it is.</exception>
        public async Task<SlicerFile> AcceptAsync(string name, bool printRequested, CancellationToken cancellationToken)
        {
            var file = await _inbox.AcceptAsync(this, name, printRequested, cancellationToken);
            _accepted = true;
            return file;
        }

        public void Dispose()
        {
            if (!_accepted)
            {
                _inbox.DeleteQuietly(Path);
            }

            _inbox.Release(_reserved);
        }
    }
}
