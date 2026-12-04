namespace OctaGrid.Application.Library;

/// <summary>How much a workspace may keep. <paramref name="MaxTotalBytes"/> is null when only the disk limits it.</summary>
public sealed record LibraryLimits(long MaxFileBytes, long? MaxTotalBytes);

/// <summary>The limits of a workspace's library. A host with accounts registers its own.</summary>
public interface ILibraryLimits
{
    Task<LibraryLimits> ForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken);
}

/// <summary>No total limit, and a file size no larger than what an agent accepts as an upload.</summary>
public sealed class DefaultLibraryLimits : ILibraryLimits
{
    public const long MaxFileBytes = 1024L * 1024 * 1024;

    public Task<LibraryLimits> ForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        Task.FromResult(new LibraryLimits(MaxFileBytes, MaxTotalBytes: null));
}
