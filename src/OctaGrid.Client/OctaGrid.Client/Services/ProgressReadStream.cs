namespace OctaGrid.Client.Services;

/// <summary>A readable stream that reports how much of it has been read, so a transfer that reads it can show its progress.</summary>
internal sealed class ProgressReadStream : Stream
{
    // Reports go to the UI thread, so they are kept to one for each percent.
    private const double ReportStep = 0.01;

    private readonly Stream _inner;

    private readonly Action<double?> _report;

    private readonly bool _leaveOpen;

    private double _reported = -1;

    /// <param name="inner">The stream to read.</param>
    /// <param name="report">Gets the share read from 0 to 1, or <see langword="null"/> when the stream cannot tell its length.</param>
    /// <param name="leaveOpen">Keeps <paramref name="inner"/> open when this stream is disposed.</param>
    public ProgressReadStream(Stream inner, Action<double?> report, bool leaveOpen = false)
    {
        _inner = inner;
        _report = report;
        _leaveOpen = leaveOpen;
        if (!inner.CanSeek || inner.Length == 0)
        {
            report(null);
        }
    }

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => false;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override int Read(byte[] buffer, int offset, int count) => Track(_inner.Read(buffer, offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Track(await _inner.ReadAsync(buffer, cancellationToken));

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return _leaveOpen ? ValueTask.CompletedTask : _inner.DisposeAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_leaveOpen)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    private int Track(int read)
    {
        if (_inner.CanSeek && _inner.Length > 0)
        {
            var share = (double)_inner.Position / _inner.Length;
            if (share - _reported >= ReportStep || (share >= 1 && _reported < 1))
            {
                _reported = share;
                _report(share);
            }
        }

        return read;
    }
}
