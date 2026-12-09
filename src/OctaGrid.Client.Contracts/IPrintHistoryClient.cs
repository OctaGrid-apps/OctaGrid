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
    Task<PrintThumbnail> GetPictureAsync(Guid pictureId, CancellationToken cancellationToken);
}
