using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.Contracts;

/// <summary>A workspace's print history and what it adds up to.</summary>
public interface IPrintHistoryClient
{
    /// <summary>A page of the workspace's print jobs, newest start first.</summary>
    Task<PrintHistoryPage> GetHistoryAsync(Guid workspaceId, GetPrintHistoryQuery query, CancellationToken cancellationToken);

    /// <summary>What the workspace's ended print jobs add up to, in all and per printer.</summary>
    Task<PrintStatisticsResponse> GetStatisticsAsync(Guid workspaceId, GetPrintStatisticsQuery query, CancellationToken cancellationToken);

    /// <summary>The picture a print job shows, by its <see cref="PrintJobResponse.PictureId"/>.</summary>
    /// <remarks>
    /// A job's picture can be removed by the workspace's retention, which is announced as a change of the job
    /// (<c>EntityTypes.PrintJob</c>). A request that crosses that notice fails with <c>NotFoundException</c>: show it
    /// as a job without a picture, not as an error.
    /// </remarks>
    Task<PrintThumbnail> GetPictureAsync(Guid pictureId, CancellationToken cancellationToken);

    /// <summary>
    /// Where the file of a past print is, to print it again on the same printer. It starts nothing: the client sends a
    /// library file to the printer if the plan says so, then opens the start dialog with the plan's choices.
    /// </summary>
    Task<PrintRepeatPlan> GetRepeatPlanAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes ended print jobs from the workspace's history, at most <see cref="DeletePrintJobsRequest.MaxJobs"/> at a
    /// time. A request that names a running print deletes nothing. Jobs already gone are passed over and not counted.
    /// </summary>
    Task<PrintJobsDeleted> DeleteJobsAsync(Guid workspaceId, DeletePrintJobsRequest request, CancellationToken cancellationToken);

    /// <summary>Deletes every ended print job of the workspace; prints still running are kept.</summary>
    Task<PrintJobsDeleted> ClearHistoryAsync(Guid workspaceId, CancellationToken cancellationToken);
}
