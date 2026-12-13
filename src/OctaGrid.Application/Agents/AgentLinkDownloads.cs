using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Application.Agents;

/// <summary>Reads file content from an agent in pieces, the only way content can cross the link.</summary>
public static class AgentLinkDownloads
{
    /// <summary>
    /// Starts a download of a file on a printer and returns a stream that reads it from the agent, a piece at a time, as
    /// it is read. The agent copies the whole file from the printer first, so a file it cannot read fails here, before
    /// anything is returned. Disposing the stream before its end tells the agent to discard the rest.
    /// </summary>
    /// <param name="cancellationToken">Cancels starting the download; reads take their own token.</param>
    public static async Task<Stream> DownloadAsync(
        this IAgentLink link, Guid agentId, DownloadPrinterFileRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(request);

        var started = await link.SendAsync(agentId, request, cancellationToken);
        return new DownloadStream(link, agentId, started.DownloadId);
    }

    /// <summary>Tells the agent to discard a download that will not be read to the end. Never throws: it is cleanup.</summary>
    private static async Task AbortQuietlyAsync(IAgentLink link, Guid agentId, Guid downloadId)
    {
        try
        {
            await link.SendAsync(agentId, new AbortDownloadRequest(downloadId), CancellationToken.None);
        }
        catch (Exception)
        {
            // The agent discards abandoned downloads by itself after a while, so a failed abort only delays that.
        }
    }

    /// <summary>A read-only stream over a download on an agent. Only asynchronous reads are supported.</summary>
    private sealed class DownloadStream : Stream
    {
        private readonly Guid _agentId;
        private readonly Guid _downloadId;
        private readonly IAgentLink _link;
        private byte[] _chunk = [];
        private bool _disposed;
        private bool _ended;
        private int _offset;
        private int _sequence;

        public DownloadStream(IAgentLink link, Guid agentId, Guid downloadId)
        {
            _link = link;
            _agentId = agentId;
            _downloadId = downloadId;
        }

        public override bool CanRead => !_disposed;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (buffer.IsEmpty)
            {
                return 0;
            }

            while (_offset == _chunk.Length)
            {
                if (_ended)
                {
                    return 0;
                }

                var reply = await _link.SendAsync(_agentId, new DownloadChunkRequest(_downloadId, _sequence), cancellationToken);
                _sequence++;
                _chunk = reply.Data;
                _offset = 0;
                _ended = _chunk.Length == 0;
            }

            var count = Math.Min(buffer.Length, _chunk.Length - _offset);
            _chunk.AsMemory(_offset, count).CopyTo(buffer);
            _offset += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        // Every piece is a request to the agent, which is I/O: reading it synchronously would block a thread on it.
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException("Read a download asynchronously.");

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                if (!_ended)
                {
                    await AbortQuietlyAsync(_link, _agentId, _downloadId);
                }
            }

            await base.DisposeAsync();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                if (!_ended)
                {
                    // Dispose cannot wait; the abort never throws, and the agent discards the download by itself anyway.
                    _ = AbortQuietlyAsync(_link, _agentId, _downloadId);
                }
            }

            base.Dispose(disposing);
        }
    }
}
