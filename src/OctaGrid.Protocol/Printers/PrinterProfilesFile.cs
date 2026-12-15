namespace OctaGrid.Protocol.Printers;

/// <summary>
/// A file of exported printers, written as JSON with <see cref="ProtocolJson.Options"/>. Kept readable by later versions:
/// a newer app reads every <see cref="Version"/> up to its own <see cref="CurrentVersion"/>.
/// </summary>
/// <param name="Format">Always <see cref="FormatName"/>; tells this file apart from other JSON.</param>
/// <param name="Version">The version of the file's layout; <see cref="CurrentVersion"/> for files written now.</param>
/// <param name="ExportedAt">When the file was written.</param>
/// <param name="Printers">The exported printers, in the order they were chosen.</param>
public sealed record PrinterProfilesFile(
    string Format,
    int Version,
    DateTimeOffset ExportedAt,
    IReadOnlyList<PrinterProfileEntry> Printers)
{
    /// <summary>The value of <see cref="Format"/>.</summary>
    public const string FormatName = "octagrid.printer-profiles";

    /// <summary>The layout version this app writes and the newest one it reads.</summary>
    public const int CurrentVersion = 1;
}
