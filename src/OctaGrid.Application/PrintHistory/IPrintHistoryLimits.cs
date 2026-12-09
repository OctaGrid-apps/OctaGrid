namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// How long a workspace's print history keeps the pictures of its jobs. <paramref name="PictureRetention"/> is null when
/// they are kept for ever. Jobs themselves are always kept: statistics need them.
/// </summary>
public sealed record PrintHistoryLimits(TimeSpan? PictureRetention);

/// <summary>The limits of a workspace's print history. A host with accounts registers its own.</summary>
public interface IPrintHistoryLimits
{
    Task<PrintHistoryLimits> ForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken);
}

/// <summary>Pictures are kept for ever.</summary>
public sealed class DefaultPrintHistoryLimits : IPrintHistoryLimits
{
    public Task<PrintHistoryLimits> ForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        Task.FromResult(new PrintHistoryLimits(PictureRetention: null));
}
