using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Models;

internal static class Extensions
{
    /// <summary>Builds a list entry, naming the connector and picking the address from its settings.</summary>
    /// <param name="printer">The printer to list.</param>
    /// <param name="connector">The printer's connector as its agent offers it, or null when that agent offers none.</param>
    public static PrinterListItem ToPrinterListItem(this PrinterResponse printer, ConnectorDescriptor? connector)
    {
        return new PrinterListItem(
            printer.Id,
            printer.Name,
            printer.ConnectorId,
            connector?.DisplayName ?? printer.ConnectorId,
            PrinterDisplay.Address(connector, printer.Settings),
            printer.Settings,
            printer.Enabled,
            printer.Version,
            connector is not null);
    }
}

/// <summary>How a printer's settings are shown in lists.</summary>
public static class PrinterDisplay
{
    /// <summary>
    /// The value of the connector's first non-secret address setting; falls back to a setting
    /// called <c>url</c> when the connector is not available (for example when it is switched off).
    /// </summary>
    public static string Address(ConnectorDescriptor? connector, IReadOnlyDictionary<string, string> settings)
    {
        return settings.TryGetValue(AddressKey(connector), out var value) ? value : string.Empty;
    }

    /// <summary>The key of the setting that <see cref="Address"/> shows.</summary>
    public static string AddressKey(ConnectorDescriptor? connector) =>
        connector?.Settings.FirstOrDefault(s => s.Type == SettingFieldType.Url && !s.Secret)?.Key ?? "url";
}
