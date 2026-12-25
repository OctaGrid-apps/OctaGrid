using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Agent.Core.Link;

/// <summary>
/// Receives files that are sent to the agent in pieces (a print file, an extension package) and keeps each
/// in a temporary file until the request that uses it arrives. Uploads are bounded in size and number, and
/// forgotten when nothing arrives for a while, so a sender that stops halfway leaves nothing behind.
/// </summary>
/// <remarks>
/// Whoever removes an upload from the list owns its file: it either hands the file over (completion) or deletes it,
/// also when it is cancelled or fails. The file is closed only while holding the upload's gate, so it is never closed
/// under a piece that is being written.
/// </remarks>
public sealed class AgentUploads : IDisposable
{
    /// <summary>The most bytes accepted in one piece.</summary>
    public const int MaxChunkSize = 64 * 1024;

    /// <summary>The most pieces of one upload that may be under way at once. Those that arrive early wait in memory.</summary>
    public const int MaxChunksInFlight = 8;

    /// <summary>The most bytes one upload may hold unless the host sets another limit.</summary>
    public const long DefaultMaxBytes = 1024L * 1024 * 1024;

    /// <summary>The extension the file of an extension package gets, because the installer decides by file name.</summary>
    public const string PackageExtension = ".octaext";

    private const string FileExtension = ".upload";

    private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(10);

    private readonly ITimer _cleanup;
    private readonly string _folder;

    // An upload that is being completed is closed for a moment, and the cleanup deletes old files that nobody has open.
    private readonly Lock _handover = new();
    private readonly TimeSpan _idleTimeout;
    private readonly ILogger<AgentUploads> _logger;
    private readonly long _maxBytes;
    private readonly TransferRoom _room = new("upload");
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<Guid, Upload> _uploads = new();

    /// <param name="folder">
    /// Where the temporary files go. Created when the first upload starts and closed to other accounts. A link is
    /// refused, and only the current user may be able to change its parent folders.
    /// </param>
    /// <param name="maxBytes">The most bytes one upload may hold.</param>
    /// <param name="idleTimeout">How long an upload may receive nothing before it is discarded.</param>
    /// <param name="timeProvider">The clock, for tests.</param>
    /// <param name="logger">Optional logger.</param>
    public AgentUploads(
        string folder,
        long maxBytes = DefaultMaxBytes,
        TimeSpan? idleTimeout = null,
        TimeProvider? timeProvider = null,
        ILogger<AgentUploads>? logger = null)
    {
        _folder = folder;
        _maxBytes = maxBytes;
        _idleTimeout = idleTimeout ?? DefaultIdleTimeout;
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<AgentUploads>.Instance;
        _cleanup = _time.CreateTimer(_ => DiscardIdleUploads(), null, CleanupInterval, CleanupInterval);
    }

    /// <summary>Opens the temporary file of an upload; replaced by tests that need to hold a write.</summary>
    internal Func<string, Stream> OpenFile { get; init; } =
        path => PrivateFolder.CreateFile(path, FileAccess.Write, FileOptions.Asynchronous);

