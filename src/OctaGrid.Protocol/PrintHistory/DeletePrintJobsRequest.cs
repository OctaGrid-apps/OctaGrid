namespace OctaGrid.Protocol.PrintHistory;

/// <summary>Print jobs to delete from a workspace's print history.</summary>
/// <param name="JobIds">
/// The jobs, from 1 to <see cref="MaxJobs"/>. Ids of jobs that are not in the workspace, or no longer are, are passed
/// over, so a request sent again deletes nothing twice.
/// </param>
public sealed record DeletePrintJobsRequest(IReadOnlyList<Guid> JobIds)
{
    /// <summary>The most jobs one request may name.</summary>
    public const int MaxJobs = 500;
}
