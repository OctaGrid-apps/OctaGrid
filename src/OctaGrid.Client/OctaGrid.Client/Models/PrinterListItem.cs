using System.ComponentModel;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Models;

/// <param name="Id">Printer id.</param>
/// <param name="Name">Name shown to users.</param>
/// <param name="ConnectorId">Id of the connector that talks to the printer.</param>
/// <param name="ConnectorName">The connector's display name, or its id when the connector is not available.</param>
/// <param name="Address">The printer's address, taken from the connector's address setting.</param>
/// <param name="Settings">Non-secret settings, by key.</param>
/// <param name="SecretKeys">The keys of the secret settings that have a saved value. The values are never sent to the client.</param>
/// <param name="Enabled">Whether the agent connects to the printer.</param>
/// <param name="Version">Version used to ignore out-of-date change notifications and to refuse an edit made from an older one.</param>
/// <param name="IsConnectorAvailable">False when the connector is switched off or removed: the printer cannot connect and cannot be edited.</param>
public record PrinterListItem(
    Guid Id,
    string Name,
    string ConnectorId,
    string ConnectorName,
    string Address,
    IReadOnlyDictionary<string, string> Settings,
    IReadOnlyList<string> SecretKeys,
    bool Enabled,
    long Version,
    bool IsConnectorAvailable = true) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The saved printer this row shows, from which the row is built again when the connectors change.</summary>
    public PrinterResponse? Saved { get; init; }

    /// <summary>The printer's live state, or null for a printer that is not watched: disabled, or its connector is not available.</summary>
    public WatchedPrinterState? LiveState { get; init; }

    /// <summary>True while turning the printer on or off is being saved.</summary>
    public bool IsChangingEnabled
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChangingEnabled)));
            }
        }
    }
}
