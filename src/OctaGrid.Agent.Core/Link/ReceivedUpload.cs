using Microsoft.Extensions.Logging;

namespace OctaGrid.Agent.Core.Link;

/// <summary>A finished upload: a temporary file that is deleted when this is disposed.</summary>
/// <remarks>
/// The file stays open until then, so <see cref="Content"/> is what was received even when the file is replaced.
/// On Windows that also keeps the file from being changed, moved or deleted.
/// </remarks>
public sealed class ReceivedUpload : IDisposable
{
    private readonly ILogger _logger;
    private readonly TransferRoom.Place _place;

    internal ReceivedUpload(string path, long length, TransferRoom.Place place, ILogger logger)
    {
        Path = path;
        Content = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        Length = length;
        _place = place;
        _logger = logger;
    }

    /// <summary>The size in bytes.</summary>
    public long Length { get; }

    /// <summary>The temporary file that holds the content, for a reader that needs a file. Open it with read sharing.</summary>
    public string Path { get; }

    /// <summary>The content, opened once and positioned at the start. Closed when this is disposed.</summary>
    public Stream Content { get; }

    public void Dispose()
    {
        Content.Dispose();
        try
        {
            File.Delete(Path);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not delete the temporary file of a finished upload");
        }
        finally
        {
            _place.Dispose();
        }
    }
}
