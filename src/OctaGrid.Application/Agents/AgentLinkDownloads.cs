using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Application.Agents;

/// <summary>Reads file content from an agent in pieces, the only way content can cross the link.</summary>
public static class AgentLinkDownloads
{
    // More would keep a slow connection from delivering a piece before its deadline.
    private const int ChunksInFlight = 8;

    /// <summary>
    /// Starts a download of a file on a printer and returns a stream that reads it from the agent in pieces, as it is
    /// read, asking for some ahead. The agent copies the whole file from the printer first, so a file it cannot read
    /// fails here, before anything is returned. Disposing the stream before its end tells the agent to discard the rest.
    /// </summary>
    /// <param name="cancellationToken">Cancels starting the download; reads take their own token.</param>
    public static async Task<Stream> DownloadAsync(
        this IAgentLink link, Guid agentId, DownloadPrinterFileRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(request);

        var started = await link.SendAsync(agentId, request, cancellationToken);
        return new DownloadStream(link, agentId, started);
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

        // The pieces asked for and not read yet, in order.
        private readonly Queue<Task<DownloadChunkReply>> _asked = new();
        private readonly int _chunksInFlight;
        private readonly DownloadStartedReply _download;
        private readonly IAgentLink _link;

        // Stops the pieces under way when the stream is closed. It has no timer or parent, so it needs no disposing.
        private readonly CancellationTokenSource _stop = new();
        private byte[] _chunk = [];
        private bool _disposed;
        private bool _ended;
        private int _offset;
        private int _sequence;

        public DownloadStream(IAgentLink link, Guid agentId, DownloadStartedReply download)
        {
            _link = link;
            _agentId = agentId;
            _download = download;

            // Without the size of a piece it is not known where the end is, and asking past it is refused.
            _chunksInFlight = download.ChunkSize > 0 ? Math.Clamp(download.ChunksInFlight, 1, ChunksInFlight) : 1;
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

                AskAhead();

                // Taken out only once it arrived, so a cancelled read loses nothing and a failed piece fails every later read.
                var reply = await _asked.Peek().WaitAsync(cancellationToken);
                _ = _asked.Dequeue();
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

        // The end is asked for alone, because the agent forgets the download then.
        private void AskAhead()
        {
            while (_asked.Count == 0
                || (_asked.Count < _chunksInFlight && (long)_sequence * _download.ChunkSize < _download.Length))
            {
                _asked.Enqueue(AskAsync(_sequence++));
            }
        }

        private async Task<DownloadChunkReply> AskAsync(int sequence) =>
            await _link.SendAsync(_agentId, new DownloadChunkRequest(_download.DownloadId, sequence), _stop.Token);

        private async Task DiscardAsync()
        {
            await _stop.CancelAsync();
            await Task.WhenAll((IEnumerable<Task>)_asked).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await AbortQuietlyAsync(_link, _agentId, _download.DownloadId);
        }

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
                    await DiscardAsync();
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
                    _ = DiscardAsync();
                }
            }

            base.Dispose(disposing);
        }
    }
}
