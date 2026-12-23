namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Refuses to write past a number of bytes. It fails with <see cref="InvalidDataException"/> because FluentFTP takes an
/// <see cref="IOException"/> for a lost connection and resumes the transfer. The inner stream stays open.
/// </summary>
internal sealed class LimitedWriteStream : Stream
{
    private readonly Stream _inner;
    private readonly long _maxBytes;

    public LimitedWriteStream(Stream inner, long maxBytes)
    {
        _inner = inner;
        _maxBytes = maxBytes;
    }

    internal Stream Inner => _inner;

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => _inner.CanWrite;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override void Flush() => _inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value)
    {
        RequireWithin(value);
        _inner.SetLength(value);
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        RequireWithin(_inner.Position + count);
        _inner.Write(buffer, offset, count);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        RequireWithin(_inner.Position + buffer.Length);
        return _inner.WriteAsync(buffer, cancellationToken);
    }

    private void RequireWithin(long end)
    {
        if (end > _maxBytes)
        {
            throw new InvalidDataException($"The printer sent more than {_maxBytes} bytes.");
        }
    }
}
