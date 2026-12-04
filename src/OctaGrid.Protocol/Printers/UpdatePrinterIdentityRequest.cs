namespace OctaGrid.Protocol.Printers;

/// <summary>Renames a printer without touching its connection settings.</summary>
/// <param name="Name">The new name shown for the printer. Must not be empty.</param>
public record UpdatePrinterIdentityRequest(string? Name);
