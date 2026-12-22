using FluentFTP;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>Where <see cref="TailThreeMfFtpReader"/> reads .3mf files from; tests replace the FTPS connection.</summary>
internal interface IThreeMfSource
{
    Task<byte[]> ReadRangeAsync(string path, long offset, int length, CancellationToken cancellationToken);

    /// <summary>Writes the whole file to <paramref name="destination"/>. False when the printer did not send it.</summary>
    Task<bool> DownloadAsync(string path, Stream destination, CancellationToken cancellationToken);
}

/// <summary><see cref="IThreeMfSource"/> over one FTPS connection.</summary>
internal sealed class FtpThreeMfSource : IThreeMfSource
{
    private readonly AsyncFtpClient _client;

    public FtpThreeMfSource(AsyncFtpClient client) => _client = client;

    public async Task<byte[]> ReadRangeAsync(string path, long offset, int length, CancellationToken cancellationToken)
    {
        var buffer = new byte[length];
        if (length == 0)
        {
            return buffer;
        }

        // fileLen lets FluentFTP know where we intend to stop so it can finish the transfer cleanly.
        using (var stream = await _client.OpenRead(
            path, FtpDataType.Binary, restart: offset, fileLen: offset + length, token: cancellationToken))
        {
            await stream.ReadExactlyAsync(buffer.AsMemory(0, length), cancellationToken);
        }

        try
        {
            await _client.GetReply(cancellationToken);
        }
        catch
        {
            // If the server already sent completion or connection closed, ignore
        }

        return buffer;
    }

    public async Task<bool> DownloadAsync(string path, Stream destination, CancellationToken cancellationToken)
    {
        try
        {
            return await _client.DownloadStream(destination, path, token: cancellationToken);
        }
        catch
        {
            // The printer's answer to the transfer that was cut off is still to come, and the next command would take
            // it for its own. The pool does not reuse a connection that is closed.
            await CloseAsync();
            throw;
        }
    }

    private async Task CloseAsync()
    {
        try
        {
            await _client.Disconnect(CancellationToken.None);
        }
        catch
        {
            // The connection is given up either way.
        }
    }
}

/// <summary>
/// Passes reads on and notes whether one failed because the printer did not deliver, rather than because of what the
/// file holds.
/// </summary>
internal sealed class TransferWatch : IThreeMfSource
{
    private readonly IThreeMfSource _source;

    public TransferWatch(IThreeMfSource source) => _source = source;

    public bool HasFailed { get; private set; }

    public Task<byte[]> ReadRangeAsync(string path, long offset, int length, CancellationToken cancellationToken) =>
        WatchAsync(() => _source.ReadRangeAsync(path, offset, length, cancellationToken), cancellationToken);

    /// <exception cref="IOException">The printer did not send the file.</exception>
    public Task<bool> DownloadAsync(string path, Stream destination, CancellationToken cancellationToken) =>
        WatchAsync(
            async () => await _source.DownloadAsync(path, destination, cancellationToken)
                ? true
                : throw new IOException("The printer did not send the file."),
            cancellationToken);

    private async Task<T> WatchAsync<T>(Func<Task<T>> transfer, CancellationToken cancellationToken)
    {
        try
        {
            return await transfer();
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Callers take a cancellation for their own.
            HasFailed = true;
            throw new TimeoutException("The transfer was given up.", ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !BambuFtpPool.IsRefusedContent(ex))
        {
            HasFailed = true;
            throw;
        }
    }
}
