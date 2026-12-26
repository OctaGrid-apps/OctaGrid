using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Contracts;

public interface IPrintersClient
{
    Task<PrinterResponse> CreatePrinterAsync(Guid workspaceId, CreatePrinterRequest request, CancellationToken cancellationToken);

    Task DeletePrinterAsync(Guid printerId, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the chosen printers of a workspace to a printer profile file. Secrets are written, in plain text, only when the
    /// request asks for them.
    /// </summary>
    /// <param name="destination">Where the file is written. The caller opened it and disposes it.</param>
    Task ExportPrinterProfilesAsync(Guid workspaceId, ExportPrinterProfilesRequest request, Stream destination, CancellationToken cancellationToken);

    Task<PrinterResponse> GetPrinterAsync(Guid workspaceId, Guid printerId, CancellationToken cancellationToken);

    /// <summary>The printers of a workspace, without <see cref="PrinterResponse.SecretKeys"/>.</summary>
    Task<IReadOnlyList<PrinterResponse>> GetPrintersListAsync(Guid workspaceId, GetPrintersQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Creates printers from profiles, all of them or none. Each name must be new in the workspace, and each profile must
    /// suit its connector.
    /// </summary>
    Task<IReadOnlyList<PrinterResponse>> ImportPrinterProfilesAsync(Guid workspaceId, ImportPrinterProfilesRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Reads and checks a printer profile file without creating anything, so the user can choose what to import. The client
    /// reads the file, so it works where the client has no file paths (WASM).
    /// </summary>
    /// <param name="content">The file, read from its current position to the end. The caller disposes it.</param>
    Task<PrinterProfilesFile> ReadPrinterProfilesAsync(Guid workspaceId, Stream content, CancellationToken cancellationToken);

    Task SetPrinterEnabledAsync(Guid printerId, bool state, CancellationToken cancellationToken);

    Task<PrinterResponse> UpdateIdentityAsync(Guid printerId, UpdatePrinterIdentityRequest request, CancellationToken cancellationToken);

    /// <summary>Replaces a printer's configuration.</summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ConflictException">
    /// The printer changed since <see cref="UpdatePrinterRequest.Version"/>; nothing was saved.
    /// </exception>
    Task<PrinterResponse> UpdatePrinterAsync(Guid printerId, UpdatePrinterRequest request, CancellationToken cancellationToken);
}
