namespace OctaGrid.Application.Library;

/// <summary>Content received into a temporary local file, to be inspected and then committed or dropped.</summary>
public sealed class StagedFile : IAsyncDisposable
{
    public StagedFile(string path, long sizeBytes, string sha256)
    {
        Path = path;
        SizeBytes = sizeBytes;
        Sha256 = sha256;
    }

    public string Path { get; }

    public long SizeBytes { get; }

    /// <summary>The SHA-256 of the content, as lower-case hex.</summary>
    public string Sha256 { get; }

    /// <summary>A seekable stream over the content.</summary>
    public Stream OpenRead() => File.OpenRead(Path);

    public ValueTask DisposeAsync()
    {
        try
        {
            File.Delete(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary file that stays behind costs space only, and must not hide the outcome of the operation.
        }

        return ValueTask.CompletedTask;
    }
}
