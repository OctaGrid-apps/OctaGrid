using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Agent.Core.Link;

/// <summary>
/// Holds files the agent hands out in pieces (a file copied from a printer) in temporary files until they are read to
/// the end. Downloads are bounded in size and forgotten when nothing is asked for a while, so a reader that stops
/// halfway leaves nothing behind.
/// </summary>
/// <remarks>
/// Whoever removes a download from the list closes its file, which deletes it. The file is closed only while holding
/// the download's gate, so it is never closed under a piece that is being read.
/// </remarks>
public sealed class AgentDownloads : IDisposable
{
    /// <summary>The most bytes handed out in one piece.</summary>
    public const int MaxChunkSize = 64 * 1024;

    /// <summary>The most bytes one download may hold unless the host sets another limit.</summary>
    public const long DefaultMaxBytes = 1024L * 1024 * 1024;

    private const string FileExtension = ".download";

    private static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<Guid, Download> _downloads = new();
    private readonly string _folder;
    private readonly TimeSpan _idleTimeout;
    private readonly ILogger<AgentDownloads> _logger;
    private readonly long _maxBytes;
    private readonly TimeProvider _time;
    private volatile bool _disposed;

    /// <param name="folder">
    /// Where the temporary files go. Created when the first download starts and closed to other accounts. A link is
    /// refused, and only the current user may be able to change its parent folders.
    /// </param>
    /// <param name="maxBytes">The most bytes one download may hold.</param>
    /// <param name="idleTimeout">How long a download may be left unread before it is discarded.</param>
    /// <param name="timeProvider">The clock, for tests.</param>
    public AgentDownloads(
        string folder,
        long maxBytes = DefaultMaxBytes,
        TimeSpan? idleTimeout = null,
        TimeProvider? timeProvider = null,
        ILogger<AgentDownloads>? logger = null)
    {
        _folder = folder;
        _maxBytes = maxBytes;
        _idleTimeout = idleTimeout ?? DefaultIdleTimeout;
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<AgentDownloads>.Instance;
    }

    /// <summary>The downloads that are held now; for tests.</summary>
    internal int Count => _downloads.Count;

    /// <summary>
    /// Starts a download with the content <paramref name="fill"/> writes, and keeps it until it is read to the end.
    /// Nothing is kept when <paramref name="fill"/> fails or is cancelled.
    /// </summary>
    /// <returns>The id the pieces are asked for by, and the size of the content.</returns>
    /// <exception cref="ValidationException">The content is larger than the limit, or the folder is a link or belongs to another account.</exception>
    public async Task<(Guid DownloadId, long Length)> BeginAsync(Func<Stream, CancellationToken, Task> fill, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fill);
        ObjectDisposedException.ThrowIf(_disposed, this);
        DiscardIdleDownloads();

        PrivateFolder.CreateForRequest(_folder, "download");
        PrivateFolder.DeleteLeftovers(_folder, _time, FileExtension);
        var id = Guid.NewGuid();
        var file = PrivateFolder.CreateFile(
            Path.Combine(_folder, $"{id:N}{FileExtension}"),
            FileAccess.ReadWrite,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try
        {
            await fill(new BoundedStream(file, _maxBytes), cancellationToken);
            await file.FlushAsync(cancellationToken);
            file.Position = 0;
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }

        var download = new Download(file, _time.GetUtcNow());
        _downloads[id] = download;

        // Disposed while the file was filled: Dispose may have missed it, so whoever removes it first closes it.
        if (_disposed && _downloads.TryRemove(id, out _))
        {
            Close(download);
            throw new ObjectDisposedException(nameof(AgentDownloads));
        }

        return (id, download.Stream!.Length);
    }