    /// <summary>Starts an upload.</summary>
    /// <param name="length">The total size when the sender knows it, so an upload that is too large is refused before it is sent.</param>
    /// <param name="chunksInFlight">How many pieces may be under way at once, from 1 to <see cref="MaxChunksInFlight"/>.</param>
    /// <returns>The id the pieces and the request that uses the upload refer to.</returns>
    /// <exception cref="ValidationException">The announced size is over the limit, other uploads leave no room, or the folder is a link or belongs to another account.</exception>
    public Guid Begin(long? length, int chunksInFlight = 1)
    {
        DiscardIdleUploads();

        if (length < 0 || length > _maxBytes)
        {
            throw new ValidationException("upload", $"The file is too large. The limit is {_maxBytes / (1024 * 1024)} MB.");
        }

        var place = _room.Take(length ?? 0);
        try
        {
            PrivateFolder.CreateForRequest(_folder, "upload");
            lock (_handover)
            {
                PrivateFolder.DeleteLeftovers(_folder, _time, FileExtension, PackageExtension);
            }

            var id = Guid.NewGuid();
            var path = Path.Combine(_folder, $"{id:N}{FileExtension}");
            _uploads[id] = new Upload(path, OpenFile(path), length, place, chunksInFlight, _time.GetUtcNow());
            return id;
        }
        catch
        {
            place.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Adds a piece to an upload. One that arrives before an earlier piece is kept in memory and written after it, and
    /// if that fails, the earlier piece reports it.
    /// </summary>
    /// <param name="uploadId">The upload.</param>
    /// <param name="sequence">The position of the piece, starting at 0.</param>
    /// <param name="data">The content, which must not change afterwards.</param>
    /// <param name="cancellationToken">Cancels adding the piece. The upload cannot be used after that.</param>
    /// <exception cref="ValidationException">
    /// The upload is unknown, the piece arrived before, is too far ahead or too large, or the upload grew over the limit.
    /// </exception>
    public async Task AppendAsync(Guid uploadId, int sequence, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        var upload = Find(uploadId);
        await upload.Gate.WaitAsync(cancellationToken);
        try
        {
            if (upload.Stream is null)
            {
                throw Unknown();
            }

            RequireUndamaged(upload);
            if (sequence < upload.NextSequence || sequence - upload.NextSequence >= upload.ChunksInFlight || upload.Early.ContainsKey(sequence))
            {
                throw new ValidationException("upload", $"Expected piece {upload.NextSequence} of the upload but got {sequence}.");
            }

            if (data.Length > MaxChunkSize)
            {
                throw new ValidationException("upload", $"A piece of an upload may hold at most {MaxChunkSize} bytes.");
            }

            var length = upload.Length + upload.Early.Values.Sum(p => (long)p.Length) + data.Length;
            if (length > _maxBytes)
            {
                throw new ValidationException("upload", $"The file is too large. The limit is {_maxBytes / (1024 * 1024)} MB.");
            }

            upload.Place.GrowTo(length);
            upload.LastActivity = _time.GetUtcNow();
            upload.Early.Add(sequence, data);

            // A write that fails may have written a part, so nothing can follow it.
            upload.Damaged = true;
            while (upload.Early.Remove(upload.NextSequence, out var next))
            {
                await upload.Stream.WriteAsync(next, cancellationToken);
                upload.Length += next.Length;
                upload.NextSequence++;
            }

            upload.Damaged = false;
        }
        finally
        {
            upload.Gate.Release();
        }
    }

    /// <summary>
    /// Ends an upload and hands over the file that holds it. The caller disposes the result when it is done,
    /// which deletes the file.
    /// </summary>
    /// <param name="uploadId">The upload.</param>
    /// <param name="extension">
    /// The extension the file gets, with the dot, when what reads it decides by file name (an extension package).
    /// </param>
    /// <param name="cancellationToken">Cancels waiting for a piece that is still being written.</param>
    /// <exception cref="ValidationException">
    /// The upload is unknown, could not be written, misses a piece, or is not as long as announced. It is discarded then.
    /// When no length was announced, only the sender can tell that the last pieces are missing.
    /// </exception>
    public async Task<ReceivedUpload> CompleteAsync(Guid uploadId, string? extension, CancellationToken cancellationToken)
    {
        if (!_uploads.TryRemove(uploadId, out var upload))
        {
            throw Unknown();
        }

        try
        {
            await upload.Gate.WaitAsync(cancellationToken);
            try
            {
                RequireUndamaged(upload);
                if (upload.Early.Count > 0)
                {
                    throw new ValidationException("upload", $"Piece {upload.NextSequence} of the upload is missing.");
                }

                if (upload.AnnouncedLength is { } announced && announced != upload.Length)
                {
                    throw new ValidationException("upload", $"The upload holds {upload.Length} bytes instead of the announced {announced}.");
                }

                await upload.Stream!.FlushAsync(cancellationToken);
                lock (_handover)
                {
                    upload.Stream.Dispose();
                    upload.Stream = null;

                    if (!string.IsNullOrEmpty(extension))
                    {
                        var path = Path.ChangeExtension(upload.Path, extension);
                        File.Move(upload.Path, path);
                        upload.Path = path;
                    }

                    return new ReceivedUpload(upload.Path, upload.Length, upload.Place, _logger);
                }
            }
            finally
            {
                upload.Gate.Release();
            }
        }
        catch
        {
            // Removed from the list above, so nothing else will ever delete it.
            await DiscardAsync(upload);
            throw;
        }
    }

    /// <summary>
    /// Discards an upload, after the piece that is being written, if any. Unknown ids are ignored, so aborting
    /// twice is harmless.
    /// </summary>
    public async Task AbortAsync(Guid uploadId)
    {
        if (_uploads.TryRemove(uploadId, out var upload))
        {
            await DiscardAsync(upload);
        }
    }

    /// <summary>Discards every upload that no request uses yet, because its sender is gone.</summary>
    public Task AbortAllAsync() => Task.WhenAll(_uploads.Keys.Select(AbortAsync));

    public void Dispose()
    {
        _cleanup.Dispose();
        foreach (var id in _uploads.Keys)
        {
            if (_uploads.TryRemove(id, out var upload))
            {
                // Shutting down: waiting out one piece is bounded, and there is no caller to await.
                upload.Gate.Wait();
                Discard(upload);
            }
        }
    }

    private static ValidationException Unknown() =>
        new("upload", "The upload is unknown. It may have been finished, cancelled, or discarded after a long pause.");

    private static void RequireUndamaged(Upload upload)
    {
        if (upload.Damaged)
        {
            throw new ValidationException("upload", "A piece of the upload could not be stored. Send the file again.");
        }
    }

    private Upload Find(Guid uploadId) => _uploads.TryGetValue(uploadId, out var upload) ? upload : throw Unknown();

    private void DiscardIdleUploads()
    {
        var cutoff = _time.GetUtcNow() - _idleTimeout;
        foreach (var (id, upload) in _uploads)
        {
            // A busy gate means a piece is being written: the upload is not idle after all.
            if (upload.Gate.Wait(0))
            {
                if (upload.LastActivity < cutoff && _uploads.TryRemove(id, out _))
                {
                    _logger.LogInformation("Discarding upload {UploadId}: nothing arrived for {IdleMinutes} minutes", id, _idleTimeout.TotalMinutes);
                    Discard(upload);
                }
                else
                {
                    upload.Gate.Release();
                }
            }
        }
    }

    private async Task DiscardAsync(Upload upload)
    {
        await upload.Gate.WaitAsync(CancellationToken.None);
        Discard(upload);
    }

    /// <summary>Closes and deletes the file of an upload that is out of the list. The caller holds the gate; it is released here.</summary>
    private void Discard(Upload upload)
    {
        try
        {
            try
            {
                upload.Stream?.Dispose();
            }
            finally
            {
                // Closing writes what is still buffered, which fails again on a full disk, but the file is closed then too.
                upload.Stream = null;
                File.Delete(upload.Path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete the temporary file of a discarded upload");
        }
        finally
        {
            upload.Place.Dispose();
            upload.Gate.Release();
        }
    }

    private sealed class Upload
    {
        public Upload(string path, Stream stream, long? announcedLength, TransferRoom.Place place, int chunksInFlight, DateTimeOffset now)
        {
            Path = path;
            Stream = stream;
            AnnouncedLength = announcedLength;
            Place = place;
            ChunksInFlight = chunksInFlight;
            LastActivity = now;
        }

        public long? AnnouncedLength { get; }

        public int ChunksInFlight { get; }

        /// <summary>A write failed or was cancelled, so what the file holds is not known.</summary>
        public bool Damaged { get; set; }

        /// <summary>Pieces that are not written yet, by their position.</summary>
        public Dictionary<int, ReadOnlyMemory<byte>> Early { get; } = [];

        public SemaphoreSlim Gate { get; } = new(1, 1);

        public DateTimeOffset LastActivity { get; set; }

        public long Length { get; set; }

        public int NextSequence { get; set; }

        public string Path { get; set; }

        public TransferRoom.Place Place { get; }

        public Stream? Stream { get; set; }
    }
}
