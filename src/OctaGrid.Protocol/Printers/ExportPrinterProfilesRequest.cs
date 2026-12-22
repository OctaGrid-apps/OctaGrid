namespace OctaGrid.Protocol.Printers;

/// <summary>Exports printers of one workspace to a <see cref="PrinterProfilesFile"/>.</summary>
/// <param name="PrinterIds">The printers to export, in the order they are written; at least one.</param>
/// <param name="IncludeSecrets">
/// Whether the file holds the printers' saved secrets in plain text. Needs
/// <see cref="Permissions.Permission.ExportPrinterSecrets"/> on top of <see cref="Permissions.Permission.ManagePrinters"/>.
/// </param>
/// <param name="IncludeActions">
/// Whether the file holds the actions users wrote for the printers, with their G-code. Needs
/// <see cref="Permissions.Permission.SendCommands"/> on top of <see cref="Permissions.Permission.ManagePrinters"/>.
/// </param>
public sealed record ExportPrinterProfilesRequest(IReadOnlyList<Guid> PrinterIds, bool IncludeSecrets = false, bool IncludeActions = false);
