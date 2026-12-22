namespace OctaGrid.Protocol.Printers;

/// <summary>
/// One printer in a <see cref="PrinterProfilesFile"/> or an <see cref="ImportPrinterProfilesRequest"/>: what is needed to
/// create it again. Ids and the agent are left out, so the printer can be created in another workspace or install.
/// </summary>
/// <param name="Name">Name shown to users.</param>
/// <param name="ConnectorId">Id of the connector that talks to the printer.</param>
/// <param name="Settings">Values for the connector's declared settings that are not secret, by key.</param>
/// <param name="Secrets">
/// Values for the connector's secret settings, by key, in plain text. Null or empty unless the user chose to export them;
/// on import, the user enters the missing ones.
/// </param>
/// <param name="Enabled">Whether the agent should connect to the printer.</param>
/// <param name="Actions">
/// The actions users wrote for the printer, in their order. Null or empty unless the user chose to export them. Their ids
/// are <see cref="Guid.Empty"/> in a file and ignored on import, where each action gets a new one. Importing any needs
/// <see cref="Permissions.Permission.SendCommands"/> on top of <see cref="Permissions.Permission.ManagePrinters"/>, and
/// <see cref="UserPrinterActionRules"/> decides what each may contain.
/// </param>
public sealed record PrinterProfileEntry(
    string Name,
    string ConnectorId,
    IReadOnlyDictionary<string, string> Settings,
    IReadOnlyDictionary<string, string>? Secrets = null,
    bool Enabled = true,
    IReadOnlyList<UserPrinterAction>? Actions = null);
