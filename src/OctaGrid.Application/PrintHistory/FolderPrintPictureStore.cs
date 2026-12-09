using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.PrintHistory;

/// <summary>Keeps print pictures in a folder: <c>&lt;root&gt;/&lt;workspace&gt;/&lt;picture&gt;</c>.</summary>
public sealed class FolderPrintPictureStore : IPrintPictureStore
{
    private const string Unavailable = "The print history's picture storage could not be used. Check that the disk is available and has free space.";

    private readonly string _root;

    public FolderPrintPictureStore(string root)
    {
        _root = root;
    }

    public async Task SaveAsync(Guid workspaceId, Guid pictureId, ReadOnlyMemory<byte> image, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = PathOf(workspaceId, pictureId);
        // Written aside and moved into place, so a reader never sees half an image. Nothing sweeps files the database
        // does not know, so a write that does not finish must remove its own: the write is not cancelled once begun (a
        // picture is a few kilobytes), and any failure deletes it.
        var partial = path + ".partial";
        var placed = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(partial, image, CancellationToken.None);
            File.Move(partial, path, overwrite: true);
            placed = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StorageUnavailableException(Unavailable);
        }
        finally
        {
            if (!placed)
            {
                TryDelete(partial);
            }
        }
    }

    public async Task<byte[]> ReadAsync(Guid workspaceId, Guid pictureId, CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllBytesAsync(PathOf(workspaceId, pictureId), cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new NotFoundException("Print picture", pictureId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StorageUnavailableException(Unavailable);
        }
    }

    public Task DeleteAsync(Guid workspaceId, Guid pictureId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            File.Delete(PathOf(workspaceId, pictureId));
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StorageUnavailableException(Unavailable);
        }

        return Task.CompletedTask;
    }

    private string PathOf(Guid workspaceId, Guid pictureId) =>
        Path.Combine(_root, workspaceId.ToString("N"), pictureId.ToString("N"));

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
