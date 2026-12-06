using System.Security.Cryptography;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.Library;

/// <summary>Keeps library content in a folder: <c>&lt;root&gt;/&lt;workspace&gt;/&lt;file&gt;</c>.</summary>
public sealed class FolderLibraryFileStore : ILibraryFileStore
{
    private const int BufferSize = 81920;
    private const string Unavailable = "The library's storage could not be used. Check that the disk is available and has free space.";

    private readonly string _root;

    public FolderLibraryFileStore(string root)
    {
        _root = root;
    }

    public async Task<StagedFile> StageAsync(Stream content, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        // Inside the root, so committing is a rename on the same disk.
        var folder = Path.Combine(_root, ".staging");
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        var complete = false;
        try
        {
            Directory.CreateDirectory(folder);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size = 0;
            await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
            {
                var buffer = new byte[BufferSize];
                int read;
                while ((read = await ReadSourceAsync(content, buffer, cancellationToken)) > 0)
                {
                    size += read;
                    if (size > maxBytes)
                    {
                        throw new ValidationException("file", $"The file is too large. The limit is {maxBytes / (1024 * 1024)} MB.");
                    }

                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            complete = true;
            return new StagedFile(path, size, Convert.ToHexStringLower(hash.GetHashAndReset()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StorageUnavailableException(Unavailable);
        }
        finally
        {
            if (!complete)
            {
                await new StagedFile(path, 0, string.Empty).DisposeAsync();
            }
        }
    }

    // The user's file, not the library's disk: a failure here must not send them to check the library's storage.
    private static async Task<int> ReadSourceAsync(Stream content, byte[] buffer, CancellationToken cancellationToken)
    {
        try
        {
            return await content.ReadAsync(buffer, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ValidationException("file", "The file could not be read. Check that it is still available and try again.");
        }
    }

    public Task CommitAsync(StagedFile staged, LibraryFileKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(staged);
        cancellationToken.ThrowIfCancellationRequested();

        var path = PathOf(key);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Move(staged.Path, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StorageUnavailableException(Unavailable);
        }

        return Task.CompletedTask;
    }

    public Task<Stream> OpenReadAsync(LibraryFileKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return Task.FromResult<Stream>(new FileStream(PathOf(key), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, BufferSize, useAsync: true));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new NotFoundException("The file's content is no longer in the library's storage.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StorageUnavailableException(Unavailable);
        }
    }

    public Task DeleteAsync(LibraryFileKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            File.Delete(PathOf(key));
        }
        catch (DirectoryNotFoundException)
        {
            // The workspace has nothing stored: there is nothing to delete.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StorageUnavailableException(Unavailable);
        }

        return Task.CompletedTask;
    }

    private string PathOf(LibraryFileKey key) => Path.Combine(
        _root,
        key.WorkspaceId.ToString("N"),
        key.Item == LibraryItem.Content ? key.FileId.ToString("N") : $"{key.FileId:N}.thumbnail");
}
