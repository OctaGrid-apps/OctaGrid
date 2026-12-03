using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Contracts;

public interface IPrintersClient
{
    Task<PrinterResponse> CreatePrinterAsync(Guid workspaceId, CreatePrinterRequest request, CancellationToken cancellationToken);

    Task DeletePrinterAsync(Guid printerId, CancellationToken cancellationToken);

    Task<PrinterResponse> GetPrinterAsync(Guid workspaceId, Guid printerId, CancellationToken cancellationToken);

    Task<IReadOnlyList<PrinterResponse>> GetPrintersListAsync(Guid workspaceId, GetPrintersQuery query, CancellationToken cancellationToken);

    Task SetPrinterEnabledAsync(Guid printerId, bool state, CancellationToken cancellationToken);

    Task<PrinterResponse> UpdateIdentityAsync(Guid printerId, UpdatePrinterIdentityRequest request, CancellationToken cancellationToken);

    Task<PrinterResponse> UpdatePrinterAsync(Guid printerId, UpdatePrinterRequest request, CancellationToken cancellationToken);
}