    /// <summary>
    /// The next piece of a download: at most <see cref="MaxChunkSize"/> bytes, and empty once all was read, after which
    /// the download is gone.
    /// </summary>
    /// <exception cref="ValidationException">The download is unknown, or the piece is not the next one.</exception>
    public async Task<byte[]> ReadAsync(Guid downloadId, int sequence, CancellationToken cancellationToken)
    {
        if (!_downloads.TryGetValue(downloadId, out var download))
        {
            throw Unknown();
        }

        await download.Gate.WaitAsync(cancellationToken);
        try
        {
            if (download.Stream is null)
            {
                throw Unknown();
            }

            if (sequence != download.NextSequence)
            {
                throw new ValidationException("download", $"Expected a request for piece {download.NextSequence} of the download but got {sequence}.");
            }

            var buffer = new byte[(int)Math.Min(MaxChunkSize, download.Stream.Length - download.Stream.Position)];
            await download.Stream.ReadExactlyAsync(buffer, cancellationToken);
            download.NextSequence++;
            download.LastActivity = _time.GetUtcNow();

            if (buffer.Length == 0 && _downloads.TryRemove(downloadId, out _))
            {
                Close(download);
            }

            return buffer;
        }
        finally
        {
            download.Gate.Release();
        }
    }

    /// <summary>
    /// Discards a download, after the piece that is being read, if any. Unknown ids are ignored, so aborting twice is
    /// harmless.
    /// </summary>
    public async Task AbortAsync(Guid downloadId)
    {
        if (_downloads.TryRemove(downloadId, out var download))
        {
            await download.Gate.WaitAsync(CancellationToken.None);
            try
            {
                Close(download);
            }
            finally
            {
                download.Gate.Release();
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var id in _downloads.Keys)
        {
            if (_downloads.TryRemove(id, out var download))
            {
                // Shutting down: waiting out one piece is bounded, and there is no caller to await.
                download.Gate.Wait();
                Close(download);
                download.Gate.Release();
            }
        }
    }

    private static ValidationException Unknown() =>
        new("download", "The download is unknown. It may have been finished, cancelled, or discarded after a long pause.");

    private void DiscardIdleDownloads()
    {
        var cutoff = _time.GetUtcNow() - _idleTimeout;
        foreach (var (id, download) in _downloads)
        {
            // A busy gate means a piece is being read: the download is not idle after all.
            if (download.LastActivity < cutoff && download.Gate.Wait(0))
            {
                try
                {
                    if (_downloads.TryRemove(id, out _))
                    {
                        _logger.LogInformation("Discarding download {DownloadId}: nothing was asked for {IdleMinutes} minutes", id, _idleTimeout.TotalMinutes);
                        Close(download);
                    }
                }
                finally
                {
                    download.Gate.Release();
                }
            }
        }
    }

    /// <summary>Closes the file of a download that is out of the list, which deletes it. The caller holds the gate.</summary>
    private void Close(Download download)
    {
        try
        {
            download.Stream?.Dispose();
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not delete the temporary file of a download");
        }

        download.Stream = null;
    }

    private sealed class Download
    {
        public Download(Stream stream, DateTimeOffset now)
        {
            Stream = stream;
            LastActivity = now;
        }

        public SemaphoreSlim Gate { get; } = new(1, 1);

        public DateTimeOffset LastActivity { get; set; }

        public int NextSequence { get; set; }

        public Stream? Stream { get; set; }
    }

    /// <summary>
    /// What a connector writes the content to: it refuses to grow past the limit, so a file that is too large stops
    /// filling the disk as soon as it crosses it. Leaves the file open, because the download reads it afterwards.
    /// </summary>
    private sealed class BoundedStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _maxBytes;

        public BoundedStream(Stream inner, long maxBytes)
        {
            _inner = inner;
            _maxBytes = maxBytes;
        }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _inner.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush() => _inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            Reserve(count);
            _inner.Write(buffer, offset, count);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reserve(buffer.Length);
            return _inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void Reserve(int count)
        {
            if (_inner.Position + count > _maxBytes)
            {
                throw new ValidationException("fileName", $"The file is too large to download. The limit is {_maxBytes / (1024 * 1024)} MB.");
            }
        }
    }
}
