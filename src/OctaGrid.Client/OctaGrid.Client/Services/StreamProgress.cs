namespace OctaGrid.Client.Services;

internal static class StreamProgress
{
    private const int BufferSize = 81920;

    /// <summary>
    /// Copies <paramref name="source"/> to <paramref name="target"/> and reports the share copied, or <see langword="null"/>
    /// when the source cannot tell its length.
    /// </summary>
    public static async Task CopyToAsync(this Stream source, Stream target, IProgress<double?> progress, CancellationToken cancellationToken)
    {
        var length = source.CanSeek ? source.Length : 0;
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
                progress.Report((double)copied / length);
            }
        }
    }
}
