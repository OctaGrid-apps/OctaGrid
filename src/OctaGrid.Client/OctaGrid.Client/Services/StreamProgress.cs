namespace OctaGrid.Client.Services;

internal static class StreamProgress
{
    private const int BufferSize = 81920;

    /// <summary>
    /// Copies <paramref name="source"/> to <paramref name="target"/> and reports the share copied, or <see langword="null"/>
    /// when the length is not known: neither the source tells it nor <paramref name="expectedLength"/> gives it.
    /// </summary>
    /// <param name="expectedLength">The length of a source that cannot tell its own, such as the size a file list gave.</param>
    public static async Task CopyToAsync(
        this Stream source, Stream target, IProgress<double?> progress, CancellationToken cancellationToken, long? expectedLength = null)
    {
        var length = source.CanSeek ? source.Length : expectedLength ?? 0;
        var copied = 0L;
        var buffer = new byte[BufferSize];
        progress.Report(length > 0 ? 0 : null);

        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            copied += read;
            if (length > 0)
            {
                // An expected length can be out of date: the file may have changed since it was listed.
                progress.Report(Math.Min(1, (double)copied / length));
            }
        }
    }
}
