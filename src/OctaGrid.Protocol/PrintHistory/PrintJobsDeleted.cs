namespace OctaGrid.Protocol.PrintHistory;

/// <summary>What deleting print jobs from a workspace's print history removed and kept.</summary>
/// <param name="DeletedJobs">
/// How many print jobs were deleted. Fewer than were named when some were not in the workspace's history any more.
/// </param>
/// <param name="RunningJobs">
/// How many jobs were kept because their print still runs; only clearing the history keeps them, as a request that
/// names one deletes nothing.
/// </param>
public sealed record PrintJobsDeleted(int DeletedJobs, int RunningJobs);
