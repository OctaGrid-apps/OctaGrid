using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Agent.Core.Link;

/// <summary>
/// Receives files that are sent to the agent in pieces (a print file, an extension package) and keeps each
/// in a temporary file until the request that uses it arrives. Uploads are bounded in size and forgotten
/// when nothing arrives for a while, so a sender that stops halfway leaves nothing behind.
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

    /// <summary>The most bytes one upload may hold unless the host sets another limit.</summary>
    public const long DefaultMaxBytes = 1024L * 1024 * 1024;

    /// <summary>The extension the file of an extension package gets, because the installer decides by file name.</summary>
    public const string PackageExtension = ".octaext";

    private const string FileExtension = ".upload";

    private static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(10);

    private readonly string _folder;

    // An upload that is being completed is closed for a moment, and the cleanup deletes old files that nobody has open.
    private readonly Lock _handover = new();
    private readonly TimeSpan _idleTimeout;
    private readonly ILogger<AgentUploads> _logger;
    private readonly long _maxBytes;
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
    }

    /// <summary>Opens the temporary file of an upload; replaced by tests that need to hold a write.</summary>
    internal Func<string, Stream> OpenFile { get; init; } =
        path => PrivateFolder.CreateFile(path, FileAccess.Write, FileOptions.Asynchronous);

    /// <summary>Starts an upload.</summary>
    /// <param name="length">The total size when the sender knows it, so an upload that is too large is refused before it is sent.</param>
    /// <returns>The id the pieces and the request that uses the upload refer to.</returns>
    /// <exception cref="ValidationException">The announced size is over the limit, or the folder is a link or belongs to another account.</exception>
    public Guid Begin(long? length)
    {
        DiscardIdleUploads();

        if (length < 0 || length > _maxBytes)
        {
            throw new ValidationException("upload", $"The file is too large. The limit is {_maxBytes / (1024 * 1024)} MB.");
        }

        PrivateFolder.CreateForRequest(_folder, "upload");
        lock (_handover)
        {
            PrivateFolder.DeleteLeftovers(_folder, _time, FileExtension, PackageExtension);
        }

        var id = Guid.NewGuid();
        var path = Path.Combine(_folder, $"{id:N}{FileExtension}");
        _uploads[id] = new Upload(path, OpenFile(path), _time.GetUtcNow());
        return id;
    }

    /// <summary>Adds the next piece to an upload.</summary>
    /// <exception cref="ValidationException">The upload is unknown, the piece is out of order or too large, or the upload grew over the limit.</exception>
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

            if (sequence != upload.NextSequence)
            {
                throw new ValidationException("upload", $"Expected piece {upload.NextSequence} of the upload but got {sequence}.");
            }

            if (data.Length > MaxChunkSize)
            {
                throw new ValidationException("upload", $"A piece of an upload may hold at most {MaxChunkSize} bytes.");
            }

            if (upload.Length + data.Length > _maxBytes)
            {
                throw new ValidationException("upload", $"The file is too large. The limit is {_maxBytes / (1024 * 1024)} MB.");
            }

            await upload.Stream.WriteAsync(data, cancellationToken);
            upload.Length += data.Length;
            upload.NextSequence++;
            upload.LastActivity = _time.GetUtcNow();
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
    /// <exception cref="ValidationException">The upload is unknown.</exception>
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

                    return new ReceivedUpload(upload.Path, upload.Length, _logger);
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

    public void Dispose()
    {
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

    private Upload Find(Guid uploadId) => _uploads.TryGetValue(uploadId, out var upload) ? upload : throw Unknown();

    private void DiscardIdleUploads()
    {
        var cutoff = _time.GetUtcNow() - _idleTimeout;
        foreach (var (id, upload) in _uploads)
        {
            // A busy gate means a piece is being written: the upload is not idle after all.
            if (upload.LastActivity < cutoff && upload.Gate.Wait(0))
            {
                if (_uploads.TryRemove(id, out _))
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
            upload.Stream?.Dispose();
            upload.Stream = null;
            File.Delete(upload.Path);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not delete the temporary file of a discarded upload");
        }
        finally
        {
            upload.Gate.Release();
        }
    }

    private sealed class Upload
    {
        public Upload(string path, Stream stream, DateTimeOffset now)
        {
            Path = path;
            Stream = stream;
            LastActivity = now;
        }

        public SemaphoreSlim Gate { get; } = new(1, 1);

        public DateTimeOffset LastActivity { get; set; }

        public long Length { get; set; }

        public int NextSequence { get; set; }

        public string Path { get; set; }

        public Stream? Stream { get; set; }
    }
}
