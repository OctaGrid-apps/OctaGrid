using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>Connector for Bambu Lab printers in LAN mode (MQTT for state and control, FTPS for files).</summary>
public sealed class BambuLabConnector : IConnector, IPrinterDiscovery
{
    public const string Id = "octagrid.bambu-mqtt";

    private readonly BambuDiscovery _discovery;
    private readonly ILoggerFactory _loggerFactory;

    public BambuLabConnector(ILoggerFactory? loggerFactory = null)
    {
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _discovery = new BambuDiscovery(_loggerFactory.CreateLogger<BambuDiscovery>());
    }

    public ConnectorDescriptor Descriptor { get; } = new(
        Id,
        "Bambu Lab (LAN mode)",
        ConnectorVersion.Current(typeof(BambuLabConnector)),
        "OctaGrid",
        ConnectorCapabilities.PrintControl | ConnectorCapabilities.Files | ConnectorCapabilities.FileDownload | ConnectorCapabilities.Thumbnails
            | ConnectorCapabilities.Actions | ConnectorCapabilities.UserActions | ConnectorCapabilities.Discovery
            | ConnectorCapabilities.Camera | ConnectorCapabilities.Motion | ConnectorCapabilities.TemperatureControl
            | ConnectorCapabilities.Extrusion | ConnectorCapabilities.FilamentEditing,
        [
            new SettingField("url", "Printer address", SettingFieldType.Url,
                Help: "IP address or host name of the printer on your network. If the printer gets a new IP address, it is found again by its serial number."),
            new SettingField("apiKey", "Access code", Secret: true,
                Help: "The LAN access code shown on the printer."),
            new SettingField("serialNumber", "Serial number", Required: false,
                Help: "Optional. Detected automatically when left empty."),
        ])
    {
        UploadExtensions = [".gcode.3mf", ".3mf"],
        FilamentTypes = [.. BambuFilamentPreset.All.Select(p => p.Type)],
    };

    public IPrinterSession CreateSession(PrinterProfile profile, IConnectorContext context) =>
        new MqttClient(
            profile,
            _loggerFactory.CreateLogger<MqttClient>(),
            _discovery,
            certificates: new BambuCertificates(() => context.DataDirectory, _loggerFactory.CreateLogger<BambuCertificates>()));

    /// <summary>
    /// The printers that announce themselves on the LAN. Their announcements are broadcasts received on every
    /// interface, so <see cref="DiscoveryOptions.NetworkInterfaces"/> is not used.
    /// </summary>
    public async IAsyncEnumerable<DiscoveredPrinter> ScanAsync(DiscoveryOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        await foreach (var announcement in _discovery.ScanAsync(options.Timeout, cancellationToken).ConfigureAwait(false))
        {
            yield return Describe(announcement);
        }
    }

    internal static DiscoveredPrinter Describe(BambuAnnouncement announcement)
    {
        var address = announcement.Address.ToString();
        return new DiscoveredPrinter(
            Id,
            announcement.Name ?? announcement.Serial,
            address,
            announcement.Model,
            new Dictionary<string, string> { ["url"] = address, ["serialNumber"] = announcement.Serial });
    }
}
