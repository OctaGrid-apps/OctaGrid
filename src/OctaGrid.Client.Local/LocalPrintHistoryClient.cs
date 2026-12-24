using OctaGrid.Application.Services;
using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.Local;

/// <summary>What the UI asks of the print history, handed to <see cref="PrintHistoryService"/> as the local user.</summary>
internal sealed class LocalPrintHistoryClient : IPrintHistoryClient
{
    private readonly LocalCalls _calls;

    public LocalPrintHistoryClient(LocalCalls calls)
    {
        _calls = calls;
    }

    public Task<PrintHistoryPage> GetHistoryAsync(Guid workspaceId, GetPrintHistoryQuery query, CancellationToken cancellationToken) =>
        _calls.Run<PrintHistoryService, PrintHistoryPage>(
            (history, userId) => history.GetHistory(userId, workspaceId, query, cancellationToken), cancellationToken);

    public Task<PrintStatisticsResponse> GetStatisticsAsync(Guid workspaceId, GetPrintStatisticsQuery query, CancellationToken cancellationToken) =>
        _calls.Run<PrintHistoryService, PrintStatisticsResponse>(
            (history, userId) => history.GetStatistics(userId, workspaceId, query, cancellationToken), cancellationToken);

    public Task<PrintThumbnail> GetPictureAsync(Guid pictureId, CancellationToken cancellationToken) =>
        _calls.Run<PrintHistoryService, PrintThumbnail>(
            (history, userId) => history.GetPicture(userId, pictureId, cancellationToken), cancellationToken);

    public Task<PrintRepeatPlan> GetRepeatPlanAsync(Guid jobId, CancellationToken cancellationToken) =>
        _calls.Run<PrintHistoryService, PrintRepeatPlan>(
            (history, userId) => history.GetRepeatPlan(userId, jobId, cancellationToken), cancellationToken);

    public Task<PrintJobsDeleted> DeleteJobsAsync(Guid workspaceId, DeletePrintJobsRequest request, CancellationToken cancellationToken) =>
        _calls.Run<PrintHistoryService, PrintJobsDeleted>(
            (history, userId) => history.DeleteJobs(userId, workspaceId, request, cancellationToken), cancellationToken);

    // Clearing a long history takes seconds; other calls must not wait for it.
    public Task<PrintJobsDeleted> ClearHistoryAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        _calls.SaveOffCallerThread<PrintHistoryService, PrintJobsDeleted>(
            (history, userId) => history.ClearHistory(userId, workspaceId, cancellationToken), cancellationToken);
}
